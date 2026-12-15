import assert from 'node:assert/strict';
import { readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
// Only the failed browser owned by this task, never an arbitrary supplied profile.
const profile = resolve('artifacts/worktree-removal-queue/d1e98398b3844de592755ea4f631033e/normal-chrome-profile');
const [port, path] = (await readFile(join(profile, 'DevToolsActivePort'), 'utf8')).trim().split(/\r?\n/);
assert(/^\d+$/.test(port) && /^\/devtools\/browser\/[0-9a-f-]+$/i.test(path));
const version = await (await fetch(`http://127.0.0.1:${port}/json/version`, { signal: AbortSignal.timeout(5000) })).json();
assert.equal(new URL(version.webSocketDebuggerUrl).pathname, path, 'Port belongs to a different browser. Do not close it.');
const socket = new WebSocket(`ws://127.0.0.1:${port}${path}`);
try {
  const result = await new Promise((done, reject) => {
    const timer = setTimeout(() => reject(new Error('Owned Browser.close confirmation timeout')), 5000);
    socket.addEventListener('open', () => socket.send(JSON.stringify({ id: 1, method: 'Browser.close' })), { once: true });
    socket.addEventListener('message', event => { const data = JSON.parse(event.data); if (data.id === 1) { clearTimeout(timer); data.error ? reject(new Error(JSON.stringify(data.error))) : done({ acknowledged: true }); } });
    socket.addEventListener('error', () => { clearTimeout(timer); reject(new Error('Owned cleanup connection failed')); }, { once: true });
  });
  await writeFile('artifacts/permanent-removal-a82f19/owned-chrome-cleanup.json', JSON.stringify({ profile, ...result }, null, 2));
  console.log('PASS Browser.close acknowledged by the exact failed test profile. No personal browser was closed.');
} finally { socket.close(); }
