import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { mkdir, writeFile, readFile } from 'node:fs/promises';
import { randomUUID, createHash } from 'node:crypto';
import path from 'node:path';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
// Read-only production check: never Update/Recover/install a package, create a chat or submit a model prompt.
const child = spawn('powershell.exe', ['-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', 'scripts/update-todograph-plugin.ps1',
  '-Action', 'Info', '-SessionId', process.env.BOY_SCOUT_VERIFY_SESSION], { env: process.env, windowsHide: true });
let stdout = '', stderr = '';
child.stdout.on('data', bytes => { stdout += bytes.toString('utf8'); }); child.stderr.on('data', bytes => { stderr += bytes.toString('utf8'); });
const code = await new Promise((resolve, reject) => { child.on('error', reject); child.on('exit', resolve); });
assert.equal(code, 0, stdout + stderr);
assert.ok(stdout.includes('Available:') && stdout.includes('Локальный updater готов'), 'Installed Info/UTF-8 text is not confirmed: ' + stdout);
assert.equal(stdout.includes('\uFFFD'), false, 'CLI output contains decoding replacements');
async function json(endpoint) {
  const response = await fetch('http://127.0.0.1:5207' + endpoint, { signal: AbortSignal.timeout(15000) });
  assert.ok(response.ok && response.headers.get('content-type')?.includes('application/json'), 'Expected native JSON API: ' + endpoint);
  return response.json();
}
const health = await json('/api/health'), catalog = await json('/api/plugins');
assert.equal(health.status, 'ok'); assert.equal(catalog.apiVersion, 1); assert.ok(Array.isArray(catalog.plugins));
const hostBytes = await readFile('artifacts/todo-graph/TodoGraph.Plugins.Host.dll');
const directory = path.resolve('artifacts/plugin-maintenance', 'installed-' + randomUUID()); await mkdir(directory, { recursive: true });
await writeFile(path.join(directory, 'result.json'), JSON.stringify({ passed: true, installed: true, readOnly: true, action: 'Info', stdout,
  hostSha256: createHash('sha256').update(hostBytes).digest('hex'), health: health.status,
  runtimeModes: [...new Set(catalog.plugins.map(item => item.runtimeMode))],
  plugins: catalog.plugins.map(({ id, version, runtimeMode, ownerProjectId }) => ({ id, version, runtimeMode, ownerProjectId })), checkedAt: new Date().toISOString(),
  limits: 'Installed local same-user/elevation Info handshake + native API/catalog only. Actual Update/faults are tested on owned fixtures; no production package was changed.' }, null, 2));
console.log('PASS installed maintenance Info, readable UTF-8, native API/catalog; no package changes. ' + directory);
