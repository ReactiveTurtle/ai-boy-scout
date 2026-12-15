import assert from 'node:assert/strict';
import { readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
// Exact profile left by the failed owner-ui installed02 of THIS task. Never close another browser.
const root = resolve('artifacts/tasks-plugin/owner-ui-installed-026-7d3e61bf-02');
const profile = join(root, 'worktree-installed-chrome/normal-chrome-profile');
const [port, path] = (await readFile(join(profile, 'DevToolsActivePort'), 'utf8')).trim().split(/\r?\n/);
assert(/^\d+$/.test(port) && /^\/devtools\/browser\/[0-9a-f-]+$/i.test(path));
const version = await (await fetch(`http://127.0.0.1:${port}/json/version`, { signal: AbortSignal.timeout(5000) })).json();
assert.equal(new URL(version.webSocketDebuggerUrl).pathname, path, 'Port no longer belongs to the owned browser.');
const socket = new WebSocket(`ws://127.0.0.1:${port}${path}`);
try {
  const result = await new Promise((done, reject) => {
    const timer = setTimeout(() => reject(new Error('Owned Browser.close confirmation timeout')), 5000);
    const finish = value => { clearTimeout(timer); done(value); };
    socket.addEventListener('open', () => socket.send(JSON.stringify({ id: 1, method: 'Browser.close' })), { once: true });
    socket.addEventListener('message', event => { const data = JSON.parse(event.data); if (data.id === 1) data.error ? (clearTimeout(timer), reject(new Error(JSON.stringify(data.error)))) : finish({ acknowledged: true }); });
    socket.addEventListener('close', () => finish({ socketClosed: true }), { once: true });
    socket.addEventListener('error', () => { clearTimeout(timer); reject(new Error('Owned cleanup connection failed')); }, { once: true });
  });
  await writeFile(join(root, 'owned-chrome-cleanup.json'), JSON.stringify({ profile, ...result }, null, 2));
  console.log('Exact owned Chrome cleanup: ' + JSON.stringify(result));
} finally { socket.close(); }
