import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { mkdir, writeFile } from 'node:fs/promises';
import { randomUUID, createHash } from 'node:crypto';
import { setTimeout as delay } from 'node:timers/promises';
import path from 'node:path';

// Explicit operational check: runs the STANDARD full updater, not a second publisher.
// No package installation/update, project mutation, prompt or application launch.
if (process.env.BOY_SCOUT_VERIFY_SESSION || process.env.BOY_SCOUT_UPDATE_SESSION) {
  throw new Error('Run outside wrappers: the standard updater owns update -> verify locks.');
}
const session = process.argv[2];
assert.match(session ?? '', /^[a-zA-Z0-9_.:-]+$/, 'Pass your stable SessionId.');
const output = path.resolve('artifacts/host-update-availability', `installed-${randomUUID()}`);
await mkdir(output, { recursive: true });
const base = 'http://127.0.0.1:5207';
const samples = [], markers = [];
let phase = 'waiting', done = false, log = '', launchError;
const catalog = async () => {
  const response = await fetch(base + '/api/plugins', { signal: AbortSignal.timeout(10000) });
  assert.ok(response.ok);
  const value = await response.json();
  assert.equal(value.errors.length, 0, 'Existing catalog has errors; do not silently restart a broken installation.');
  return value.plugins.map(({ id, version, runtimeMode, ownerProjectId }) => ({ id, version, runtimeMode, ownerProjectId }))
    .sort((a, b) => a.id.localeCompare(b.id));
};
async function sample() {
  const value = { at: new Date().toISOString(), phase };
  try {
    const health = await fetch(base + '/api/health', { signal: AbortSignal.timeout(1500) });
    value.health = health.status;
    value.ok = health.ok && (await health.json()).status === 'ok';
    const ui = await fetch(base + '/', { signal: AbortSignal.timeout(1500) });
    value.ui = ui.status;
    value.uiHash = createHash('sha256').update(await ui.text()).digest('hex');
    value.ok &&= ui.ok;
  } catch (error) { value.ok = false; value.error = error.message; }
  samples.push(value);
  return value;
}
const before = await catalog();
assert.ok((await sample()).ok, 'Initial API/UI readiness is required.');
const child = spawn('powershell.exe', ['-NoProfile', '-Command', `npm.cmd run update:todo-graph -- -SessionId '${session}'`],
  { windowsHide: true, env: process.env });
function receive(bytes) {
  const text = bytes.toString('utf8'); log += text; process.stdout.write(text);
  // Keep the entire stream because a marker may be split across native chunks.
  const next = log.includes('TodoGraph preparation verified. Stopping application') ? 'publication' :
    log.includes('Prepared TodoGraph host:') ? 'prepared' :
    log.includes('Preparing TodoGraph host in') ? 'preparation' : 'waiting';
  if (next !== phase) { phase = next; markers.push({ phase, at: new Date().toISOString() }); }
}
child.stdout.on('data', receive); child.stderr.on('data', receive);
const exit = new Promise(resolve => {
  child.on('error', error => { launchError = error.message; done = true; resolve(-1); });
  child.on('close', code => { done = true; resolve(code); });
});
while (!done) { await sample(); if (!done) await delay(500); }
const code = await exit;
await sample();
let after, failure;
try {
  assert.equal(code, 0, launchError ?? 'Standard updater failed; inspect update.log.');
  after = await catalog();
  assert.deepEqual(after, before, 'Installed plugin versions/ownership changed during the host-only update.');
  const preparing = samples.filter(item => item.phase === 'preparation');
  assert.ok(preparing.length > 0, 'No actual API/UI sample was captured during compilation.');
  assert.ok(preparing.every(item => item.ok), 'API/UI became unavailable before preparation finished.');
  assert.ok(samples.at(-1).ok, 'Final API/UI readiness is not confirmed.');
} catch (error) { failure = error.message; }
const result = { passed: !failure, failure, session, code, before, after, markers, samples,
  preparationSamples: samples.filter(item => item.phase === 'preparation').length,
  preparationFailures: samples.filter(item => item.phase === 'preparation' && !item.ok).length,
  unavailableSamples: samples.filter(item => !item.ok).length,
  scope: 'Actual standard full host update, API/UI polling every ~500ms plus request time; no plugin package changes. Not a browser/E2E or zero-downtime proof.' };
await writeFile(path.join(output, 'update.log'), log);
await writeFile(path.join(output, 'result.json'), JSON.stringify(result, null, 2));
console.log(`${failure ? 'FAIL' : 'PASS'} installed host update availability: ${output}`);
if (failure) { console.error(failure); process.exitCode = 1; }
