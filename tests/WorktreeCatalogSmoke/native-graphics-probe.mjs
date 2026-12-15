import assert from 'node:assert/strict';
import { spawn, execFile } from 'node:child_process';
import { promisify } from 'node:util';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const output = resolve(process.env.COMPACT_OUTPUT ?? `artifacts/worktree-compact/native-graphics-${Date.now()}`);
await mkdir(output, { recursive: true });
const profile = join(output, 'owned-profile'); await mkdir(profile);
const result = { diagnosticsOnly: true, applicationNavigated: false, gpuFlagsChanged: false, calls: [], events: [] };
let child, socket, port, tracing = false, traceComplete, sequence = 0;
const pending = new Map(), started = Date.now();
async function save() { await writeFile(join(output, 'result.json'), JSON.stringify(result, null, 2)); }
async function state(label) {
  const file = join(output, label + '-session.json');
  await promisify(execFile)('powershell.exe', ['-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', resolve('tests/WorktreeCatalogSmoke/read-session-lock-state.ps1'), '-OutputPath', file], { timeout: 15000, windowsHide: true });
  return JSON.parse(await readFile(file, 'utf8'));
}
async function call(method, params = {}, sessionId, timeout = 8000) {
  const id = ++sequence, entry = { id, method, sessionId, sentAt: new Date().toISOString() }; result.calls.push(entry);
  let timer;
  const answer = new Promise((resolve, reject) => pending.set(id, { resolve, reject }));
  socket.send(JSON.stringify({ id, method, params, ...(sessionId ? { sessionId } : {}) }));
  try { const value = await Promise.race([answer, new Promise((_, reject) => timer = setTimeout(() => reject(new Error('Native CDP deadline: ' + method)), timeout))]); entry.receivedAt = new Date().toISOString(); entry.milliseconds = Date.parse(entry.receivedAt) - Date.parse(entry.sentAt); return value; }
  catch (error) { entry.error = error.message; throw error; }
  finally { clearTimeout(timer); pending.delete(id); await save(); }
}
try {
  result.sessionBefore = await state('before');
  if (result.sessionBefore.lockState !== 'Unlocked') throw new Error('The local desktop is not confirmed unlocked; native control blocked.');
  child = spawn(resolve(process.env.PROGRAMFILES, 'Google/Chrome/Application/chrome.exe'), [
    '--start-maximized', '--no-first-run', '--no-default-browser-check', '--remote-debugging-address=127.0.0.1', '--remote-debugging-port=0', '--user-data-dir=' + profile, 'about:blank'
  ], { stdio: 'ignore' });
  let endpoint;
  const deadline = Date.now() + 20000;
  while (Date.now() < deadline) {
    try { const [p, path] = (await readFile(join(profile, 'DevToolsActivePort'), 'utf8')).trim().split(/\r?\n/); if (/^\d+$/.test(p) && /^\/devtools\/browser\/[0-9a-f-]+$/i.test(path)) { port = Number(p); endpoint = `ws://127.0.0.1:${port}${path}`; break; } } catch { }
    if (child.exitCode != null && child.exitCode !== 0) throw new Error('Owned Chrome launcher exited with ' + child.exitCode);
    await new Promise(done => setTimeout(done, 100));
  }
  assert(endpoint, 'Owned Chrome did not expose a debug endpoint');
  socket = new WebSocket(endpoint);
  await new Promise((done, reject) => { const timer = setTimeout(() => reject(new Error('Owned socket connect deadline')), 5000); socket.addEventListener('open', () => { clearTimeout(timer); done(); }, { once: true }); socket.addEventListener('error', () => { clearTimeout(timer); reject(new Error('Owned socket connect failed')); }, { once: true }); });
  socket.addEventListener('message', event => {
    const data = JSON.parse(event.data), handler = pending.get(data.id);
    if (handler) { pending.delete(data.id); data.error ? handler.reject(new Error(data.error.code + ': ' + data.error.message)) : handler.resolve(data.result); }
    else if (data.method === 'Tracing.tracingComplete') traceComplete?.(data.params);
    else if (/Crashed|Lifecycle|frameStoppedLoading/i.test(data.method ?? '') && result.events.length < 200) result.events.push({ method: data.method, sessionId: data.sessionId, at: new Date().toISOString() });
  });
  result.browser = await call('Browser.getVersion');
  const system = await call('SystemInfo.getInfo'); result.gpu = { devices: system.gpu.devices, featureStatus: system.gpu.featureStatus };
  const categories = await call('Tracing.getCategories');
  result.categories = ['toplevel', 'gpu', 'viz', 'cc', 'renderer.scheduler', 'devtools.timeline', 'disabled-by-default-gpu.service', 'disabled-by-default-gpu.device', 'disabled-by-default-viz.debug', 'disabled-by-default-cc.debug'].filter(c => categories.categories.includes(c));
  assert(result.categories.includes('gpu') && result.categories.includes('viz'), 'Actual native GPU/Viz tracing support is required');
  await call('Tracing.start', { categories: result.categories.join(','), transferMode: 'ReturnAsStream', options: 'record-as-much-as-possible' }); tracing = true;
  const traceStart = Date.now(), cpuBefore = await call('SystemInfo.getProcessInfo');
  try {
    // Exactly one owned page target. No skip/retry through other targets and no
    // Playwright/UI readiness substitution. The trace is already running.
    const target = await call('Target.createTarget', { url: 'about:blank', background: false });
    const { sessionId } = await call('Target.attachToTarget', { targetId: target.targetId, flatten: true });
    await call('Page.enable', {}, sessionId); await call('Runtime.enable', {}, sessionId);
    const document = '<!doctype html><meta charset=utf-8><title>Native Chrome graphics diagnostic</title><h1>Проверка графического вывода Chrome</h1><p>Статическая страница без TodoGraph и плагинов.</p>';
    await call('Page.navigate', { url: 'data:text/html,' + encodeURIComponent(document) }, sessionId);
    await call('Page.bringToFront', {}, sessionId);
    const { windowId } = await call('Browser.getWindowForTarget', { targetId: target.targetId });
    await call('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
    result.geometry = await call('Page.getLayoutMetrics', {}, sessionId);
    try {
      const capture = await call('Page.captureScreenshot', { format: 'png', captureBeyondViewport: false, fromSurface: true }, sessionId, 10000);
      await writeFile(join(output, 'native-static.png'), Buffer.from(capture.data, 'base64')); result.captureCompleted = true;
    } catch (error) { result.captureCompleted = false; result.captureError = error.message; }
    result.jsAfter = await call('Runtime.evaluate', { expression: 'JSON.stringify({ready:document.readyState,visible:document.visibilityState,focused:document.hasFocus(),width:innerWidth,height:innerHeight})', returnByValue: true }, sessionId);
  } catch (error) { result.pageFailure = error.message; }
  const left = 15000 - (Date.now() - traceStart); if (left > 0) await new Promise(done => setTimeout(done, left));
  const cpuAfter = await call('SystemInfo.getProcessInfo'), before = new Map(cpuBefore.processInfo.map(p => [p.id, p.cpuTime]));
  result.processCpu = cpuAfter.processInfo.map(p => ({ id: p.id, type: p.type, cpuSeconds: p.cpuTime - (before.get(p.id) ?? p.cpuTime) }));
} catch (error) { result.failure = error.stack; process.exitCode = 1; }
finally {
  if (tracing) {
    try {
      let timer;
      const finished = new Promise((done, reject) => { traceComplete = done; timer = setTimeout(() => reject(new Error('Native trace completion deadline')), 15000); });
      try {
        await call('Tracing.end'); const { stream } = await finished; assert(stream, 'Trace stream is missing');
        const chunks = []; let size = 0, chunk;
        do { chunk = await call('IO.read', { handle: stream, size: 1024 * 1024 }); const buffer = Buffer.from(chunk.data, chunk.base64Encoded ? 'base64' : 'utf8'); size += buffer.length; assert(size <= 64 * 1024 * 1024, 'Native trace exceeds diagnostic64MiB budget'); chunks.push(buffer); } while (!chunk.eof);
        await call('IO.close', { handle: stream });
        const content = Buffer.concat(chunks).toString('utf8'); await writeFile(join(output, 'graphics-trace.json'), content);
        const trace = JSON.parse(content), counts = new Map();
        for (const e of trace.traceEvents) counts.set(e.name, (counts.get(e.name) ?? 0) + 1);
        result.trace = { bytes: size, eventCount: trace.traceEvents.length, counts: [...counts].sort((a, b) => b[1] - a[1]).slice(0, 100) };
      } finally { clearTimeout(timer); }
    } catch (error) { result.traceError = error.message; process.exitCode = 1; }
  }
  result.sessionAfter = await state('after').catch(error => ({ error: error.message }));
  if (socket?.readyState === WebSocket.OPEN) await call('Browser.close', {}, undefined, 5000).catch(error => result.closeError = error.message);
  socket?.close();
  if (!port && child?.exitCode == null) child?.kill();
  result.elapsedMilliseconds = Date.now() - started; await save();
}
console.log(JSON.stringify({ output, captureCompleted: result.captureCompleted, pageFailure: result.pageFailure, failure: result.failure, trace: result.trace && { bytes: result.trace.bytes, eventCount: result.trace.eventCount }, traceError: result.traceError, sessionBefore: result.sessionBefore?.lockState, sessionAfter: result.sessionAfter?.lockState }));
