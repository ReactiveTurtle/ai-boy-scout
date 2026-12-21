// POST-INSTALL ONLY. Actual configured host/CLI; never installs or creates native sessions.
import assert from 'node:assert/strict';
import { execFile } from 'node:child_process';
import { promisify } from 'node:util';
import { readFile, writeFile, mkdir, copyFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { createHash } from 'node:crypto';
import { setTimeout as pause } from 'node:timers/promises';
import { ownedConfig } from './runtime-safety.mjs';

export const canonicalRoot = 'D:/Projects/boy-scout';
export const store = 'C:/Users/denis.aktuganov/AppData/Local/boy-scout-opencode/wishes';
export const targetFingerprint = '48e52d4c541a3844694b18e3b77555991eefa3a325324718f52396c26ac1fd72';
export const oldFingerprint = 'cea93ebde28714f9144189a688d4fe13404e4a179d9ea53c6bef892bdcad0e91';
export const retained034Fingerprint = 'ef1fe7cf8f474fe4951ff8e2f5562821b9275004f6bb7f8433e794778f21c710';
export const targetPath = `${store}/0.3.6-${targetFingerprint.slice(0, 16)}`;
export const oldPath = `${store}/0.3.5-${oldFingerprint.slice(0, 16)}`;
export const retained034Path = `${store}/0.3.4-${retained034Fingerprint.slice(0, 16)}`;
export const packagedFiles = ['plugin.json', 'src/index.mjs', 'src/rpc.mjs', 'src/owner.mjs', 'src/reads.mjs', 'src/tui.tsx', 'src/tui-controller.mjs', 'dist/gui-experimental.cjs'];
export const normalize = p => resolve(p).replaceAll('\\', '/').toLowerCase();
const digest = value => createHash('sha256').update(value).digest('hex');
export function fingerprint(buffers, deployment) {
  const hash = createHash('sha256');
  for (const file of packagedFiles) { hash.update(file); hash.update(buffers[file]); }
  return hash.update(JSON.stringify(deployment)).digest('hex');
}
export function validateRelease(release) {
  assert.equal(release.id, 'boy-scout-wishes'); assert.equal(release.version, '0.3.6');
  assert.equal(release.fingerprint, targetFingerprint); assert.equal(release.packagePath, targetPath);
  assert.equal(release.repositoryRoot, canonicalRoot); assert(Number.isFinite(Date.parse(release.installedAt)));
}
export function rpcEnvelope(result, expectedError) {
  if (expectedError) {
    assert.notEqual(result.exit, 0, 'Error must be a nonzero actual host response');
    assert.equal(result.value.type, expectedError, JSON.stringify(result.value));
    assert.equal(typeof result.value.message, 'string');
    if (expectedError === 'unavailable') {
      assert.deepEqual(Object.keys(result.value.data).sort(), ['reason']);
      assert.equal(typeof result.value.data.reason, 'string');
    }
    return result.value;
  }
  assert.equal(result.exit, 0, JSON.stringify(result.value));
  assert(result.value && Object.hasOwn(result.value, 'output'), 'RPC result must be {output}, not {data}');
  return result.value.output;
}

// Persist OWN common-repository settings: per-invocation -c options alone do not
// reach wishes.ps1 -> Git worktree/commit children. Never changes user/global Git.
export async function initializeOwnedGitFixture(directory, emptyHooks, git) {
  await git(['init', '-q', '--template=', '-b', 'main'], directory);
  await git(['config', '--local', 'core.hooksPath', emptyHooks], directory);
  await git(['config', '--local', 'commit.gpgsign', 'false'], directory);
}

// Registration readiness is a prerequisite, not proof of the ownership refusal.
export async function verifyForeignRefusal(directory, activeCatalog, call) {
  await activeCatalog(directory, 'foreign-catalog.json');
  const reply = await call(directory, 'status', { directory }, 'unavailable');
  assert.match(reply.data.reason, /проекту-владельцу/);
}

// Approved036 boundary: host enforces type/length, owner enforces lowercase hex.
export async function verifyOperationFormatRefusals(directory, input, decision, call) {
  for (const requestId of ['A'.repeat(32), 'g'.repeat(32)]) {
    for (const [method, value] of [['inspectOperation', input], ['resolveInterrupted', decision]]) {
      const error = await call(directory, method, { ...value, requestId }, 'unavailable');
      assert.match(error.data.reason, /32 lowercase hex/);
    }
  }
  for (const expectedRevision of ['B'.repeat(64), 'g'.repeat(64)]) {
    const error = await call(directory, 'resolveInterrupted', { ...decision, expectedRevision }, 'unavailable');
    assert.match(error.data.reason, /64 lowercase hex/);
  }
}

async function main() {
  assert(process.env.BOY_SCOUT_VERIFY_SESSION, 'Use invoke-verify.ps1');
  assert.equal(process.argv.length, 4, 'Arguments: NEW output directory, installer release JSON file');
  const source = fileURLToPath(new URL('../../', import.meta.url));
  const out = resolve(process.argv[2]), releaseFile = resolve(process.argv[3]);
  assert.equal(normalize(resolve(out, '..')), normalize(join(source, 'artifacts')), 'Output must be a new direct child of own artifacts');
  const release = JSON.parse(await readFile(releaseFile, 'utf8')); validateRelease(release);
  await mkdir(out); // CREATE_ONLY: existing/unknown run never replayed under this path.
  const root = join(out, 'repo'), foreign = join(out, 'foreign'), checks = [], journal = [];
  const exec = promisify(execFile), env = { ...process.env };
  for (const key of ['BOY_SCOUT_VERIFY_SESSION', 'BOY_SCOUT_LOCK_PARENT', 'OPENCODE_SESSION_ID']) delete env[key];
  let step = 'immutable installed release proof', server, lease, originalId, writeDispatched = false, writeConfirmed = false, cleanup;
  const save = (name, value) => writeFile(join(out, name), JSON.stringify(value, null, 2));
  const json = async path => JSON.parse(await readFile(path, 'utf8'));
  const ps = text => `'${text.replaceAll("'", "''")}'`;
  async function run(file, args, cwd = root, expectedExit = 0) {
    let result;
    try { result = { exit: 0, ...await exec(file, args, { cwd, env, windowsHide: true, timeout: 60000, maxBuffer: 8 * 1024 * 1024, encoding: 'utf8' }) }; }
    catch (error) { result = { exit: error.code ?? null, stdout: error.stdout ?? '', stderr: error.stderr ?? '', error: error.message }; }
    journal.push({ step, file, args, cwd, ...result }); await save('journal.json', journal);
    if (expectedExit !== null) assert.equal(result.exit, expectedExit, result.stderr || result.error);
    return result;
  }
  const git = async (args, cwd = root) => (await run('git', ['-c', `core.hooksPath=${join(out, 'empty-hooks')}`, '-c', 'commit.gpgsign=false', ...args], cwd)).stdout.trim();
  const cli = async (...args) => JSON.parse((await run('pwsh', ['-NoProfile', '-File', join(root, 'scripts/wishes.ps1'), ...args, '-Json'])).stdout);
  async function service() {
    const url = (await run('opencode', ['service', 'status'], source)).stdout.trim();
    assert.match(url, /^http:\/\/127\.0\.0\.1:\d+$/);
    if (server) assert.equal(url, server, 'Original service changed; no reconnect/restart'); else server = url;
  }
  async function api(method, path, body) {
    await service();
    const reply = await run('opencode', ['api', method, path, ...(body ? ['--data', JSON.stringify(body)] : [])], source, null);
    await service(); // No explicit --server: normal configured authentication only.
    assert(typeof reply.exit === 'number', 'Transport outcome unavailable; no retry');
    return { ...reply, value: JSON.parse(reply.stdout) };
  }
  const location = directory => `location[directory]=${encodeURIComponent(directory)}`;
  async function call(directory, method, input, error) {
    return rpcEnvelope(await api('post', `/api/rpc/boy-scout-wishes/${method}?${location(directory)}`, { input }), error);
  }
  async function activeCatalog(directory, evidenceFile = directory === root ? 'fixture-catalog.json' : 'canonical-catalog.json') {
    let rows;
    for (let i = 0; i < 12; i++) {
      const reply = await api('get', `/api/plugin?${location(directory)}`); assert.equal(reply.exit, 0);
      assert.equal(normalize(reply.value.location.directory), normalize(directory), 'Actual catalog location differs');
      assert(Array.isArray(reply.value.data)); rows = reply.value.data.filter(p => p.id === 'boy-scout-wishes');
      await save(evidenceFile, rows);
      assert(rows.length <= 1, 'Duplicate plugin ID; STOP, no disable/new-ID/source fallback');
      if (rows.length === 1) {
        assert.equal(rows[0].source.type, 'local');
        assert.equal(normalize(rows[0].source.path), normalize(targetPath), 'Wrong actual catalog source');
        if (rows[0].state.status === 'active') { assert(rows[0].features.rpc); return rows[0]; }
        assert.notEqual(rows[0].state.status, 'failed', JSON.stringify(rows[0].state));
      }
      await pause(500); // Bounded READ-only config/catalog readiness, never POST retry.
    }
    assert.fail(`Installed active catalog unavailable: ${JSON.stringify(rows)}`);
  }
  async function packageProof(path, version, expected) {
    const deployment = await json(join(path, 'deployment.json'));
    assert.deepEqual(deployment, { repositoryRoot: canonicalRoot });
    const meta = await json(join(path, 'release.json')), pkg = await json(join(path, 'package.json'));
    assert.equal(meta.id, 'boy-scout-wishes'); assert.equal(pkg.name, 'boy-scout-wishes'); assert.equal(pkg.type, 'module');
    assert.deepEqual(pkg.exports, { '.': './src/index.mjs', './rpc': './src/rpc.mjs', './tui': './src/tui.tsx', './gui-experimental': './dist/gui-experimental.cjs' });
    assert.equal(meta.version, version); assert.equal(pkg.version, version); assert.equal(meta.fingerprint, expected);
    assert.equal(normalize(meta.packagePath), normalize(path)); assert.equal(meta.repositoryRoot, canonicalRoot);
    const buffers = {};
    for (const file of packagedFiles) buffers[file] = await readFile(join(path, file));
    assert.equal(JSON.parse(buffers['plugin.json']).version, version); assert.equal(JSON.parse(buffers['plugin.json']).id, 'boy-scout-wishes');
    assert.equal(fingerprint(buffers, deployment), expected);
    return { meta, deployment, hashes: Object.fromEntries(Object.entries(buffers).map(([f, b]) => [f, digest(b)])), metadataHashes: await Promise.all(['release.json', 'package.json', 'deployment.json'].map(async f => [f, digest(await readFile(join(path, f)))])) };
  }
  let oldBefore, retained034Before, installedBefore;
  try {
    installedBefore = await packageProof(targetPath, '0.3.6', targetFingerprint); assert.deepEqual(installedBefore.meta, release);
    oldBefore = await packageProof(oldPath, '0.3.5', oldFingerprint);
    retained034Before = await packageProof(retained034Path, '0.3.4', retained034Fingerprint);
    const sourceBuffers = {}; for (const f of packagedFiles) sourceBuffers[f] = await readFile(join(source, 'opencode/plugins/wishes', f));
    assert.equal(fingerprint(sourceBuffers, { repositoryRoot: canonicalRoot }), targetFingerprint);
    for (const f of packagedFiles) assert.equal(digest(sourceBuffers[f]), installedBefore.hashes[f]);
    const global = JSON.parse(await readFile('C:/Users/denis.aktuganov/.config/opencode/opencode.jsonc', 'utf8'));
    const own = global.plugins.filter(e => typeof e === 'object' && e?.options?.boyScoutWishes === true);
    assert.deepEqual(own, [{ package: targetPath, options: { repositoryRoot: canonicalRoot, boyScoutWishes: true } }]);
    const references = global.plugins.filter(e => (typeof e === 'string' ? e : e?.package)?.replaceAll('\\', '/').includes('/boy-scout-opencode/wishes/'));
    assert.equal(references.length, 1, 'Duplicate wishes package reference');
    assert(!global.plugins.some(e => typeof e === 'string' && ['-boy-scout-wishes', '-*', '-boy-scout.*'].includes(e)));
    const sourceIdentity = { head: await git(['rev-parse', 'HEAD'], source), main: await git(['rev-parse', 'main'], canonicalRoot) };
    assert.equal(await git(['rev-parse', 'main'], source), sourceIdentity.main, 'Own and canonical main differ');
    await save('package-proof-before.json', { release, installed: installedBefore, retained035: oldBefore, retained034: retained034Before, ownGlobalEntry: own, sourceIdentity });
    step = 'actual installed canonical catalog/status and foreign refusals';
    await activeCatalog(canonicalRoot);
    const status = await call(canonicalRoot, 'status', { directory: canonicalRoot });
    assert.equal(status.contract, 'wish-queue-status-v1'); assert.equal(status.capabilities.dependencyObservation, 'wish-dependencies-v1');
    assert.equal(status.capabilities.operationResolution, 'workspace-interruption-resolution-v1');
    assert.equal(status.capabilities.operationReconciliation, 'workspace-reconciliation-v1');
    await save('canonical-status.json', status); checks.push('installed036 fingerprint/catalog/status both22+29');
    // Foreign root is NEW/OWN, not a real user's project. No native session lookup.
    await mkdir(root); await mkdir(foreign); await mkdir(join(out, 'empty-hooks')); await mkdir(join(root, 'scripts'));
    for (const dir of [root, foreign]) await initializeOwnedGitFixture(dir, join(out, 'empty-hooks'), git);
    assert.equal(await git(['rev-parse', 'main'], source), sourceIdentity.main);
    assert.equal(await git(['rev-parse', 'main'], canonicalRoot), sourceIdentity.main);
    assert.equal(await git(['rev-parse', 'HEAD'], source), sourceIdentity.head, 'Source HEAD changed during run');
    const normalized = bytes => bytes.toString('utf8').replaceAll('\r\n', '\n');
    for (const name of ['wishes.ps1', 'workspace-lock.ps1', 'wish-lock-lifecycle.ps1', 'wish-pool-status.ps1', 'wish-pool-task.ps1']) {
      const file = `scripts/${name}`, current = await readFile(join(source, file)), canonical = await readFile(join(canonicalRoot, file));
      const main = (await run('git', ['show', `main:${file}`], source)).stdout;
      assert.equal(normalized(current), normalized(canonical), `Canonical drift: ${file}`); assert.equal(normalized(current), normalized(Buffer.from(main)), `Current-main drift: ${file}`);
      await copyFile(join(canonicalRoot, file), join(root, file));
    }
    await git(['config', 'user.name', 'owned-installed-host-fixture']); await git(['config', 'user.email', 'owned-host@example.invalid']);
    await writeFile(join(root, '.gitignore'), '/.agent-work/\n/artifacts/\n/opencode.jsonc\n');
    await git(['add', '.']); await git(['commit', '-qm', 'owned current canonical owner baseline']);
    const spoof = await call(canonicalRoot, 'status', { directory: foreign }, 'unavailable'); assert.match(spoof.data.reason, /Адрес RPC/);
    await verifyForeignRefusal(foreign, activeCatalog, call);
    step = 'own fixture canonical CLI setup';
    const invoke = `& ${ps(join(root, 'scripts/wishes.ps1'))}`;
    const setup = `$ErrorActionPreference='Stop'\n${invoke} add -Title 'Owned HOST operation' | Out-Null\n${invoke} claim -Id 1 -Session ses_ownedInstalledOperation -Agent pool-1 | Out-Null\n${invoke} add -Title 'Owned integrated dependency' | Out-Null\n${invoke} claim -Id 2 -Session ses_ownedInstalledIntegrated -Agent pool-2 | Out-Null\n${invoke} finish -Id 2 -Session ses_ownedInstalledIntegrated | Out-Null\n${invoke} add -Title 'Owned pending dependency' | Out-Null\n${invoke} add -Title 'Owned observer' | Out-Null\n${invoke} claim -Id 4 -Session ses_ownedInstalledObserver -Agent pool-2 | Out-Null\n${invoke} block -Id 4 -Session ses_ownedInstalledObserver -DependsOn 2,3 -Reason 'Owned installed host dependency fixture' | Out-Null\n`;
    await writeFile(join(out, 'setup.ps1'), setup); await run('pwsh', ['-NoProfile', '-File', join(out, 'setup.ps1')]);
    const interrupted = `$ErrorActionPreference='Stop'\n. ${ps(join(root, 'scripts/workspace-lock.ps1'))}\n. ${ps(join(root, 'scripts/wish-lock-lifecycle.ps1'))}\n$op=New-WorkspaceOperation ${ps(root)} ${ps(join(root, 'artifacts/build-test.lock'))} 'ses_ownedInstalledOperation' 'OWN inert installed-host command; NEVER EXECUTED'\n$op.data.requestId | Set-Content ${ps(join(out, 'original-id.txt'))}\nUpdate-WorkspaceOperation $op Queued @{position=1;queuedCount=1} $null\nUpdate-WorkspaceOperation $op Acquired $null $null\nUpdate-WorkspaceOperation $op Executing $null $null\n[Environment]::Exit(17)\n`;
    await writeFile(join(out, 'interrupted.ps1'), interrupted); await run('pwsh', ['-NoProfile', '-File', join(out, 'interrupted.ps1')], root, 17);
    originalId = (await readFile(join(out, 'original-id.txt'), 'utf8')).trim(); assert.match(originalId, /^[a-f0-9]{32}$/);
    const original = (await cli('list', '-Id', '1'))[0]; assert.equal(original.Session, 'ses_ownedInstalledOperation');
    const receiptPath = `${original.LockOperations.find(op => op.requestId === originalId).lockPath}.operations/${originalId}.json`;
    const receipt = await readFile(receiptPath); await writeFile(join(out, 'original-receipt-before.json'), receipt);
    await save('original-task-before.json', original);
    step = 'same installed source with OWN per-location options; fail closed if dedupe/override unsupported';
    lease = ownedConfig(join(root, 'opencode.jsonc'), JSON.stringify({ plugins: [{ package: targetPath, options: { repositoryRoot: root } }] }, null, 2));
    await save('config-publication.json', await lease.publish());
    await activeCatalog(root);
    const fixtureStatus = await call(root, 'status', { directory: root });
    assert.equal(fixtureStatus.tasks.length, 4); assert.equal(fixtureStatus.tasks.find(t => t.id === 1)?.session, original.Session);
    assert.equal(fixtureStatus.capabilities.operationResolution, 'workspace-interruption-resolution-v1');
    assert.equal(fixtureStatus.capabilities.dependencyObservation, 'wish-dependencies-v1');
    const dependency = fixtureStatus.tasks.find(t => t.id === 4).block;
    assert.deepEqual(dependency.dependsOn, [2, 3]); assert.deepEqual(dependency.observation.pendingIds, [3]); assert.deepEqual(dependency.observation.integratedIds, [2]);
    await save('fixture-status.json', fixtureStatus); checks.push('same-source single active catalog and OWN fixture identity;22 actual [3]/[2]');
    const input = { directory: root, taskId: 1, requestId: originalId };
    step = 'actual host valid inspect';
    const inspect = await call(root, 'inspectOperation', input); await save('inspect-before.json', inspect);
    assert.equal(inspect.requestId, originalId); assert.equal(inspect.taskId, 1); assert.equal(inspect.executionState, 'Unknown'); assert.equal(inspect.outcome, 'Unknown');
    assert.equal(inspect.reasonCode, 'LegacyScopeIncomplete'); assert.equal(inspect.canResolve, true); assert.equal(inspect.transitionEligible, false); assert.equal(inspect.lastResolution, null); assert.match(inspect.revision, /^[a-f0-9]{64}$/);
    step = 'actual host input/error schemas; no valid mutation';
    for (const patch of [{ taskId: 0 }, { requestId: '../x' }, { requestId: 17 }, { requestId: 'a'.repeat(33) }, { session: 'ses_foreign' }, { command: 'NEVER' }, { arbitrary: true }]) await call(root, 'inspectOperation', { ...input, ...patch }, 'rpc.invalid_input');
    const decision = { ...input, expectedRevision: inspect.revision, reason: 'Explicit OWN installed-host fixture decision; Unknown scope accepted', confirmed: true, acceptUnknownScope: true };
    for (const patch of [{ reason: '' }, { reason: 'x'.repeat(2001) }, { confirmed: false }, { acceptUnknownScope: false }, { expectedRevision: 'x' }, { expectedRevision: 17 }, { expectedRevision: 'a'.repeat(65) }, { session: 'ses_foreign' }, { command: 'NEVER' }, { arbitrary: true }, { taskId: -1 }, { requestId: 'x' }]) await call(root, 'resolveInterrupted', { ...decision, ...patch }, 'rpc.invalid_input');
    await verifyOperationFormatRefusals(root, input, decision, call);
    const missingReason = { ...decision }; delete missingReason.reason; await call(root, 'resolveInterrupted', missingReason, 'rpc.invalid_input');
    const mismatch = await call(root, 'inspectOperation', { ...input, directory: foreign }, 'unavailable'); assert.match(mismatch.data.reason, /Адрес RPC/);
    // Well-typed stale revision must be refused by owner, not confused with schema failure.
    const stale = await call(root, 'resolveInterrupted', { ...decision, expectedRevision: '0'.repeat(64) }, 'unavailable'); assert.match(stale.data.reason, /Наблюдение изменилось/);
    checks.push('actual host rpc.invalid_input + declared unavailable envelopes');
    assert.equal(((await cli('list', '-Id', '1'))[0].OperationResolutions ?? []).length, 0);
    const fresh = await call(root, 'inspectOperation', input); assert.equal(fresh.canResolve, true); decision.expectedRevision = fresh.revision;
    step = 'ONE actual host resolution of OWN inert original ID';
    await writeFile(join(out, 'write-intent.json'), JSON.stringify({ originalId, input: decision, state: 'Dispatching', noRetry: true }, null, 2), { flag: 'wx' });
    writeDispatched = true;
    try {
      const result = await call(root, 'resolveInterrupted', decision); await save('resolve-result.json', result);
      assert.equal(result.state, 'confirmed', 'Uncertain write; inspect original only, never replay');
      assert.equal(result.resolution.requestId, originalId); assert.equal(result.resolution.outcome, 'Unknown'); assert.equal(result.resolution.historicalScopeProven, false);
      writeConfirmed = true;
    } catch (error) {
      await save('write-uncertain.json', { originalId, error: error.message, noRetry: true });
      try { await save('uncertain-original-inspect.json', await call(root, 'inspectOperation', input)); }
      catch (inspectError) { await save('uncertain-inspect-error.json', { error: inspectError.message }); }
      throw error; // Even resolved readback cannot relabel uncertain transport PASS.
    }
    const after = await call(root, 'inspectOperation', input); await save('inspect-after.json', after);
    assert.equal(after.canResolve, false); assert.equal(after.executionState, 'Unknown'); assert.equal(after.outcome, 'Unknown'); assert.equal(after.transitionEligible, false);
    assert.equal(after.transitionAllowed, true); assert.equal(after.transitionBasis, 'OwnerResolution'); assert.equal(after.lastResolution.decision, 'InterruptedUnknown'); assert.equal(after.lastResolution.historicalScopeProven, false);
    assert.equal(after.lastResolution.outcome, 'Unknown'); assert.equal(after.lastResolution.requestId, originalId);
    // Readback only: do NOT send another valid resolve merely to test duplicate denial.
    const final = (await cli('list', '-Id', '1'))[0]; await save('task-after.json', final);
    assert.equal(final.OperationResolutions.length, 1); assert.equal(final.OperationResolutions[0].ownerSession, original.Session);
    assert.equal(final.OperationResolutions[0].requestId, originalId); assert.equal(final.OperationResolutions[0].outcome, 'Unknown');
    for (const key of ['Status', 'Session', 'Branch', 'Worktree', 'History', 'LockOperations']) assert.deepEqual(final[key], original[key], `Original ${key} changed`);
    assert.deepEqual(await readFile(receiptPath), receipt);
    const finalStatus = await call(root, 'status', { directory: root }); await save('fixture-final-status.json', finalStatus);
    assert.deepEqual(finalStatus.tasks.find(t => t.id === 4).block.observation.pendingIds, [3]); assert.deepEqual(finalStatus.tasks.find(t => t.id === 4).block.observation.integratedIds, [2]);
    checks.push('ONE confirmed actual host→atomic CLI event; original bytes/history unchanged; Unknown not PASS');
  } catch (error) {
    process.exitCode = 1; await save('failure.json', { step, error: error.stack, actual: error.actual, expected: error.expected, originalId, writeDispatched, writeConfirmed });
    console.error(`FAIL ${step}: ${error.message}; evidence=${out}`);
  } finally {
    if (lease) {
      try {
        cleanup = await lease.release(); assert.equal(cleanup.state, 'Removed'); await save('config-cleanup.json', cleanup);
        await readFile(join(root, 'opencode.jsonc')).then(() => assert.fail('Owned config still exists'), error => { assert.equal(error.code, 'ENOENT'); });
        // Successful run only: one final canonical catalog read. No more host probes after failure/uncertain write.
        if (process.exitCode !== 1) await activeCatalog(canonicalRoot);
      }
      catch (error) { process.exitCode = 1; cleanup = { state: 'Unknown', error: error.message }; await save('cleanup-failure.json', cleanup); }
    }
    try {
      if (retained034Before) assert.deepEqual(await packageProof(retained034Path, '0.3.4', retained034Fingerprint), retained034Before);
      if (oldBefore) assert.deepEqual(await packageProof(oldPath, '0.3.5', oldFingerprint), oldBefore);
      if (installedBefore) assert.deepEqual(await packageProof(targetPath, '0.3.6', targetFingerprint), installedBefore);
      const currentSource = {}; for (const f of packagedFiles) currentSource[f] = await readFile(join(source, 'opencode/plugins/wishes', f));
      assert.equal(fingerprint(currentSource, { repositoryRoot: canonicalRoot }), targetFingerprint, 'Final packaged source drift');
    } catch (error) { process.exitCode = 1; await save('immutable-package-drift.json', { error: error.message }); }
    await save('result.json', { passed: process.exitCode !== 1, step, server, originalId, checks, writeDispatched, writeConfirmed, actualHostRpc: true, ui: 'Human-waived; UNVERIFIED, not PASS', globalInstallPerformedByRunner: false, configCleanup: cleanup ?? 'NotPublished', nativeSessionsCreated: 0, retryAllowed: false });
    console.log(`Installed host proof saved: ${out}; passed=${process.exitCode !== 1}`);
  }
}
if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) await main();
