// Actual configured OpenCode host RPC; own existing CLI fixture only. No sessions,
// prompt, GLOBAL install, server start/restart, or replay of a resolution write.
import assert from 'node:assert/strict';
import { execFile } from 'node:child_process';
import { promisify } from 'node:util';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { createHash } from 'node:crypto';
import { setTimeout as pause } from 'node:timers/promises';
import { ownedConfig } from './runtime-safety.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const out = resolve(process.argv[2]), root = resolve(process.argv[3]);
const candidate = resolve('opencode/plugins/wishes');
assert.equal(root, resolve('artifacts/wish29-operations-cli-cfa639d8-87e5-4890-974a-05028aece3b7/repo'), 'Use the addressed OWN fixture root');
await mkdir(out); // Existing output is not retried under a new ID.
const exec = promisify(execFile), journal = [], checks = [], hash = value => createHash('sha256').update(value).digest('hex');
let step = 'preflight', server, baseline, touched = false, restored = false, originalReceipt, initialSources = [];
let configLease;
const config = join(root, 'opencode.jsonc');
const originalId = '32754d53f80348c0bb68715990700433';
const receiptPath = join(root, 'artifacts/build-test.lock.operations', `${originalId}.json`);
const inputs = ['package.json', 'plugin.json', 'deployment.json', 'src/index.mjs', 'src/rpc.mjs', 'src/owner.mjs', 'src/reads.mjs', 'src/tui-controller.mjs', 'src/tui.tsx'];
const hashes = {};
async function run(args) {
  try { const r = await exec('opencode', args, { cwd: root, windowsHide: true, timeout: 60000, maxBuffer: 4 * 1024 * 1024, encoding: 'utf8' }); return { exit: 0, stdout: r.stdout, stderr: r.stderr }; }
  catch (e) { if (typeof e.code !== 'number') throw e; return { exit: e.code, stdout: e.stdout, stderr: e.stderr }; }
}
async function running() {
  const result = await run(['service', 'status']);
  assert.equal(result.exit, 0, 'Existing service status failed; never auto-start');
  const url = result.stdout.trim();
  assert.match(url, /^http:\/\/127\.0\.0\.1:\d+$/);
  if (server) assert.equal(url, server, 'Service changed; do not reconnect/restart');
  else server = url;
}
async function api(method, path, body) {
  await running();
  // Normal configured CLI discovery supplies existing service authentication.
  // --server would deliberately select a different auth mode requiring a password.
  // Refuse a missing/changed service before dispatch; never retry the API call.
  const result = await run(['api', method, path, ...(body ? ['--data', JSON.stringify(body)] : [])]);
  await running();
  let value;
  try { value = JSON.parse(result.stdout); } catch { throw new Error(`Non-JSON host reply exit=${result.exit}: ${result.stderr || result.stdout}`); }
  journal.push({ step, method, path, body, ...result, value });
  await writeFile(join(out, 'rpc-journal.json'), JSON.stringify(journal, null, 2));
  return { ...result, value };
}
const location = `location[directory]=${encodeURIComponent(root)}`;
const catalog = async () => {
  const r = await api('get', `/api/plugin?${location}`);
  assert.equal(r.exit, 0); assert(Array.isArray(r.value.data));
  return r.value.data;
};
const normalize = path => resolve(path).replaceAll('\\', '/').toLowerCase();
async function call(method, input, expectedError) {
  const r = await api('post', `/api/rpc/boy-scout-wishes/${method}?${location}`, { input });
  if (expectedError) { assert.notEqual(r.exit, 0, `Expected ${expectedError}`); assert.equal(r.value.type, expectedError, JSON.stringify(r.value)); checks.push(`${method}: ${expectedError}`); }
  else { assert.equal(r.exit, 0, JSON.stringify(r.value)); assert('output' in r.value); }
  return r.value;
}
try {
  await running();
  for (const file of inputs) hashes[file] = hash(await readFile(join(candidate, file)));
  originalReceipt = await readFile(receiptPath);
  baseline = await readFile(config).catch(e => { if (e.code === 'ENOENT') return null; throw e; });
  await writeFile(join(out, 'config-baseline.json'), JSON.stringify({ path: config, absent: baseline === null, base64: baseline?.toString('base64') ?? null }, null, 2));
  assert.equal(baseline, null, 'Existing fixture config is not owned by this attempt; no overwrite/restore policy');
  const before = await catalog();
  await writeFile(join(out, 'catalog-before.json'), JSON.stringify(before, null, 2));
  const initial = before.filter(p => p.id === 'boy-scout-wishes');
  assert(initial.length <= 1, 'Duplicate baseline wishes registration');
  initialSources = initial.map(p => normalize(p.source.path)).sort();
  step = 'activate OWN location candidate';
  // Absent-only publication: CREATE_NEW (wx semantics), then a Windows kernel
  // read-sharing lease prevents replacement/writes until same-handle cleanup.
  // No check-then-write CAS or pathname unlink/restore is claimed.
  configLease = ownedConfig(config, JSON.stringify({ plugins: ['-boy-scout-wishes', { package: candidate, options: { repositoryRoot: root } }] }, null, 2));
  touched = true;
  await writeFile(join(out, 'config-publication.json'), JSON.stringify(await configLease.publish(), null, 2));
  let current;
  for (let attempt = 0; attempt < 12; attempt++) {
    current = (await catalog()).filter(p => p.id === 'boy-scout-wishes');
    if (current.length === 1 && current[0].state.status === 'active' && normalize(current[0].source.path) === normalize(candidate)) break;
    await pause(500);
  }
  await writeFile(join(out, 'catalog-candidate.json'), JSON.stringify(current, null, 2));
  assert.equal(current.length, 1, 'Duplicate candidate034 registrations');
  assert.equal(normalize(current[0].source.path), normalize(candidate), 'Host did not bind candidate source');
  assert.equal(current[0].state.status, 'active', JSON.stringify(current[0].state));
  step = 'actual valid inspect output and current owner capabilities';
  const status = (await call('status', { directory: root })).output;
  assert.equal(status.capabilities.operationResolution, 'workspace-interruption-resolution-v1');
  assert.equal(status.capabilities.dependencyObservation, 'wish-dependencies-v1');
  const input = { directory: root, taskId: 1, requestId: originalId };
  const view = (await call('inspectOperation', input)).output;
  assert.equal(view.requestId, originalId); assert.equal(view.outcome, 'Unknown');
  assert.equal(view.executionState, 'Unknown'); assert.equal(view.transitionEligible, false);
  assert.equal(view.lastResolution.decision, 'InterruptedUnknown'); assert.equal(view.lastResolution.historicalScopeProven, false);
  assert.equal(view.canResolve, false); assert.equal(typeof view.transitionAllowed, 'boolean');
  checks.push('real host inspect input/output validation: Unknown/history/fresh policy');
  step = 'actual host rejects invalid schema input before owner handler';
  for (const patch of [{ taskId: 0 }, { requestId: '../x' }, { session: 'ses_foreign' }, { Command: 'never execute' }, { arbitrary: true }])
    await call('inspectOperation', { ...input, ...patch }, 'rpc.invalid_input');
  const decision = { ...input, expectedRevision: view.revision, reason: 'Own schema refusal probe; no resolution intended', confirmed: true, acceptUnknownScope: true };
  for (const patch of [{ reason: '' }, { reason: 'x'.repeat(2001) }, { confirmed: false }, { acceptUnknownScope: false }, { expectedRevision: 'x' }, { session: 'ses_foreign' }, { command: 'never execute' }])
    await call('resolveInterrupted', { ...decision, ...patch }, 'rpc.invalid_input');
  step = 'registered declared unavailable error';
  const refusal = await call('inspectOperation', { ...input, directory: join(root, 'scripts') }, 'unavailable');
  assert.match(refusal.data.reason, /Адрес RPC/);
  const resolvedRefusal = await call('resolveInterrupted', decision, 'unavailable');
  assert.match(resolvedRefusal.data.reason, /нерешённый LegacyScopeIncomplete|Наблюдение изменилось/);
  assert.deepEqual(await readFile(receiptPath), originalReceipt, 'Existing resolved receipt changed');
  checks.push('properly typed refusal/error schema; original receipt byte-identical; no accepted write');
} catch (error) {
  process.exitCode = 1;
  await writeFile(join(out, 'failure.json'), JSON.stringify({ step, error: error.stack, actual: error.actual, expected: error.expected }, null, 2));
  console.error(`FAIL ${step}: ${error.stack}; evidence=${out}`);
} finally {
  if (touched) {
    try {
      step = 'restore exact OWN fixture config and normal location lifecycle';
      const cleanup = await configLease.release();
      await writeFile(join(out, 'config-cleanup.json'), JSON.stringify(cleanup, null, 2));
      assert.equal(cleanup.state, 'Removed', 'Publication not confirmed removed; preserve current file, no restore/delete fallback');
      const after = await catalog();
      await writeFile(join(out, 'catalog-restored.json'), JSON.stringify(after, null, 2));
      const active = after.filter(p => p.id === 'boy-scout-wishes');
      assert.deepEqual(active.map(p => normalize(p.source.path)).sort(), initialSources, 'Candidate did not unload / baseline sources differ');
      const bytes = await readFile(config).catch(e => { if (e.code === 'ENOENT') return null; throw e; });
      assert.deepEqual(bytes, baseline); restored = true;
    } catch (error) { process.exitCode = 1; await writeFile(join(out, 'cleanup-failure.txt'), error.stack); console.error(`Cleanup failed: ${error.message}`); }
  }
  const changed = [];
  for (const file of Object.keys(hashes)) if (hash(await readFile(join(candidate, file))) !== hashes[file]) changed.push(file);
  if (changed.length) process.exitCode = 1;
  const result = { passed: process.exitCode !== 1, server, root, candidate, checks, hashes, changed, restored, positiveHostWrite: false, positiveWriteGap: 'Accepted host write not executed; actual owner CLI positive proof is separate f0f6145, not host RPC proof.', nativeSessionsCreated: 0, globalInstall: false };
  await writeFile(join(out, 'result.json'), JSON.stringify(result, null, 2));
  console.log(JSON.stringify(result));
}
