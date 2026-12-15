import { createServer } from 'node:http';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve } from 'node:path';
import { spawn } from 'node:child_process';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const fresh = process.argv[2] === '--fresh'; let endpoint = fresh ? null : process.argv[2], child;
const slowStartup = process.argv.includes('--slow-startup');
const foregroundBeforeNavigation = process.argv.includes('--foreground-before-navigation');
if (!fresh && !/^http:\/\/127\.0\.0\.1:\d+$/.test(endpoint ?? '')) throw new Error('Pass the owned Chrome debug endpoint or --fresh.');
const outputIndex = process.argv.indexOf('--output');
if (outputIndex >= 0 && !process.argv[outputIndex + 1]) throw new Error('--output requires an owned diagnostic directory.');
const output = resolve(outputIndex >= 0 ? process.argv[outputIndex + 1] : 'artifacts/coordinator-navigation-probe-' + Date.now()); await mkdir(output, { recursive: true });
if (fresh) {
  const profile = resolve(output, 'owned-profile'); await mkdir(profile, { recursive: true });
  child = spawn(resolve(process.env.PROGRAMFILES, 'Google/Chrome/Application/chrome.exe'), ['--start-maximized', '--no-first-run', '--no-default-browser-check', '--remote-debugging-port=0', '--user-data-dir=' + profile, 'about:blank'], { stdio: 'ignore' });
  const deadline = Date.now() + 20000;
  while (Date.now() < deadline) {
    try { const port = Number((await readFile(resolve(profile, 'DevToolsActivePort'), 'utf8')).split('\n')[0]); if (port > 0) { endpoint = 'http://127.0.0.1:' + port; break; } } catch { }
    await new Promise(resolve => setTimeout(resolve, 100));
  }
  if (!endpoint) { child.kill(); throw new Error('Owned Chrome did not expose CDP. ' + output); }
}
const events = [], requests = [], calls = [], pending = new Map(); let sequence = 0;
const save = () => writeFile(resolve(output, 'result.json'), JSON.stringify({ endpoint, fresh, slowStartup, foregroundBeforeNavigation, calls, requests, events }, null, 2));
const server = createServer((request, response) => {
  requests.push({ url: request.url, at: new Date().toISOString(), host: request.headers.host });
  response.writeHead(200, { 'Content-Type': 'text/html; charset=utf-8', 'Cache-Control': 'no-store', Connection: 'close' });
  response.end('<!doctype html><meta charset=utf-8><title>Owned HTTP navigation probe</title><h1>Проверка Chrome</h1>');
});
await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
const version = await (await fetch(endpoint + '/json/version')).json();
const socket = new WebSocket(version.webSocketDebuggerUrl);
await new Promise((ok, fail) => { socket.addEventListener('open', ok, { once: true }); socket.addEventListener('error', fail, { once: true }); });
socket.addEventListener('message', event => {
  const data = JSON.parse(event.data), call = pending.get(data.id);
  if (call) { pending.delete(data.id); data.error ? call.reject(new Error(JSON.stringify(data.error))) : call.resolve(data.result); }
  else if (!data.method?.startsWith('Network.dataReceived')) events.push({ ...data, observedAt: new Date().toISOString() });
});
async function call(method, params = {}, sessionId) {
  const id = ++sequence, entry = { method, params, sessionId, started: new Date().toISOString() }; calls.push(entry);
  const answer = new Promise((resolve, reject) => pending.set(id, { resolve, reject }));
  socket.send(JSON.stringify({ id, method, params, ...(sessionId ? { sessionId } : {}) }));
  let timeout;
  try { entry.result = await Promise.race([answer, new Promise((_, reject) => { timeout = setTimeout(() => reject(new Error('CDP timeout: ' + method)), slowStartup && method.startsWith('Page.') ? 60000 : 8000); })]); if (method === 'Page.navigate' && entry.result.errorText) throw new Error('Navigation failed: ' + entry.result.errorText); return entry.result; }
  catch (error) { entry.error = error.message; throw error; }
  finally { clearTimeout(timeout); pending.delete(id); entry.finished = new Date().toISOString(); await save(); }
}
const dataUrl = 'data:text/html,' + encodeURIComponent('<!doctype html><title>Owned data navigation probe</title><h1>Data URL</h1>');
const urls = [
  { url: dataUrl, startup: fresh },
  { url: dataUrl },
  { url: 'http://127.0.0.1:' + server.address().port + '/owned-http' },
];
try {
  await call('Browser.getVersion');
  for (const { url, startup } of urls) {
    let targetId;
    try {
      if (startup) { const targets = await call('Target.getTargets'); targetId = targets.targetInfos.find(target => target.type === 'page' && target.url === 'about:blank')?.targetId; if (!targetId) throw new Error('Owned startup page missing.'); }
      else ({ targetId } = await call('Target.createTarget', { url: 'about:blank' }));
      const { sessionId } = await call('Target.attachToTarget', { targetId, flatten: true });
      await call('Page.enable', {}, sessionId); await call('Network.enable', {}, sessionId);
      await call('Runtime.enable', {}, sessionId);
      await call('Runtime.evaluate', { expression: 'JSON.stringify({title:document.title,url:location.href,ready:document.readyState})', returnByValue: true }, sessionId);
      if (foregroundBeforeNavigation) {
        await call('Target.activateTarget', { targetId });
        await call('Page.bringToFront', {}, sessionId);
        await call('Runtime.evaluate', { expression: 'JSON.stringify({visible:document.visibilityState,focused:document.hasFocus(),width:innerWidth,height:innerHeight})', returnByValue: true }, sessionId);
      }
      await call('Page.navigate', { url }, sessionId);
      await call('Runtime.evaluate', { expression: 'JSON.stringify({title:document.title,url:location.href,ready:document.readyState})', returnByValue: true }, sessionId);
      await call('Page.getFrameTree', {}, sessionId);
    } catch (error) { console.error(url, error.message); }
    finally { if (targetId && !startup) await call('Target.closeTarget', { targetId }).catch(() => {}); }
  }
  if (fresh) {
    const entry = { method: 'Playwright.connect-and-navigate', started: new Date().toISOString() }; calls.push(entry);
    let browser;
    try {
      const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/workshop-images-browser-itr048-dc8cee/node_modules/playwright/index.mjs')));
      browser = await chromium.connectOverCDP(endpoint, { timeout: slowStartup ? 60000 : 15000 });
      const context = await browser.newContext({ viewport: null }), page = await context.newPage();
      await page.goto('http://127.0.0.1:' + server.address().port + '/playwright-http', { waitUntil: 'domcontentloaded', timeout: slowStartup ? 60000 : 15000 });
      entry.result = { title: await page.title(), viewport: await page.evaluate(() => ({ width: innerWidth, height: innerHeight })) };
      if (entry.result.title !== 'Owned HTTP navigation probe') throw new Error('Unexpected document.');
      await page.screenshot({ path: resolve(output, 'playwright-http.png'), timeout: 10000 });
    } catch (error) { entry.error = error.message; }
    finally { entry.finished = new Date().toISOString(); await save(); await browser?.close().catch(() => {}); }
  }
} finally {
  if (fresh) await call('Browser.close').catch(() => {});
  socket.close(); server.closeAllConnections(); await new Promise(resolve => server.close(resolve)); await save();
  console.log(output); console.log(JSON.stringify({ calls: calls.map(({ method, error }) => ({ method, error })), requests }));
}
if (calls.some(call => call.error)) process.exitCode = 1;
