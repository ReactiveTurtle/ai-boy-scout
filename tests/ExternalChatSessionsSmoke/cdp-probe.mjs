import assert from 'node:assert/strict';
import { readFile, writeFile } from 'node:fs/promises';
import { resolve } from 'node:path';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const output = resolve(process.argv[2] ?? '');
assert(output.includes('installed-feed-'), 'Pass this check\'s owned installed-feed output directory.');
const lines = (await readFile(resolve(output, 'normal-chrome-profile/DevToolsActivePort'), 'utf8')).trim().split(/\r?\n/);
const port = Number(lines[0]); assert(Number.isInteger(port) && port > 0);
const response = await fetch(`http://127.0.0.1:${port}/json/version`, { signal: AbortSignal.timeout(5000) });
assert(response.ok); const version = await response.json();
const url = new URL(version.webSocketDebuggerUrl);
assert.equal(url.hostname, '127.0.0.1'); assert.equal(Number(url.port), port); assert.equal(url.pathname, lines[1]);
const socket = new WebSocket(url), pending = new Map(), results = [];
socket.addEventListener('message', event => { const data = JSON.parse(event.data); if (data.id && pending.has(data.id)) { pending.get(data.id)(data); pending.delete(data.id); } });
let id = 0;
async function command(method, params = {}, sessionId) {
  const commandId = ++id, start = Date.now(); let timer;
  try {
    const result = await new Promise((resolve, reject) => {
      pending.set(commandId, resolve); timer = setTimeout(() => { pending.delete(commandId); reject(new Error(method + ' timeout5000ms')); }, 5000);
      socket.send(JSON.stringify({ id: commandId, method, params, ...(sessionId ? { sessionId } : {}) }));
    });
    results.push({ method, milliseconds: Date.now() - start, response: result }); return result;
  } catch (error) { results.push({ method, error: error.message }); return {}; }
  finally { clearTimeout(timer); }
}
try {
  await new Promise((resolve, reject) => { const timer = setTimeout(() => reject(new Error('Websocket open timeout5000ms')), 5000); socket.addEventListener('open', () => { clearTimeout(timer); resolve(); }, { once: true }); socket.addEventListener('error', () => { clearTimeout(timer); reject(new Error('Owned websocket error')); }, { once: true }); });
  await command('Browser.getVersion');
  const targets = await command('Target.getTargets');
  const blank = targets.result?.targetInfos?.find(target => target.type === 'page' && target.url === 'about:blank');
  if (blank) {
    const attached = await command('Target.attachToTarget', { targetId: blank.targetId, flatten: true });
    if (attached.result?.sessionId) {
      await command('Runtime.evaluate', { expression: 'JSON.stringify({ready:document.readyState,url:location.href})', returnByValue: true }, attached.result.sessionId);
      await command('Target.detachFromTarget', { sessionId: attached.result.sessionId });
    }
  }
} finally {
  socket.close();
  await writeFile(resolve(output, 'cdp-probe.json'), JSON.stringify({ browser: version.Browser, results }, null, 2));
}
console.log(JSON.stringify({ browser: version.Browser, results }, null, 2));
