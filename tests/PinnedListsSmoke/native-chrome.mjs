import assert from 'node:assert/strict';
import { spawn, execFile } from 'node:child_process';
import { promisify } from 'node:util';
import { mkdir, readFile, writeFile, stat } from 'node:fs/promises';
import { resolve, dirname, join } from 'node:path';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1. Static diagnostic only, never a UI readiness substitute.');
const output = resolve(process.argv[2]); await mkdir(dirname(output), { recursive: true }); await mkdir(output);
const software = process.argv.includes('--disable-gpu');
const browserLog = process.argv.includes('--browser-log');
const result = { diagnostic: true, uiTestPassed: false, applicationNavigated: false, flagsChanged: software || browserLog, disableGpu: software, browserLog, calls: [], events: [] };
let child, socket, pageSession, sequence = 0; const pending = new Map();
const save = () => writeFile(join(output, 'result.json'), JSON.stringify(result, null, 2));
async function state(label) {
  const file = join(output, label + '.json');
  await promisify(execFile)('powershell.exe', ['-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', resolve('tests/WorktreeCatalogSmoke/read-session-lock-state.ps1'), '-OutputPath', file], { timeout: 15000, windowsHide: true });
  return JSON.parse(await readFile(file, 'utf8'));
}
async function call(method, params = {}, sessionId, timeout = 5000) {
  const id = ++sequence, entry = { id, method, sessionId, sentAt: Date.now() }; result.calls.push(entry); let timer;
  const response = new Promise((resolve, reject) => pending.set(id, { resolve, reject }));
  socket.send(JSON.stringify({ id, method, params, ...(sessionId ? { sessionId } : {}) }));
  try { const answer = await Promise.race([response, new Promise((_, reject) => timer = setTimeout(() => reject(new Error('Diagnostic deadline: ' + method)), timeout))]); entry.elapsedMs = Date.now() - entry.sentAt; return answer; }
  catch (error) { entry.error = error.message; throw error; }
  finally { clearTimeout(timer); pending.delete(id); await save(); }
}
try {
  result.before = await state('before'); assert.equal(result.before.lockState, 'Unlocked', 'Desktop not confirmed unlocked; no Chrome launch.');
  const profile = join(output, 'owned-profile'); await mkdir(profile);
  child = spawn(join(process.env.PROGRAMFILES, 'Google/Chrome/Application/chrome.exe'), ['--start-maximized', '--no-first-run', '--no-default-browser-check', '--remote-debugging-address=127.0.0.1', '--remote-debugging-port=0', '--user-data-dir=' + profile, ...(software ? ['--disable-gpu'] : []), ...(browserLog ? ['--enable-logging', '--log-level=0'] : []), 'about:blank'], { stdio: 'ignore', env: { ...process.env, ...(browserLog ? { CHROME_LOG_FILE: join(output, 'chrome.log') } : {}) } });
  const deadline = Date.now() + 20000; let endpoint;
  while (Date.now() < deadline) {
    try { const [port, path] = (await readFile(join(profile, 'DevToolsActivePort'), 'utf8')).trim().split(/\r?\n/); if (/^\d+$/.test(port) && /^\/devtools\/browser\/[0-9a-f-]+$/i.test(path)) { endpoint = `ws://127.0.0.1:${port}${path}`; break; } } catch { }
    if (child.exitCode != null && child.exitCode !== 0) throw new Error('Owned Chrome launcher exited: ' + child.exitCode);
    await new Promise(resolve => setTimeout(resolve, 100));
  }
  assert(endpoint, 'Owned Chrome endpoint not ready'); socket = new WebSocket(endpoint);
  await new Promise((resolve, reject) => { const timer = setTimeout(() => reject(new Error('Owned socket connect deadline')), 5000); socket.addEventListener('open', () => { clearTimeout(timer); resolve(); }, { once: true }); socket.addEventListener('error', () => { clearTimeout(timer); reject(new Error('Owned socket error')); }, { once: true }); });
  socket.addEventListener('message', event => { const data = JSON.parse(event.data), operation = pending.get(data.id); if (operation) { data.error ? operation.reject(new Error(data.error.code + ': ' + data.error.message)) : operation.resolve(data.result); } else if (data.method && result.events.length < 200) { result.events.push({ method: data.method, sessionId: data.sessionId, targetId: data.params?.targetId ?? data.params?.targetInfo?.targetId, type: data.params?.targetInfo?.type, reason: data.params?.reason, status: data.params?.status, errorCode: data.params?.errorCode, timestamp: Date.now() }); } });
  result.browser = await call('Browser.getVersion'); result.cpuBefore = await call('SystemInfo.getProcessInfo');
  const system = await call('SystemInfo.getInfo'); result.gpu = { devices: system.gpu.devices, featureStatus: system.gpu.featureStatus };
  // Retain the ACTUAL category names, not an assumed subset. No tracing fallback
  // or category assertion is allowed to hide the independent page-control result.
  const categories = await call('Tracing.getCategories'); result.categoryResponse = categories;
  await call('Target.setDiscoverTargets', { discover: true });
  const target = await call('Target.createTarget', { url: 'about:blank', background: false }); const { sessionId } = await call('Target.attachToTarget', { targetId: target.targetId, flatten: true }); pageSession = sessionId;
  await call('Page.enable', {}, sessionId); await call('Runtime.enable', {}, sessionId);
  const html = '<!doctype html><meta charset=utf-8><title>Pin test Chrome diagnostic</title><h1>Проверка Chrome без приложения</h1><p>Обычная статическая страница.</p>';
  await call('Page.navigate', { url: 'data:text/html,' + encodeURIComponent(html) }, sessionId); await call('Page.bringToFront', {}, sessionId);
  const { windowId } = await call('Browser.getWindowForTarget', { targetId: target.targetId }); await call('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  const sample = await call('Runtime.evaluate', { awaitPromise: true, returnByValue: true, expression: `(async()=>{const samples=[];let active=true;const frames=new Promise(resolve=>{const tick=time=>{if(!active)return;samples.push(time);if(samples.length===5)resolve(true);else requestAnimationFrame(tick)};requestAnimationFrame(tick)});let timer;const completed=await Promise.race([frames,new Promise(resolve=>timer=setTimeout(()=>resolve(false),2000))]);clearTimeout(timer);active=false;return{completed,samples,ready:document.readyState,visibility:document.visibilityState,focus:document.hasFocus(),width:innerWidth,height:innerHeight}})()` }, sessionId);
  result.frames = sample.result?.value ?? sample; result.geometry = await call('Page.getLayoutMetrics', {}, sessionId);
  try { const capture = await call('Page.captureScreenshot', { format: 'png', fromSurface: true, captureBeyondViewport: false }, sessionId); await writeFile(join(output, 'static.png'), Buffer.from(capture.data, 'base64')); result.captureCompleted = true; }
  catch (error) { result.captureCompleted = false; result.captureError = error.message; }
  result.jsAfter = await call('Runtime.evaluate', { returnByValue: true, expression: '({ready:document.readyState,title:document.title})' }, sessionId);
} catch (error) { result.failure = error.message; process.exitCode = 1; }
finally {
  if (result.failure && pageSession && socket?.readyState === WebSocket.OPEN) result.pageAfterFailure = await call('Runtime.evaluate', { returnByValue: true, expression: '({url:location.href,ready:document.readyState,visibility:document.visibilityState,focus:document.hasFocus(),width:innerWidth,height:innerHeight})' }, pageSession).catch(error => ({ error: error.message }));
  if (socket?.readyState === WebSocket.OPEN) { result.cpuAfter = await call('SystemInfo.getProcessInfo').catch(error => ({ error: error.message })); await call('Browser.close').catch(error => result.closeError = error.message); }
  if (!socket && child?.exitCode == null) child?.kill();
  socket?.close(); result.after = await state('after').catch(error => ({ error: error.message }));
  if (browserLog) { try { const file = join(output, 'chrome.log'), size = (await stat(file)).size; result.log = { file, bytes: size }; if (size <= 1024 * 1024) result.log.messages = (await readFile(file, 'utf8')).split(/\r?\n/).filter(line => /ERROR|FATAL|crash|renderer|denied/i.test(line)).slice(0, 100); } catch (error) { result.log = { error: error.message }; } }
  await save();
}
console.log(JSON.stringify({ output, desktop: result.before?.lockState, failure: result.failure, frames: result.frames, captureCompleted: result.captureCompleted, captureError: result.captureError, categories: result.categoryResponse }));
