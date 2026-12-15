import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { spawn, execFile } from 'node:child_process';
import { promisify } from 'node:util';
import { resolve, join } from 'node:path';
import { pathToFileURL, fileURLToPath } from 'node:url';
import { protocolMetadata } from './screenshot-protocol-model.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const output = resolve(process.env.COMPACT_OUTPUT ?? `artifacts/worktree-compact/capture-protocol-${Date.now()}`);
await mkdir(output, { recursive: true });
if (!process.argv.includes('--child')) {
  // Capture protocol timing/identity only. Do not retain response values, page
  // content, screenshot base64 or network headers from DEBUG output.
  const calls = [], events = [], pending = new Map(); let phase = 'bootstrap', remainder = '', received = 0;
  const child = spawn(process.execPath, [fileURLToPath(import.meta.url), '--child', ...(process.argv.includes('--disable-gpu') ? ['--disable-gpu'] : [])], {
    env: { ...process.env, COMPACT_OUTPUT: output, DEBUG: 'pw:protocol', PROJECT_CONTENT_CHROME_MODE: 'normal' }, stdio: ['ignore', 'pipe', 'pipe']
  });
  child.stdout.on('data', chunk => { const text = chunk.toString(); for (const match of text.matchAll(/PHASE ([\w-]+)/g)) phase = match[1]; process.stdout.write(text); });
  const parse = line => {
    const data = protocolMetadata(line, phase); if (!data) return;
    const at = data.at, key = JSON.stringify([data.sessionId ?? '', data.id]);
    if (data.direction === 'send') {
      const call = { id: data.id, sessionId: data.sessionId, method: data.method, phase, sentAt: at };
      calls.push(call); pending.set(key, call);
    } else if (data.id != null) {
      received++;
      const call = pending.get(key); if (call) { call.receivedAt = at; call.milliseconds = Date.parse(at) - Date.parse(call.sentAt); call.errorCode = data.errorCode; pending.delete(key); }
    } else if (/Crashed|Lifecycle|visibility|loadEvent|frameStoppedLoading/i.test(data.method ?? '') && events.length < 200) events.push({ method: data.method, sessionId: data.sessionId, phase, at });
  };
  child.stderr.on('data', chunk => { remainder += chunk.toString(); const lines = remainder.split('\n'); remainder = lines.pop(); for (const line of lines) parse(line); });
  const code = await new Promise((done, reject) => { child.once('error', reject); child.once('close', done); });
  if (remainder) parse(remainder);
  const validProtocol = received > 0;
  await writeFile(join(output, 'protocol-metadata.json'), JSON.stringify({ code, validProtocol, received, calls, events }, null, 2));
  console.log(JSON.stringify({ output, code, validProtocol, received, unresolved: calls.filter(c => !c.receivedAt), captureCommands: calls.filter(c => /captureScreenshot|getLayoutMetrics/.test(c.method)) }, null, 2));
  process.exitCode = code ?? 1;
} else {
  const { launchChrome } = await import('../ProjectContentSmoke/chrome.mjs');
  const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs')));
  const result = { diagnosticsOnly: true, sourceOverride: false, gpuDisabled: process.argv.includes('--disable-gpu'), writes: [], errors: [], phases: [] };
  let owned, control;
  const mark = value => { console.log('PHASE ' + value); };
  async function bounded(operation, name, ms = 5000) { let timer; try { return await Promise.race([operation, new Promise((_, reject) => timer = setTimeout(() => reject(new Error('Diagnostic deadline: ' + name)), ms))]); } finally { clearTimeout(timer); } }
  async function sessionState(name) {
    const file = join(output, name + '-session.json');
    await promisify(execFile)('powershell.exe', ['-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', resolve('tests/WorktreeCatalogSmoke/read-session-lock-state.ps1'), '-OutputPath', file], { timeout: 15000, windowsHide: true });
    return JSON.parse(await readFile(file, 'utf8'));
  }
  try {
    mark('bootstrap'); owned = await launchChrome(chromium, output, { disableGpu: result.gpuDisabled });
    const context = await bounded(owned.browser.newContext({ viewport: null }), 'new context', 30000), page = await bounded(context.newPage(), 'new page', 30000);
    page.on('pageerror', error => result.errors.push(error.message));
    await context.route('**/api/**', route => { if (['GET', 'HEAD', 'OPTIONS'].includes(route.request().method())) return route.continue(); result.writes.push(new URL(route.request().url()).pathname); return route.abort(); });
    control = await bounded(owned.browser.newBrowserCDPSession(), 'browser control'); result.browser = await bounded(control.send('Browser.getVersion'), 'browser version');
    const system = await bounded(control.send('SystemInfo.getInfo'), 'GPU info'); result.gpu = { devices: system.gpu.devices, featureStatus: system.gpu.featureStatus };
    const cdp = await bounded(context.newCDPSession(page), 'page control'), { windowId } = await bounded(cdp.send('Browser.getWindowForTarget'), 'window identity');
    await bounded(cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } }), 'maximize window');
    async function probe(name, fullPage) {
      mark(name);
      const phase = { name, at: new Date().toISOString() }; result.phases.push(phase);
      phase.sessionBefore = await sessionState(name + '-before');
      if (phase.sessionBefore.lockState !== 'Unlocked') throw new Error('Current desktop is not confirmed unlocked; capture comparison blocked, no UI PASS.');
      phase.page = await bounded(page.evaluate(async () => {
        const samples = []; let active = true;
        const frames = new Promise(done => { const tick = at => { if (!active) return; samples.push(at); if (samples.length === 5) done('five frames'); else requestAnimationFrame(tick); }; requestAnimationFrame(tick); });
        const outcome = await Promise.race([frames, new Promise(done => setTimeout(() => done('no five frames within 2s'), 2000))]); active = false;
        return { visible: document.visibilityState, focused: document.hasFocus(), width: innerWidth, height: innerHeight, documentHeight: document.documentElement.scrollHeight, rows: document.querySelector('tg-worktree-catalog')?.shadowRoot?.querySelectorAll('.worktree-card').length, outcome, samples };
      }), 'frame sample');
      const start = Date.now();
      try { await page.screenshot({ path: join(output, name + '.png'), fullPage, timeout: 10000 }); phase.capture = { completed: true, milliseconds: Date.now() - start }; }
      catch (error) { phase.capture = { completed: false, milliseconds: Date.now() - start, error: error.message }; }
      phase.sessionAfter = await sessionState(name + '-after');
      // Diagnostic liveness only; a timer sample or CDP response is not a UI PASS.
      phase.jsResponsive = await bounded(page.evaluate(() => ({ now: performance.now(), ready: document.readyState })), 'post-capture JS');
      await writeFile(join(output, 'result.json'), JSON.stringify(result, null, 2));
    }
    mark('plain-page');
    await page.setContent('<!doctype html><meta charset="utf-8"><title>Проверка захвата без TodoGraph</title><h1>Проверка захвата Chrome</h1><p>Обычная статическая страница, без приложения и плагинов.</p>', { timeout: 30000 });
    await bounded(page.bringToFront(), 'foreground');
    await probe('plain-viewport', false);
    // Do not queue another capture after a failed command on this same renderer.
    if (result.phases.at(-1).capture.completed) {
      mark('installed-navigation');
      const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207', project = process.env.COMPACT_PROJECT ?? '37db93da-0111-4b8f-ba22-db7b003d91bb';
      await page.goto(`${base}/projects/${project}`, { timeout: 30000 });
      await page.locator('tg-worktree-catalog').locator('.worktree-card').first().waitFor({ timeout: 30000 });
      await bounded(page.evaluate(() => document.fonts.ready), 'fonts');
      await probe('installed-full-page', true);
    }
  } catch (error) { result.failure = error.stack; process.exitCode = 1; }
  finally {
    mark('cleanup'); await writeFile(join(output, 'result.json'), JSON.stringify(result, null, 2));
    if (owned) await bounded(owned.close(), 'owned browser close').catch(async error => { result.closeError = error.message; if(control) await bounded(control.send('Browser.close'), 'owned control close').catch(() => {}); });
    else {
      // Exact fresh-profile endpoint only; close re-executed Chrome on attach
      // failure without touching personal windows or using it for UI fallback.
      let socket;
      try {
        const [port, path] = (await readFile(join(output, 'normal-chrome-profile/DevToolsActivePort'), 'utf8')).trim().split(/\r?\n/);
        if (!/^\d+$/.test(port) || !/^\/devtools\/browser\/[0-9a-f-]+$/i.test(path)) throw new Error('Invalid owned endpoint');
        socket = new WebSocket(`ws://127.0.0.1:${port}${path}`);
        await new Promise((done, reject) => { const timer = setTimeout(() => reject(new Error('Owned close timeout')), 5000); const finish = () => { clearTimeout(timer); done(); }; socket.addEventListener('open', () => socket.send(JSON.stringify({ id: 1, method: 'Browser.close' })), { once: true }); socket.addEventListener('message', finish, { once: true }); socket.addEventListener('close', finish, { once: true }); socket.addEventListener('error', () => { clearTimeout(timer); reject(new Error('Owned close transport failed')); }, { once: true }); });
      } catch (error) { result.closeError = error.message; } finally { socket?.close(); }
    }
    await writeFile(join(output, 'result.json'), JSON.stringify(result, null, 2));
  }
}
