import assert from 'node:assert/strict';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchChrome } from '../ProjectContentSmoke/chrome.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const output = resolve(process.env.COMPACT_OUTPUT ?? `artifacts/worktree-compact/chrome-bootstrap-${Date.now()}`);
await mkdir(output, { recursive: true });
process.env.DEBUG = 'pw:protocol,pw:browser';
process.env.PROJECT_CONTENT_CHROME_MODE = 'normal';
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs')));
const result = { startedAt: new Date().toISOString(), applicationNavigated: false, diagnosticsOnly: true };
let owned;
try {
  owned = await launchChrome(chromium, output);
  result.connected = true;
  result.contexts = owned.browser.contexts().length;
} catch (error) {
  result.connected = false; result.failure = error.stack;
} finally {
  if (owned) {
    await owned.close().catch(error => result.closeError = error.message);
  } else {
    // The launcher can re-exec on Windows. The endpoint is read only from this
    // newly owned profile, never from a user browser or a system-wide port scan.
    let socket;
    try {
      const [port, path] = (await readFile(join(output, 'normal-chrome-profile/DevToolsActivePort'), 'utf8')).trim().split(/\r?\n/);
      assert(/^\d+$/.test(port) && Number(port) > 0 && Number(port) < 65536 && /^\/devtools\/browser\/[0-9a-f-]+$/i.test(path));
      socket = new WebSocket(`ws://127.0.0.1:${port}${path}`);
      result.ownedClose = await new Promise((done, reject) => {
        const timer = setTimeout(() => reject(new Error('Owned Browser.close confirmation timeout')), 5000);
        const finish = value => { clearTimeout(timer); done(value); };
        socket.addEventListener('open', () => socket.send(JSON.stringify({ id: 1, method: 'Browser.close' })), { once: true });
        socket.addEventListener('message', event => { const data = JSON.parse(event.data); if (data.id === 1) finish(data.error ? { error: data.error } : { acknowledged: true }); });
        socket.addEventListener('error', () => { clearTimeout(timer); reject(new Error('Owned Browser.close socket error')); }, { once: true });
        socket.addEventListener('close', () => finish({ socketClosed: true }), { once: true });
      });
    } catch (error) { result.closeError = error.message; }
    finally { socket?.close(); }
  }
  result.finishedAt = new Date().toISOString();
  await writeFile(join(output, 'result.json'), JSON.stringify(result, null, 2));
  console.log(JSON.stringify({ output, ...result }, null, 2));
}
if (!result.connected) process.exitCode = 1;
