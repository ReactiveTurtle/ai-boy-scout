import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { spawn } from 'node:child_process';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const output = resolve(process.argv[2]); await mkdir(output, { recursive: false });
const navigation = process.argv.includes('--navigation');
const requests = [];
const server = createServer((request, response) => {
  requests.push({ method: request.method, path: request.url });
  if (request.url === '/clicked' && request.method === 'POST') { response.writeHead(200); return response.end('ok'); }
  response.writeHead(200, { 'Content-Type': 'text/html; charset=utf-8', 'Cache-Control': 'no-store' });
  if (request.url === '/native-window-next') return response.end('<!doctype html><html lang="ru"><meta charset="utf-8"><title>Переход работает</title><h1>Переход работает</h1></html>');
  response.end(`<!doctype html><html lang="ru"><meta charset="utf-8"><title>Проверка обычного Chrome</title><style>body{font:18px/1.5 system-ui;margin:48px;color:#1b2821}button{font:inherit;padding:12px 20px}</style><h1>Проверка обычного Chrome</h1><p>Тестовая страница, не интерфейс TodoGraph.</p><button onclick="fetch('/clicked',{method:'POST'}).then(()=>document.querySelector('#result').textContent='Управление работает')">Проверить управление</button><p id="result" role="status"></p></html>`);
});
await new Promise(done => server.listen(0, '127.0.0.1', done));
let code;
const args = ['-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', resolve('tests/WorktreeRemovalQueueSmoke/chrome-window.ps1'), '-Url', `http://127.0.0.1:${server.address().port}/native-window-check`, '-OutputDirectory', output];
try {
  const child = spawn('powershell.exe', [...args, '-Probe', '-WaitForUserFocus', ...(navigation ? ['-ProbeNavigation'] : [])], { stdio: 'inherit', windowsHide: true, timeout: 180000 });
  code = await new Promise((done, reject) => { child.once('error', reject); child.once('close', done); });
  assert.equal(code, 0, 'Native visible-Chrome window probe failed.');
  assert(requests.some(request => request.path === '/native-window-check'));
  assert(requests.some(request => request.path === '/clicked' && request.method === 'POST'));
  if (navigation) assert(requests.some(request => request.path === '/native-window-next' && request.method === 'GET'));
  console.log('PASS ordinary visible Chrome without CDP: real HTTP page, Windows UI Automation click, server-confirmed result and PNG. Not a TodoGraph UI check.');
} finally {
  const cleanup = spawn('powershell.exe', [...args, '-CloseOnly'], { stdio: 'inherit', windowsHide: true, timeout: 20000 });
  const cleanupCode = await new Promise((done, reject) => { cleanup.once('error', reject); cleanup.once('close', done); });
  await writeFile(join(output, 'requests.json'), JSON.stringify({ code, navigation, requests }, null, 2));
  server.closeAllConnections(); await new Promise(done => server.close(done));
  assert.equal(cleanupCode, 0, 'Owned Chrome cleanup needs inspection; no force applied.');
}
