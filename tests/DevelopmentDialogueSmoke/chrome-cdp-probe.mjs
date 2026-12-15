import { createServer } from 'node:http';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve } from 'node:path';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const endpoint = process.argv[2];
if (!/^http:\/\/127\.0\.0\.1:\d+$/.test(endpoint ?? '')) throw new Error('Pass the owned Chrome debug endpoint.');
const output = resolve('artifacts/coordinator-cdp-probe-' + Date.now()); await mkdir(output, { recursive: true });
const events = [], steps = [], pending = new Map(); let sequence = 0;
const version = await (await fetch(endpoint + '/json/version')).json();
const socket = new WebSocket(version.webSocketDebuggerUrl);
await new Promise((ok, fail) => { socket.addEventListener('open', ok, { once: true }); socket.addEventListener('error', fail, { once: true }); });
socket.addEventListener('message', event => {
  const data = JSON.parse(event.data), call = pending.get(data.id);
  if (call) { pending.delete(data.id); data.error ? call.reject(new Error(JSON.stringify(data.error))) : call.resolve(data.result); }
  else events.push(data);
});
async function call(method, params = {}, sessionId) {
  const id = ++sequence;
  const answer = new Promise((resolve, reject) => pending.set(id, { resolve, reject }));
  socket.send(JSON.stringify({ id, method, params, ...(sessionId ? { sessionId } : {}) }));
  let timeout;
  try { const result = await Promise.race([answer, new Promise((_, reject) => { timeout = setTimeout(() => reject(new Error('CDP timeout: ' + method)), 10000); })]); steps.push({ method, result }); return result; }
  finally { clearTimeout(timeout); pending.delete(id); }
}
const server = createServer((request, response) => { response.writeHead(200, { 'Content-Type': 'text/html; charset=utf-8' }); response.end('<!doctype html><meta charset=utf-8><title>Owned Chrome CDP probe</title><h1>Проверка Chrome без Playwright</h1>'); });
await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
let failure;
try {
  await call('Browser.getVersion');
  const targets = await call('Target.getTargets');
  const page = targets.targetInfos.find(target => target.type === 'page' && target.url === 'about:blank');
  if (!page) throw new Error('No owned blank page; no existing page is navigated.');
  const { sessionId } = await call('Target.attachToTarget', { targetId: page.targetId, flatten: true });
  await call('Runtime.evaluate', { expression: 'JSON.stringify({title:document.title,url:location.href,width:innerWidth,height:innerHeight})', returnByValue: true }, sessionId);
  await call('Page.navigate', { url: 'http://127.0.0.1:' + server.address().port }, sessionId);
  await call('Runtime.evaluate', { expression: 'document.title', returnByValue: true }, sessionId);
  const image = await call('Page.captureScreenshot', { format: 'png' }, sessionId);
  await writeFile(resolve(output, 'owned-chrome.png'), Buffer.from(image.data, 'base64'));
  steps.at(-1).result = { screenshot: 'owned-chrome.png' };
} catch (error) { failure = error.stack; process.exitCode = 1; }
finally { socket.close(); await new Promise(resolve => server.close(resolve)); await writeFile(resolve(output, 'result.json'), JSON.stringify({ passed: !failure, endpoint, steps, events, failure }, null, 2)); console.log(output, failure ?? 'PASS direct Chrome CDP'); }
