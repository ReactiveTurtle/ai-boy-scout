// POST-INSTALL ONLY. Actual configured host/CLI; never installs or creates native sessions.
import assert from 'node:assert/strict';
import { execFile } from 'node:child_process';
import { promisify } from 'node:util';
import { readFile, writeFile, mkdir, realpath } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { createHash } from 'node:crypto';
import { setTimeout as pause } from 'node:timers/promises';
import { ownedConfig } from './runtime-safety.mjs';
import { loadInstalledSdk, createInstalledTransport, DefinitiveReplyEvidenceError, validateManagedDiscoveryPolicy, expectedManagedURL, managedSecurityContext } from './installed-sdk-transport.mjs';

export const canonicalRoot = 'D:/Projects/boy-scout';
export const store = 'C:/Users/denis.aktuganov/AppData/Local/boy-scout-opencode/wishes';
export const targetFingerprint = '48e52d4c541a3844694b18e3b77555991eefa3a325324718f52396c26ac1fd72';
export const oldFingerprint = 'cea93ebde28714f9144189a688d4fe13404e4a179d9ea53c6bef892bdcad0e91';
export const retained034Fingerprint = 'ef1fe7cf8f474fe4951ff8e2f5562821b9275004f6bb7f8433e794778f21c710';
export const targetPath = `${store}/0.3.6-${targetFingerprint.slice(0, 16)}`;
export const oldPath = `${store}/0.3.5-${oldFingerprint.slice(0, 16)}`;
export const retained034Path = `${store}/0.3.4-${retained034Fingerprint.slice(0, 16)}`;
export const packagedFiles = ['plugin.json', 'src/index.mjs', 'src/rpc.mjs', 'src/owner.mjs', 'src/reads.mjs', 'src/tui.tsx', 'src/tui-controller.mjs', 'dist/gui-experimental.cjs'];
export const cliSourceFiles = ['wishes.ps1', 'workspace-lock.ps1', 'wish-lock-lifecycle.ps1', 'wish-pool-status.ps1', 'wish-pool-task.ps1'].map(name => `scripts/${name}`);
export const normalize = p => resolve(p).replaceAll('\\', '/').toLowerCase();
const digest = value => createHash('sha256').update(value).digest('hex');
export function verifyCliSnapshotFile(file, committed, current, canonical) {
  assert(cliSourceFiles.includes(file), `Unexpected CLI snapshot file: ${file}`);
  const normalized = bytes => bytes.toString('utf8').replaceAll('\r\n', '\n');
  assert.equal(normalized(current), normalized(committed), `Source snapshot drift: ${file}`);
  assert.equal(normalized(canonical), normalized(committed), `Canonical snapshot drift: ${file}`);
  return Buffer.from(canonical); // Copy these validated bytes, never reread a mutable path.
}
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
// Fixed addressed test targets shared by readonly/full probes. Historical036
// constants/validator stay unchanged; never infer a target from catalog/config.
export const readonlyTargets = Object.freeze({
  '036': Object.freeze({ id: 'boy-scout-wishes', version: '0.3.6', packagePath: targetPath,
    fingerprint: targetFingerprint, repositoryRoot: canonicalRoot }),
  '038': Object.freeze({ id: 'boy-scout-wishes', version: '0.3.8',
    packagePath: `${store}/0.3.8-c0c429d5f3a81088`,
    fingerprint: 'c0c429d5f3a81088dbcce9a7a6612d06eb32843ebba9411a42231eb45e8ea678', repositoryRoot: canonicalRoot }),
});
export function readonlyTarget(selector = '036') {
  assert(typeof selector === 'string' && Object.hasOwn(readonlyTargets, selector), 'Unknown explicit readonly target; no calls');
  return readonlyTargets[selector];
}
export function validateReadonlyRelease(release, selector = '036') {
  const profile = readonlyTarget(selector);
  for (const key of ['id', 'version', 'packagePath', 'fingerprint', 'repositoryRoot'])
    assert.equal(release[key], profile[key], `Readonly release ${key} differs from explicit target`);
  assert(Number.isFinite(Date.parse(release.installedAt)), 'Readonly release installedAt invalid');
  return profile;
}
export const fullBoundaryArgument = '--acknowledge-discovery-before-origin-check-and-redirects';
export function fullTargetOptions(args) {
  assert(args.length === 3 || args.length === 4, 'Arguments: NEW output, release JSON, explicit boundary acknowledgement, optional --target=036|038');
  assert.equal(args[2], fullBoundaryArgument, 'Explicit discovery/redirect acknowledgement required');
  const target = args.length === 3 ? '036' : /^--target=(036|038)$/.exec(args[3])?.[1];
  const profile = readonlyTarget(target ?? null);
  if (target === '038') assert.equal(normalize(args[1]), normalize(join(profile.packagePath, 'release.json')), 'FULL038 requires original installed release.json');
  const policy = { mode: 'official-managed-discovery', expectedURL: expectedManagedURL,
    securityContext: managedSecurityContext, acknowledgeDiscoveryBeforeOriginCheck: true };
  validateManagedDiscoveryPolicy(policy);
  return { target, profile, policy };
}
export function validateFullArtifact(release, pkg, deployment, buffers, target) {
  const profile = validateReadonlyRelease(release, target);
  assert.equal(pkg.name, profile.id); assert.equal(pkg.version, profile.version); assert.equal(pkg.type, 'module');
  assert.deepEqual(pkg.exports, { '.': './src/index.mjs', './rpc': './src/rpc.mjs', './tui': './src/tui.tsx', './gui-experimental': './dist/gui-experimental.cjs' });
  assert.deepEqual(deployment, { repositoryRoot: profile.repositoryRoot });
  const plugin = JSON.parse(buffers['plugin.json'].toString('utf8'));
  assert.equal(plugin.id, profile.id); assert.equal(plugin.version, profile.version);
  assert.equal(fingerprint(buffers, deployment), profile.fingerprint, 'Exact installed target fingerprint required');
  return profile;
}
export function validateFullGlobal(global, target) {
  const profile = readonlyTarget(target);
  const own = global.plugins.filter(e => typeof e === 'object' && e?.options?.boyScoutWishes === true);
  assert.deepEqual(own, [{ package: profile.packagePath, options: { repositoryRoot: canonicalRoot, boyScoutWishes: true } }]);
  const references = global.plugins.filter(e => (typeof e === 'string' ? e : e?.package)?.replaceAll('\\', '/').includes('/boy-scout-opencode/wishes/'));
  assert.equal(references.length, 1, 'Duplicate wishes package reference');
  assert(!global.plugins.some(e => typeof e === 'string' && ['-boy-scout-wishes', '-*', '-boy-scout.*'].includes(e)));
  return own; // Never persist unrelated global settings/secrets.
}
export function fullCatalogRows(catalog, directory, target) {
  const profile = readonlyTarget(target);
  assert.equal(normalize(catalog.location.directory), normalize(directory), 'Actual catalog location differs');
  assert(Array.isArray(catalog.data)); const rows = catalog.data.filter(p => p.id === profile.id);
  assert(rows.length <= 1, 'Duplicate plugin ID; STOP, no disable/new-ID/source fallback');
  if (rows.length) {
    assert.equal(rows[0].source.type, 'local');
    assert.equal(normalize(rows[0].source.path), normalize(profile.packagePath), 'Wrong actual catalog source');
    assert.notEqual(rows[0].state.status, 'failed');
    if (rows[0].state.status === 'active') assert.equal(rows[0].features.rpc, true);
  }
  return rows;
}
export function fullSourceProvenance(target, working, installed, reviewed036) {
  const profile = readonlyTarget(target), deployment = { repositoryRoot: canonicalRoot };
  assert.equal(fingerprint(installed, deployment), profile.fingerprint);
  assert.equal(fingerprint(reviewed036, deployment), targetFingerprint, 'Reviewed retained036 baseline drift');
  const workingFingerprint = fingerprint(working, deployment);
  if (target === '036') {
    assert.equal(workingFingerprint, targetFingerprint, 'Historical036 requires strict full working-source identity');
    for (const file of packagedFiles) assert.equal(digest(working[file]), digest(installed[file]));
  }
  const core = {};
  for (const file of ['src/rpc.mjs', 'src/owner.mjs', 'src/index.mjs']) {
    const normalizeEol = bytes => bytes.toString('utf8').replaceAll('\r\n', '\n');
    assert.equal(normalizeEol(installed[file]), normalizeEol(reviewed036[file]), `Semantic installed core drift: ${file}; independent security review required`);
    core[file] = digest(normalizeEol(installed[file]));
  }
  return { target, installedFingerprint: profile.fingerprint, workingFingerprint,
    workingEqualsInstalled: workingFingerprint === profile.fingerprint,
    mode: target === '036' ? 'strict-working-source036' : 'exact-installed038-artifact-reviewed036-core',
    reviewed036Fingerprint: targetFingerprint, normalizedCoreHashes: core,
    workingHashes: Object.fromEntries(packagedFiles.map(file => [file, digest(working[file])])) };
}
export function rpcEnvelope(result, expectedError) {
  if (result.workflowFailed) throw new DefinitiveReplyEvidenceError(result);
  assert.equal(typeof result.exit, 'number', 'Unknown transport exit is not a definitive RPC response');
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

export const narrowAllowedOperations = Object.freeze(['connect', 'catalog', 'rpc.inspectOperation']);
// Prepared scenario ONLY; no CLI, autoconnect, fixture or full-runner invocation.
// Strict-origin-before-discovery remains UNSUPPORTED. Explicit managed mode
// acknowledges that boundary; it is not a new SDK capability or identity proof.
export async function narrowInvalidTaskProbe({ transport, policy, target = '036' } = {}) {
  const profile = readonlyTarget(target); // BEFORE connect; no arbitrary expected source.
  const managed = policy?.mode === 'official-managed-discovery';
  if (managed) {
    validateManagedDiscoveryPolicy(policy);
    assert.equal(transport?.originBeforeDiscovery, 'Unsupported', 'Managed mode must truthfully declare discovery boundary');
  } else {
    assert(policy?.expectedIdentity && policy.securityContext, 'Explicit expected identity/context policy required; no calls');
    const { url, pid, version } = policy.expectedIdentity;
    assert.match(url, /^http:\/\/127\.0\.0\.1:\d+$/); assert(Number.isSafeInteger(pid) && pid > 0);
    assert(typeof version === 'string' && version && !/unknown/i.test(version));
    assert(typeof policy.securityContext === 'string' && !/unknown/i.test(policy.securityContext));
    assert.equal(policy.mode, 'offline-mock-only', 'Strict origin before discovery UNSUPPORTED; unknown mode blocked');
    assert.equal(transport?.originBeforeDiscovery, 'OfflineMockOnly', 'Strict origin before discovery UNSUPPORTED; no calls');
  }
  const trace = [];
  const identity = await transport.connect(policy); trace.push('connect');
  if (managed) {
    assert.equal(identity.url, policy.expectedURL); assert(Number.isSafeInteger(identity.pid) && identity.pid > 0);
    assert(typeof identity.version === 'string' && identity.version.length > 0);
    assert.equal(transport.securityContext, policy.securityContext); // Context MODE label, not a cryptographic proof.
  } else assert.deepEqual(identity, { ...policy.expectedIdentity, securityContext: policy.securityContext }, 'Expected identity/context changed');
  const catalog = await transport.catalog(canonicalRoot); trace.push('catalog');
  try {
    if (catalog.workflowFailed) throw new DefinitiveReplyEvidenceError(catalog, identity);
    assert.equal(catalog.exit, 0); assert.equal(normalize(catalog.value.location.directory), normalize(canonicalRoot));
    const rows = catalog.value.data.filter(row => row.id === 'boy-scout-wishes');
    assert.equal(rows.length, 1, 'Expected exactly ONE wishes registration');
    assert.equal(rows[0].state.status, 'active'); assert.equal(rows[0].source.type, 'local');
    assert.equal(normalize(rows[0].source.path), normalize(profile.packagePath)); assert.equal(rows[0].features.rpc, true);
  } catch (error) { error.reply = catalog; throw error; }
  const reply = await transport.rpc(canonicalRoot, 'inspectOperation', {
    directory: canonicalRoot, taskId: 0, requestId: '00000000000000000000000000000000',
  }); trace.push('rpc.inspectOperation');
  try {
    const error = rpcEnvelope(reply, 'rpc.invalid_input');
    assert.equal(reply.status, 400); assert.equal(error._tag, 'RpcError');
    assert.match(error.message, /taskId/); assert.match(error.message, /greater than or equal to 1/);
  } catch (error) { error.reply = reply; throw error; }
  return { passed: true, trace, identity, reply }; // TERMINAL: no subsequent health/business call.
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

// Test-only acceptance boundary. Production schemas and RAW owner stay strict.
export const rawInputRefusal = 'Нужны рабочая копия, номер задачи и исходный ID операции (32 lowercase hex).';
export const rawRevisionRefusal = 'Нужны свежая проверка (revision: 64 lowercase hex), причина до 2000 символов и явное подтверждение неизвестного scope.';
export const staleRevisionRefusal = 'Наблюдение изменилось. Повторите проверку исходного ID и подтвердите решение заново; запись не отправлялась.';
const hexRevision = value => typeof value === 'string' && /^[a-f0-9]{64}$/.test(value);
export function assertProbeState(state, original, events = 0) {
  const { OperationResolutions: currentEvents, ...current } = state.task;
  const { OperationResolutions: originalEvents, ...before } = original.task;
  // Current canonical list adds a derived fingerprint of the entire task file.
  // ONLY the one expected event may change that fingerprint, not its semantics
  // or any durable original metadata. Negatives retain exact projection equality.
  if (events === 1 && (current.HistoryContinuity || before.HistoryContinuity)) {
    for (const task of [current, before]) {
      assert(hexRevision(task.HistoryContinuity?.revision), 'Canonical history projection revision invalid');
      const { revision, ...continuity } = task.HistoryContinuity;
      task.HistoryContinuity = continuity;
    }
  }
  assert.deepEqual(current, before, 'OWN metadata changed outside resolution events');
  assert.deepEqual(state.receipt, original.receipt, 'Original receipt bytes changed');
  assert.equal((state.task.OperationResolutions ?? []).length, events, 'Unexpected resolution event count');
}
function assertFreshTarget(view, input, original) {
  assert.equal(view.taskId, input.taskId); assert.equal(view.requestId, input.requestId);
  assert.equal(view.command, original.task.LockOperations.find(op => op.requestId === input.requestId)?.command);
  assert(hexRevision(view.revision)); assert.equal(view.canResolve, true); assert.equal(view.lastResolution, null);
}
function ownerRefusal(reply, reason) { const value = rpcEnvelope(reply, 'unavailable'); assert.equal(value.data.reason, reason); }
function extraRefusal(reply, allowStale = false) {
  if (reply.value?.type === 'rpc.invalid_input') { rpcEnvelope(reply, 'rpc.invalid_input'); return 'schema-refusal'; }
  const value = rpcEnvelope(reply, 'unavailable');
  assert(value.data.reason === rawInputRefusal || (allowStale && value.data.reason === staleRevisionRefusal), 'Unrecognized extra-field refusal');
  return value.data.reason === rawInputRefusal ? 'raw-owner-refusal' : 'stale-owner-refusal';
}
export async function inspectExtraProbe({ input, patch, original, readState, inspect, send, record }) {
  assert.equal(Object.keys(patch).length, 1); assert(['session', 'command', 'arbitrary'].includes(Object.keys(patch)[0]));
  assertProbeState(await readState(), original);
  const baseline = await inspect(); assertFreshTarget(baseline, input, original);
  const reply = await send({ ...input, ...patch });
  if (reply.workflowFailed) throw new DefinitiveReplyEvidenceError(reply);
  assertProbeState(await readState(), original);
  let mode;
  if (reply.exit === 0) {
    const output = rpcEnvelope(reply);
    assert.equal(typeof baseline.checkedAt, 'string'); assert.equal(typeof output.checkedAt, 'string');
    const { checkedAt: baselineTime, ...before } = baseline;
    const { checkedAt: outputTime, ...after } = output;
    assert.deepEqual(after, before, 'Extra-field inspect changed semantic output');
    mode = 'identical-inspect-output'; // Where normalization happened remains UNKNOWN.
  } else mode = extraRefusal(reply);
  await record({ patch, mode, baseline, reply, originalMetadataUnchanged: true });
  return mode;
}
export function createResolveProbes({ input, reason, original, negativeTotal, readState, inspect, persistIntent, send, record }) {
  const tracking = { writeDispatched: false, positiveWriteDispatched: false, writeConfirmed: false,
    resolveAttempts: 0, negativeCompleted: 0, negativeTotal, positiveAttempts: 0, stopped: false, attempts: [] };
  const used = new Set();
  function confirmAck(attempt) {
    assert.equal(attempt.reply.exit, 0);
    const output = attempt.reply.value?.output;
    assert.equal(output?.state, 'confirmed', 'Uncertain positive response; original read only, never replay');
    assert.equal(output.resolution.requestId, input.requestId); assert.equal(output.resolution.outcome, 'Unknown');
    assert.equal(output.resolution.historicalScopeProven, false);
    tracking.writeConfirmed = true; attempt.ackConfirmed = true;
  }
  async function saveAttempt(attempt) {
    try { await record(attempt); }
    catch { attempt.evidenceRecordFailed = true; throw new Error('Resolve evidence recording failed; STOP, no replay'); }
  }
  async function run(probe, positive) {
    let attempt;
    try {
      assert(!tracking.stopped, 'STOP latched: no further resolve attempts');
      assert(/^[a-z0-9-]+$/.test(probe.id) && !used.has(probe.id), 'Probe ID invalid/already consumed'); used.add(probe.id);
      if (positive) { assert.equal(tracking.negativeCompleted, negativeTotal, 'All negative probes must finish first'); assert.equal(tracking.positiveAttempts, 0); }
      assertProbeState(await readState(), original);
      const fresh = await inspect(); assertFreshTarget(fresh, input, original);
      const stale = `${fresh.revision[0] === '0' ? '1' : '0'}${fresh.revision.slice(1)}`;
      assert(hexRevision(stale) && stale !== fresh.revision);
      const payload = { ...input, expectedRevision: positive ? fresh.revision : stale, reason, acceptUnknownScope: true, confirmed: true, ...(positive ? {} : probe.patch) };
      for (const key of probe.omit ?? []) delete payload[key];
      if (!positive) {
        if (probe.invalidRevision) assert(!hexRevision(payload.expectedRevision), 'Dedicated invalid revision must NOT be valid/fresh');
        else assert.equal(payload.expectedRevision, stale, 'Negative resolve must use guarded stale revision');
      }
      attempt = { originalId: input.requestId, probeId: probe.id, type: positive ? 'positive' : 'negative', kind: probe.kind,
        input: structuredClone(payload), freshRevision: fresh.revision, noRetry: true, state: 'Dispatching', beforeEvents: 0 };
      await persistIntent(attempt); // CREATE_ONLY and awaited BEFORE EVERY potential mutation.
      tracking.attempts.push(attempt); tracking.writeDispatched = true; tracking.resolveAttempts++;
      if (positive) { tracking.positiveWriteDispatched = true; tracking.positiveAttempts++; }
      try { attempt.reply = await send(payload); }
      catch (error) {
        if (error instanceof DefinitiveReplyEvidenceError) {
          attempt.reply = error.reply;
          if (positive) try { confirmAck(attempt); } catch { attempt.ackValidationFailed = true; }
        }
        throw error;
      }
      if (positive) {
        rpcEnvelope(attempt.reply); confirmAck(attempt);
        // Definitive ACK is a fact even if later CLI/health/readback is unavailable.
        attempt.state = 'ConfirmedAckPendingReadback'; await saveAttempt(attempt);
      } else if (probe.kind === 'schema') rpcEnvelope(attempt.reply, 'rpc.invalid_input');
      else if (probe.kind === 'extra') attempt.refusal = extraRefusal(attempt.reply, true);
      else ownerRefusal(attempt.reply, { 'request-format': rawInputRefusal, 'revision-format': rawRevisionRefusal, stale: staleRevisionRefusal }[probe.kind]);
      attempt.afterState = await readState();
      assertProbeState(attempt.afterState, original, positive ? 1 : 0);
      if (positive) {
        const event = attempt.afterState.task.OperationResolutions[0];
        assert.equal(event.ownerSession, original.task.Session); assert.equal(event.requestId, input.requestId);
        assert.equal(event.outcome, 'Unknown'); assert.equal(event.historicalScopeProven, false);
      } else tracking.negativeCompleted++;
      attempt.state = positive ? 'ConfirmedOneEvent' : 'ExpectedRefusalZeroEvents'; await saveAttempt(attempt);
      return positive ? rpcEnvelope(attempt.reply) : undefined;
    } catch (error) {
      tracking.stopped = true;
      if (attempt) {
        attempt.state = attempt.ackConfirmed ? 'ConfirmedAckVerificationFailed'
          : error instanceof DefinitiveReplyEvidenceError ? 'KnownReplyEvidenceFailed' : 'StoppedUnexpectedOrUnknown';
        attempt.error = error.message; error.writeConfirmed = tracking.writeConfirmed;
        if (attempt.reply) error.reply = attempt.reply;
        // Only original OWN CLI/receipt recovery read; no RPC resubmit/new reason/ID.
        if (!attempt.afterState) try { attempt.recoveryState = await readState(); } catch (readError) { attempt.recoveryReadError = readError.message; }
        try { await saveAttempt(attempt); }
        catch {
          error.secondaryEvidenceFailed = true;
          try { console.log(JSON.stringify({ proof: 'TEST resolve evidence failure', stopped: true,
            evidencePersisted: false, replyReceived: !!attempt.reply, writeConfirmed: tracking.writeConfirmed })); } catch {}
        }
      }
      throw error;
    }
  }
  return { tracking, negative: probe => run(probe, false), positive: () => run({ id: 'positive', kind: 'positive' }, true) };
}

export function fullNegativeProbes() {
  return [
    ...[{ reason: '' }, { reason: 'x'.repeat(2001) }, { confirmed: false }, { acceptUnknownScope: false }, { taskId: -1 }, { requestId: 'x' }].map((patch, i) => ({ id: `schema-${i}`, kind: 'schema', patch })),
    ...['x', 17, 'a'.repeat(65)].map((expectedRevision, i) => ({ id: `revision-schema-${i}`, kind: 'schema', patch: { expectedRevision }, invalidRevision: true })),
    { id: 'missing-reason', kind: 'schema', omit: ['reason'] },
    ...[{ session: 'ses_foreign' }, { command: 'NEVER' }, { arbitrary: true }].map((patch, i) => ({ id: `extra-${i}`, kind: 'extra', patch })),
    ...['A'.repeat(32), 'g'.repeat(32)].map((requestId, i) => ({ id: `id-format-${i}`, kind: 'request-format', patch: { requestId } })),
    ...['B'.repeat(64), 'g'.repeat(64)].map((expectedRevision, i) => ({ id: `revision-format-${i}`, kind: 'revision-format', patch: { expectedRevision }, invalidRevision: true })),
    { id: 'stale-revision', kind: 'stale' },
  ];
}
async function main() {
  assert(process.env.BOY_SCOUT_VERIFY_SESSION, 'Use invoke-verify.ps1');
  const { target, profile, policy } = fullTargetOptions(process.argv.slice(2)); // BEFORE SDK/fixture writes.
  const source = fileURLToPath(new URL('../../', import.meta.url));
  const out = resolve(process.argv[2]), releaseFile = resolve(process.argv[3]);
  assert.equal(normalize(resolve(out, '..')), normalize(join(source, 'artifacts')), 'Output must be a new direct child of own artifacts');
  const release = JSON.parse(await readFile(releaseFile, 'utf8')); validateReadonlyRelease(release, target);
  await mkdir(out); // CREATE_ONLY: existing/unknown run never replayed under this path.
  const root = join(out, 'repo'), foreign = join(out, 'foreign'), checks = [], journal = [];
  const exec = promisify(execFile), env = { ...process.env };
  for (const key of ['BOY_SCOUT_VERIFY_SESSION', 'BOY_SCOUT_LOCK_PARENT', 'OPENCODE_SESSION_ID']) delete env[key];
  let step = 'immutable installed release proof', server, transport, lease, originalId, probes, cleanup;
  const mutationState = () => probes?.tracking ?? { writeDispatched: false, positiveWriteDispatched: false, writeConfirmed: false, resolveAttempts: 0, negativeCompleted: 0, positiveAttempts: 0, attempts: [] };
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
  async function call(directory, method, input, error) {
    return rpcEnvelope(await transport.rpc(directory, method, input), error);
  }
  async function activeCatalog(directory, evidenceFile = directory === root ? 'fixture-catalog.json' : 'canonical-catalog.json') {
    let rows;
    for (let i = 0; i < 12; i++) {
      const reply = await transport.catalog(directory); assert.equal(reply.exit, 0);
      if (reply.workflowFailed) throw new DefinitiveReplyEvidenceError(reply);
      rows = fullCatalogRows(reply.value, directory, target);
      await save(evidenceFile, rows);
      assert(rows.length <= 1, 'Duplicate plugin ID; STOP, no disable/new-ID/source fallback');
      if (rows.length === 1) {
        assert.equal(rows[0].source.type, 'local');
        if (rows[0].state.status === 'active') return rows[0];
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
    if (normalize(path) === normalize(profile.packagePath)) validateFullArtifact(meta, pkg, deployment, buffers, target);
    return { meta, deployment, hashes: Object.fromEntries(Object.entries(buffers).map(([f, b]) => [f, digest(b)])), metadataHashes: await Promise.all(['release.json', 'package.json', 'deployment.json'].map(async f => [f, digest(await readFile(join(path, f)))])) };
  }
  const payload = async path => {
    const buffers = {}; for (const file of packagedFiles) buffers[file] = await readFile(join(path, file)); return buffers;
  };
  let oldBefore, retained034Before, retained036Before, installedBefore, provenance;
  try {
    await writeFile(join(out, 'start-intent.json'), JSON.stringify({ target, profile, policy,
      intendedNegativeResolves: 18, intendedPositiveDecisions: 1,
      fixture: 'NEW OWN only; synthetic queue sessions; inert command NEVER EXECUTED', retryAllowed: false }, null, 2), { flag: 'wx' });
    installedBefore = await packageProof(profile.packagePath, profile.version, profile.fingerprint); assert.deepEqual(installedBefore.meta, release);
    retained036Before = await packageProof(targetPath, '0.3.6', targetFingerprint);
    oldBefore = await packageProof(oldPath, '0.3.5', oldFingerprint);
    retained034Before = await packageProof(retained034Path, '0.3.4', retained034Fingerprint);
    const sourceBuffers = {}; for (const f of packagedFiles) sourceBuffers[f] = await readFile(join(source, 'opencode/plugins/wishes', f));
    provenance = fullSourceProvenance(target, sourceBuffers, await payload(profile.packagePath), await payload(targetPath));
    const global = JSON.parse(await readFile('C:/Users/denis.aktuganov/.config/opencode/opencode.jsonc', 'utf8'));
    const own = validateFullGlobal(global, target);
    const sourceIdentity = { head: await git(['rev-parse', 'HEAD'], source), main: await git(['rev-parse', 'main'], canonicalRoot) };
    // Relevant committed CLI bytes are pinned below; unrelated ref movement is
    // context, never a whole-main OID gate.
    const commonArgs = ['rev-parse', '--path-format=absolute', '--git-common-dir'];
    sourceIdentity.commonRepository = await realpath(await git(commonArgs, canonicalRoot));
    assert.equal(normalize(await realpath(await git(commonArgs, source))), normalize(sourceIdentity.commonRepository), 'Source and canonical project differ');
    for (const ancestor of ['cd2640e7663f89fbdfbedaa6692df7282a9e15b7', 'e6166fb9fe0f7844762b77f67a13b4d9936f7958', '559de56bd55e2b4176cd925bb7174c659ec5c1e4'])
      await git(['merge-base', '--is-ancestor', ancestor, sourceIdentity.head], source);
    const committedCli = {}; sourceIdentity.cliSnapshotHashes = {};
    for (const file of cliSourceFiles) {
      committedCli[file] = Buffer.from((await run('git', ['show', `${sourceIdentity.main}:${file}`], canonicalRoot)).stdout);
      verifyCliSnapshotFile(file, committedCli[file], await readFile(join(source, file)), await readFile(join(canonicalRoot, file)));
      sourceIdentity.cliSnapshotHashes[file] = digest(committedCli[file]);
    }
    await save('package-proof-before.json', { target, release, provenance, installed: installedBefore, retained036: retained036Before, retained035: oldBefore, retained034: retained034Before, ownGlobalEntry: own, sourceIdentity });
    step = 'discover existing official SDK service; no autostart';
    transport = createInstalledTransport({ ...await loadInstalledSdk(), record: async event => {
      journal.push({ step, transport: 'official-sdk2.2.7', ...event }); await save('journal.json', journal);
    } });
    server = await transport.connect(policy);
    step = 'actual installed canonical catalog/status and foreign refusals';
    await activeCatalog(canonicalRoot);
    const status = await call(canonicalRoot, 'status', { directory: canonicalRoot });
    assert.equal(status.contract, 'wish-queue-status-v1'); assert.equal(status.capabilities.dependencyObservation, 'wish-dependencies-v1');
    assert.equal(status.capabilities.operationResolution, 'workspace-interruption-resolution-v1');
    assert.equal(status.capabilities.operationReconciliation, 'workspace-reconciliation-v1');
    await save('canonical-status.json', status); checks.push(`installed${target} fingerprint/catalog/status both22+29`);
    // Foreign root is NEW/OWN, not a real user's project. No native session lookup.
    await mkdir(root); await mkdir(foreign); await mkdir(join(out, 'empty-hooks')); await mkdir(join(root, 'scripts'));
    for (const dir of [root, foreign]) await initializeOwnedGitFixture(dir, join(out, 'empty-hooks'), git);
    // OID advances are context only. Relevant live bytes must still match the
    // exact committed snapshot captured before host calls; never resolve main again for content.
    await save('source-identity-at-setup.json', { captured: sourceIdentity,
      observedHead: await git(['rev-parse', 'HEAD'], source), observedMain: await git(['rev-parse', 'main'], canonicalRoot) });
    for (const file of cliSourceFiles) {
      const current = await readFile(join(source, file)), canonical = await readFile(join(canonicalRoot, file));
      await writeFile(join(root, file), verifyCliSnapshotFile(file, committedCli[file], current, canonical));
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
    lease = ownedConfig(join(root, 'opencode.jsonc'), JSON.stringify({ plugins: [{ package: profile.packagePath, options: { repositoryRoot: root } }] }, null, 2));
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
    for (const patch of [{ taskId: 0 }, { requestId: '../x' }, { requestId: 17 }, { requestId: 'a'.repeat(33) }]) await call(root, 'inspectOperation', { ...input, ...patch }, 'rpc.invalid_input');
    const originalState = { task: original, receipt };
    const readState = async () => ({ task: (await cli('list', '-Id', '1'))[0], receipt: await readFile(receiptPath) });
    const readFresh = () => call(root, 'inspectOperation', input);
    const rawRpc = (method, value) => transport.rpc(root, method, value);
    step = 'inspect extras: exact semantic equivalence or recognized strict refusal';
    for (const patch of [{ session: 'ses_foreign' }, { command: 'NEVER' }, { arbitrary: true }])
      await inspectExtraProbe({ input, patch, original: originalState, readState, inspect: readFresh,
        send: value => rawRpc('inspectOperation', value), record: value => save(`inspect-extra-${Object.keys(patch)[0]}.json`, value) });
    for (const requestId of ['A'.repeat(32), 'g'.repeat(32)]) {
      const error = await call(root, 'inspectOperation', { ...input, requestId }, 'unavailable'); assert.equal(error.data.reason, rawInputRefusal);
    }
    const mismatch = await call(root, 'inspectOperation', { ...input, directory: foreign }, 'unavailable'); assert.match(mismatch.data.reason, /Адрес RPC/);
    const negatives = fullNegativeProbes(); assert.equal(negatives.length, 18);
    probes = createResolveProbes({ input, reason: 'Explicit OWN installed-host fixture decision; Unknown scope accepted', original: originalState,
      negativeTotal: negatives.length, readState, inspect: readFresh,
      persistIntent: value => writeFile(join(out, value.type === 'positive' ? 'write-intent.json' : `resolve-intent-${value.probeId}.json`), JSON.stringify(value, null, 2), { flag: 'wx' }),
      send: value => rawRpc('resolveInterrupted', value), record: value => save(`resolve-probe-${value.probeId}.json`, value) });
    step = 'negative resolves: guarded stale revisions, per-call intent, zero events';
    for (const probe of negatives) await probes.negative(probe);
    checks.push('strict scalar/format refusals; inspect extras semantic equivalence; ALL negative resolves zero events/stale guarded');
    step = 'ONE actual host resolution of OWN inert original ID';
    await save('resolve-result.json', await probes.positive());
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
    process.exitCode = 1;
    console.log(JSON.stringify({ proof: 'TEST workflow failed', replyReceived: !!error.reply,
      writeConfirmed: mutationState().writeConfirmed, evidencePersisted: false }));
    await save('failure.json', { step, error: error.stack, receivedReply: error.reply,
      receivedReplyIdentity: error.identity, actual: error.actual, expected: error.expected, originalId, ...mutationState() });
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
      if (retained036Before) assert.deepEqual(await packageProof(targetPath, '0.3.6', targetFingerprint), retained036Before);
      if (installedBefore) assert.deepEqual(await packageProof(profile.packagePath, profile.version, profile.fingerprint), installedBefore);
      const currentSource = {}; for (const f of packagedFiles) currentSource[f] = await readFile(join(source, 'opencode/plugins/wishes', f));
      if (provenance) assert.deepEqual(fullSourceProvenance(target, currentSource, await payload(profile.packagePath), await payload(targetPath)), provenance, 'Final source/artifact provenance drift');
    } catch (error) { process.exitCode = 1; await save('immutable-package-drift.json', { error: error.message }); }
    await save('result.json', { passed: process.exitCode !== 1, target, profile, provenance, policy, step, server, originalId, checks, ...mutationState(), dispatchMeaning: 'Adapter attempts, conservatively potential mutation; journal proves actual RPC dispatch. Positive tracked separately.', actualHostRpc: true, ui: 'Human-waived; UNVERIFIED, not PASS', globalInstallPerformedByRunner: false, configCleanup: cleanup ?? 'NotPublished', nativeSessionsCreated: 0, retryAllowed: false });
    console.log(`Installed host proof saved: ${out}; passed=${process.exitCode !== 1}`);
  }
}
if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) await main();
