import { createServer } from 'node:http';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { execFile } from 'node:child_process';
import { promisify } from 'node:util';
import { launchChrome } from '../ProjectContentSmoke/chrome.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const output = resolve(process.argv[2] ?? '');
const capturePaths = process.argv.includes('--capture-paths');
if (!process.argv[2]) throw new Error('Pass the owned diagnostic output.');
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/workshop-images-browser-itr048-dc8cee/node_modules/playwright/index.mjs')));
const result = { startedAt: new Date().toISOString(), diagnosticsOnly: true, capturePaths, requests: [], modes: [] };
const save = () => writeFile(join(output, 'frames.json'), JSON.stringify(result, null, 2));
const server = createServer((request, response) => {
  result.requests.push({ url: request.url, at: new Date().toISOString() });
  response.writeHead(200, { 'Content-Type': 'text/html; charset=utf-8', 'Cache-Control': 'no-store', Connection: 'close' });
  response.end(`<!doctype html><html lang="ru"><meta charset="utf-8"><title>Проверка кадров Chrome</title>
    <style>html{font-size:100%}body{margin:0;font:1rem/1.5 Arial,sans-serif;background:#f2f7f4;color:#203a2b}main{box-sizing:border-box;height:100dvh;padding:1rem;display:flex;flex-direction:column}h1{font-size:1.5rem;margin:0 0 1rem}.scroll{overflow:auto;min-height:0;background:#fff;padding:1rem}button{font:inherit;padding:.6rem 1rem;background:#246b45;color:white;border:0;border-radius:.5rem}button:focus-visible{outline:2px solid #246b45;outline-offset:3px}</style>
    <main><h1>Проверка кадров Chrome — без TodoGraph</h1><div class="scroll">${Array.from({ length: 18 }, (_, i) => `<p>Строка ${i + 1}. Собственная страница без внешних ресурсов.</p>`).join('')}<button onclick="this.dataset.count=String(Number(this.dataset.count||0)+1)">Проверить кадры</button></div></main></html>`);
});
await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
const base = 'http://127.0.0.1:' + server.address().port;
async function bounded(promise, milliseconds, label) {
  let timer;
  try { return await Promise.race([promise, new Promise((_, reject) => { timer = setTimeout(() => reject(new Error(label + ': deadline ' + milliseconds + 'ms')), milliseconds); })]); }
  finally { clearTimeout(timer); }
}
async function step(mode, name, operation, milliseconds = 10000) {
  const entry = { name, started: new Date().toISOString() }; mode.steps.push(entry); await save();
  try { entry.value = await bounded(operation(), milliseconds, name); return entry.value; }
  catch (error) { entry.error = error.message; return null; }
  finally { entry.finished = new Date().toISOString(); await save(); }
}
async function frames(page) {
  return page.evaluate(async () => {
    const samples = []; let active = true, timer;
    const animation = new Promise(done => { const tick = time => { if (!active) return; samples.push(time); if (samples.length === 5) done(true); else requestAnimationFrame(tick); }; requestAnimationFrame(tick); });
    const completed = await Promise.race([animation, new Promise(done => { timer = setTimeout(() => done(false), 2000); })]);
    active = false; clearTimeout(timer);
    return { completed, samples, visibility: document.visibilityState, focused: document.hasFocus(), width: innerWidth, height: innerHeight, font: getComputedStyle(document.documentElement).fontSize, ready: document.readyState };
  });
}
async function foreground() {
  try {
    const { stdout } = await promisify(execFile)('powershell.exe', ['-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', 'tests/DevelopmentDialogueSmoke/foreground-diagnostic.ps1', '-NodeProcessId', String(process.pid)], { windowsHide: true, timeout: 15000 });
    return JSON.parse(stdout);
  } catch (error) { throw new Error(JSON.stringify({ message: error.message, code: error.code, killed: error.killed, signal: error.signal, stderr: error.stderr?.slice(0, 2000) })); }
}
const modes = capturePaths ? ['automation'] : ['normal', 'automation'];
try {
  for (const name of modes) {
    const folder = join(output, name); await mkdir(folder);
    const mode = { name, steps: [] }; result.modes.push(mode); await save();
    process.env.PROJECT_CONTENT_CHROME_MODE = name === 'normal' ? 'normal' : '';
    let owned;
    try {
      owned = await launchChrome(chromium, folder, { startupTimeout: 60000 });
      const context = await owned.browser.newContext({ viewport: null }), page = await context.newPage();
      page.setDefaultTimeout(5000); page.setDefaultNavigationTimeout(60000);
      mode.version = owned.browser.version(); mode.pageErrors = [];
      page.on('pageerror', error => mode.pageErrors.push(error.message));
      const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
      const loaded = await step(mode, 'navigate', async () => { await page.goto(base + '/' + name, { waitUntil: 'domcontentloaded' }); return { url: page.url(), title: await page.title() }; }, 65000);
      if (!loaded) continue;
      const browserCdp = await owned.browser.newBrowserCDPSession();
      await step(mode, 'gpu-read-only', async () => { const info = await browserCdp.send('SystemInfo.getInfo'); return { devices: info.gpu.devices, featureStatus: info.gpu.featureStatus }; });
      let clicks = 0;
      for (const phase of ['wide', 'narrow-large', 'wide-restored']) {
        if (phase === 'narrow-large') {
          await step(mode, phase + '-resize', async () => {
            await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
            await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } });
            await page.evaluate(() => document.documentElement.style.fontSize = '125%');
            return cdp.send('Browser.getWindowBounds', { windowId });
          });
        } else if (phase === 'wide-restored') {
          await step(mode, phase + '-resize', async () => { await page.evaluate(() => document.documentElement.style.fontSize = '100%'); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } }); return cdp.send('Browser.getWindowBounds', { windowId }); });
        }
        await step(mode, phase + '-foreground', () => page.bringToFront().then(() => true));
        if (capturePaths) await step(mode, phase + '-os-foreground', foreground, 20000);
        await step(mode, phase + '-frames', () => frames(page), 5000);
        await step(mode, phase + '-click', async () => { await page.getByRole('button', { name: 'Проверить кадры', exact: true }).click(); const count = await page.getByRole('button').getAttribute('data-count'); if (count !== String(++clicks)) throw new Error('Trusted click did not produce the expected DOM change.'); return count; });
        await step(mode, phase + '-geometry', () => page.getByRole('button').evaluate(node => { const b = node.getBoundingClientRect(); return { top: b.top, bottom: b.bottom, height: innerHeight, documentOverflow: document.documentElement.scrollWidth > innerWidth, visibility: document.visibilityState, focused: document.hasFocus() }; }));
        if (capturePaths && phase === 'wide-restored') {
          for (const fromSurface of [false, true]) {
            const captureName = phase + (fromSurface ? '-surface' : '-view');
            await step(mode, captureName, async () => { const image = await cdp.send('Page.captureScreenshot', { format: 'png', fromSurface, captureBeyondViewport: false }); await writeFile(join(folder, captureName + '.png'), Buffer.from(image.data, 'base64')); return captureName + '.png'; }, 10000);
            await step(mode, captureName + '-frames', () => frames(page), 5000);
            await step(mode, captureName + '-os-foreground', foreground, 20000);
          }
        }
        await step(mode, phase + '-screenshot', async () => { await page.screenshot({ path: join(folder, phase + '.png'), timeout: 10000 }); return phase + '.png'; }, 12000);
        if (capturePaths) await step(mode, phase + '-after-capture-frames', () => frames(page), 5000);
      }
    } catch (error) { mode.failure = error.stack; }
    finally { if (owned && !await step(mode, 'owned-close', () => owned.close().then(() => true), 15000)) break; }
  }
} finally {
  server.closeAllConnections(); await new Promise(resolve => server.close(resolve)); result.finishedAt = new Date().toISOString();
  result.passed = result.modes.length === modes.length && result.modes.every(mode => !mode.failure && mode.pageErrors?.length === 0 && mode.steps.every(entry => !entry.error && (!entry.name.endsWith('-frames') || entry.value?.completed)));
  await save(); console.log(JSON.stringify({ output, passed: result.passed, modes: result.modes.map(mode => ({ name: mode.name, failure: mode.failure, steps: mode.steps.map(({ name, error, value }) => ({ name, error, value: name.endsWith('-frames') ? value : undefined })) })) }, null, 2));
}
if (!result.passed) process.exitCode = 1;
