// Pure contract tests + OWN disposable child-CLI/Git regression; NO host calls.
// Importing the guarded runner never invokes its postinstall main.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { createHash, randomUUID } from 'node:crypto';
import { execFile } from 'node:child_process';
import { promisify } from 'node:util';
import { mkdtemp, mkdir, writeFile, readFile, copyFile, rm, access, stat } from 'node:fs/promises';
import { join, resolve } from 'node:path';
import { tmpdir } from 'node:os';
import { fileURLToPath } from 'node:url';
import { packagedFiles, cliSourceFiles, verifyCliSnapshotFile, fingerprint, canonicalRoot, targetFingerprint, targetPath, oldPath, oldFingerprint, retained034Path, retained034Fingerprint, validateRelease, readonlyTargets, readonlyTarget, validateReadonlyRelease, rpcEnvelope, initializeOwnedGitFixture, verifyForeignRefusal, inspectExtraProbe, createResolveProbes, rawInputRefusal, rawRevisionRefusal, staleRevisionRefusal, narrowAllowedOperations, narrowInvalidTaskProbe } from './operations-installed-rpc.mjs';
import { loadInstalledSdk, createInstalledTransport, DefinitiveReplyEvidenceError, expectedManagedURL, managedSecurityContext } from './installed-sdk-transport.mjs';
import { fullBoundaryArgument, fullTargetOptions, validateFullArtifact, validateFullGlobal,
  fullCatalogRows, fullSourceProvenance, fullNegativeProbes, assertProbeState } from './operations-installed-rpc.mjs';

const release = () => ({ id: 'boy-scout-wishes', version: '0.3.6', fingerprint: targetFingerprint, packagePath: targetPath, repositoryRoot: canonicalRoot, installedAt: '2026-12-21T12:00:00Z' });
test('FULL038 explicit selector/original release and managed boundary validated before SDK;036 stays default', () => {
  const file = join(readonlyTarget('038').packagePath, 'release.json');
  const selected = fullTargetOptions(['NEW', file, fullBoundaryArgument, '--target=038']);
  assert.equal(selected.target, '038'); assert.deepEqual(selected.policy, managedPolicy());
  assert.equal(fullTargetOptions(['NEW', 'historical036.json', fullBoundaryArgument]).target, '036');
  for (const args of [[], ['NEW', file], ['NEW', file, 'wrong'], ['NEW', file, fullBoundaryArgument, '--target=039'],
    ['NEW', file, fullBoundaryArgument, '--target='], ['NEW', file, fullBoundaryArgument, '--target=038', 'extra'],
    ['NEW', 'foreign.json', fullBoundaryArgument, '--target=038']]) assert.throws(() => fullTargetOptions(args));
});
async function installedPayload(path) {
  const buffers = {}; for (const file of packagedFiles) buffers[file] = await readFile(join(path, file)); return buffers;
}
test('FULL038 exact installed artifact metadata/eight bytes; altered version/path/root/exports/payload STOP offline', async () => {
  const profile = readonlyTarget('038'), payload = await installedPayload(profile.packagePath);
  const json = async name => JSON.parse(await readFile(join(profile.packagePath, name), 'utf8'));
  const meta = await json('release.json'), pkg = await json('package.json'), deployment = await json('deployment.json');
  assert.equal(validateFullArtifact(meta, pkg, deployment, payload, '038'), profile);
  for (const patch of [{ version: '0.3.6' }, { packagePath: targetPath }, { repositoryRoot: 'D:/foreign' }, { fingerprint: '0'.repeat(64) }])
    assert.throws(() => validateFullArtifact({ ...meta, ...patch }, pkg, deployment, payload, '038'));
  assert.throws(() => validateFullArtifact(meta, { ...pkg, version: '0.3.6' }, deployment, payload, '038'));
  assert.throws(() => validateFullArtifact(meta, { ...pkg, exports: {} }, deployment, payload, '038'));
  assert.throws(() => validateFullArtifact(meta, pkg, { repositoryRoot: 'D:/foreign' }, payload, '038'));
  for (const file of packagedFiles)
    assert.throws(() => validateFullArtifact(meta, pkg, deployment, { ...payload, [file]: Buffer.from('drift') }, '038'));
  assert.throws(() => validateFullArtifact(meta, pkg, deployment, payload, '036'));
});
test('FULL038 artifact-under-test provenance uses retained reviewed036 core; workingUI is not false038 proof;036 strict', async () => {
  const retained = await installedPayload(targetPath), installed = await installedPayload(readonlyTarget('038').packagePath);
  const unrelatedWorking = { ...retained, 'src/tui.tsx': Buffer.from('OWN different working UI, never executed') };
  const proof = fullSourceProvenance('038', unrelatedWorking, installed, retained);
  assert.equal(proof.mode, 'exact-installed038-artifact-reviewed036-core'); assert.equal(proof.workingEqualsInstalled, false);
  assert.equal(Object.keys(proof.normalizedCoreHashes).length, 3);
  assert.equal(fullSourceProvenance('036', retained, retained, retained).workingEqualsInstalled, true);
  assert.throws(() => fullSourceProvenance('036', unrelatedWorking, retained, retained));
  assert.throws(() => fullSourceProvenance('038', retained, retained, retained));
  for (const file of ['src/rpc.mjs', 'src/owner.mjs', 'src/index.mjs']) {
    assert.throws(() => fullSourceProvenance('038', retained, { ...installed, [file]: Buffer.from('semantic core drift') }, retained));
    assert.throws(() => fullSourceProvenance('038', retained, installed, { ...retained, [file]: Buffer.from('unreviewed baseline') }));
  }
  console.log(JSON.stringify({ proof: 'OFFLINE FULL038 actual artifact/core equivalence', ...proof, realNetwork: 0 }));
});
test('FULL038 GLOBAL singleton/source/marker/root/disabled guard; no arbitrary target/config adoption', () => {
  const own = { package: readonlyTarget('038').packagePath, options: { repositoryRoot: canonicalRoot, boyScoutWishes: true } };
  assert.deepEqual(validateFullGlobal({ plugins: [own, 'unrelated'] }, '038'), [own]);
  for (const plugins of [[], [own, own], [{ ...own, package: targetPath }], [own, targetPath],
    [{ ...own, options: { ...own.options, repositoryRoot: 'D:/foreign' } }],
    [{ ...own, options: { ...own.options, boyScoutWishes: false } }],
    ...['-boy-scout-wishes', '-*', '-boy-scout.*'].map(disable => [own, disable])])
    assert.throws(() => validateFullGlobal({ plugins }, '038'));
  assert.throws(() => validateFullGlobal({ plugins: [own] }, '036'));
});
test('FULL038 catalog gate rejects036/foreign/duplicate/location/noRPC before valid inspect or resolve', () => {
  const catalog = narrowFixture().catalog.value; catalog.data[0].source.path = readonlyTarget('038').packagePath;
  assert.equal(fullCatalogRows(catalog, canonicalRoot, '038').length, 1);
  for (const mutate of [c => { c.data[0].source.path = targetPath; }, c => { c.data.push(c.data[0]); },
    c => { c.location.directory = 'D:/foreign'; }, c => { c.data[0].features.rpc = false; },
    c => { c.data[0].source.type = 'registry'; }, c => { c.data[0].state.status = 'failed'; }]) {
    const invalid = structuredClone(catalog); mutate(invalid); assert.throws(() => fullCatalogRows(invalid, canonicalRoot, '038'));
  }
  assert.deepEqual(fullCatalogRows({ ...catalog, data: [] }, canonicalRoot, '038'), []); // bounded GET readiness, never success
});
test('FULL actual18 negative matrix persists intents/stale guards/zero events, then exactly ONE synthetic positive', async () => {
  const negatives = fullNegativeProbes(); assert.equal(negatives.length, 18);
  const f = probeFixture(18); let current;
  f.sendOverride = async payload => {
    if (current) {
      if (!current.invalidRevision) assert.notEqual(payload.expectedRevision, f.revision);
      if (current.kind === 'schema') return { exit: 1, value: { type: 'rpc.invalid_input', message: 'strict scalar/required refusal' } };
      return refusal({ 'request-format': rawInputRefusal, 'revision-format': rawRevisionRefusal }[current.kind] ?? staleRevisionRefusal);
    }
    assert.equal(payload.expectedRevision, f.revision);
    const resolution = { requestId: f.input.requestId, ownerSession: f.original.task.Session, outcome: 'Unknown', historicalScopeProven: false };
    f.state.task.OperationResolutions.push(resolution); return { exit: 0, value: { output: { state: 'confirmed', resolution } } };
  };
  for (const negative of negatives) { current = negative; await f.probes.negative(negative); assert.equal(f.state.task.OperationResolutions.length, 0); }
  assert.equal(f.probes.tracking.negativeCompleted, 18); assert.equal(f.intents.length, 18); current = null;
  await f.probes.positive(); assert.equal(f.sends, 19); assert.equal(f.intents.length, 19);
  assert.equal(f.probes.tracking.positiveAttempts, 1); assert.equal(f.probes.tracking.writeConfirmed, true);
  assert.deepEqual(f.state.receipt, f.original.receipt); assert.deepEqual(f.state.task.History, f.original.task.History);
  await assert.rejects(f.probes.positive()); assert.equal(f.sends, 19);
  console.log(JSON.stringify({ proof: 'OFFLINE FULL18 matrix plus ONE mock decision', negatives: 18, zeroEventChecks: 18, positive: 1, actualPolicyWrites: 0 }));
});
test('Current CLI history projection may change fingerprint ONLY for one event; durable history/continuity remains strict', () => {
  const f = probeFixture(), original = structuredClone(f.original);
  original.task.HistoryContinuity = { revision: 'a'.repeat(64), state: 'Complete', prefixComplete: true };
  const after = structuredClone(original); after.task.HistoryContinuity.revision = 'b'.repeat(64);
  after.task.OperationResolutions = [{}]; assertProbeState(after, original, 1);
  after.task.OperationResolutions = []; assert.throws(() => assertProbeState(after, original, 0));
  after.task.OperationResolutions = [{}]; after.task.History.push({ fabricated: true }); assert.throws(() => assertProbeState(after, original, 1));
  after.task.History = []; after.task.HistoryContinuity.state = 'MissingPrefix'; assert.throws(() => assertProbeState(after, original, 1));
});
test('committed CLI content snapshot survives unrelated ref advances and preserves validated canonical bytes', () => {
  const snapshot = { oid: 'a'.repeat(40), files: Object.fromEntries(cliSourceFiles.map(file => [file, Buffer.from(`# ${file}\nOWN canonical\n`)])) };
  let observedMain = snapshot.oid;
  for (const next of [snapshot.oid, 'b'.repeat(40)]) {
    observedMain = next; // unrelated accepted main advance, relevant file content unchanged
    for (const file of cliSourceFiles) {
      const canonical = Buffer.from(snapshot.files[file].toString().replaceAll('\n', '\r\n'));
      assert.deepEqual(verifyCliSnapshotFile(file, snapshot.files[file], snapshot.files[file], canonical), canonical);
    }
  }
  assert.notEqual(observedMain, snapshot.oid); assert.equal(snapshot.oid, 'a'.repeat(40));
});
test('committed CLI snapshot rejects relevant source/canonical drift and unlisted copies', () => {
  for (const file of cliSourceFiles) {
    const committed = Buffer.from(`# ${file}\nOWN canonical\n`), dirty = Buffer.from('different relevant bytes\n');
    assert.throws(() => verifyCliSnapshotFile(file, committed, dirty, committed), /Source snapshot drift/);
    assert.throws(() => verifyCliSnapshotFile(file, committed, committed, dirty), /Canonical snapshot drift/);
    assert.throws(() => verifyCliSnapshotFile(file, committed, dirty, dirty), /Source snapshot drift/);
  }
  assert.throws(() => verifyCliSnapshotFile('scripts/unlisted.ps1', Buffer.from(''), Buffer.from(''), Buffer.from('')), /Unexpected CLI snapshot file/);
});
test('release receipt must identify exact immutable036/root/version/fingerprint;035/034 retained separately', () => {
  validateRelease(release());
  for (const patch of [{ id: 'other' }, { version: '0.3.5' }, { fingerprint: '0'.repeat(64) }, { packagePath: `${targetPath}-other` }, { repositoryRoot: 'D:/foreign' }, { installedAt: '' }])
    assert.throws(() => validateRelease({ ...release(), ...patch }));
  assert(oldPath.endsWith(`/0.3.5-${oldFingerprint.slice(0, 16)}`));
  assert(retained034Path.endsWith(`/0.3.4-${retained034Fingerprint.slice(0, 16)}`));
});
test('fingerprint uses installer ordered eight filenames+bytes then normalized deployment JSON', () => {
  const buffers = Object.fromEntries([...packagedFiles].reverse().map(f => [f, Buffer.from(`own:${f}`)]));
  const deployment = { repositoryRoot: canonicalRoot }, h = createHash('sha256');
  for (const f of packagedFiles) { h.update(f); h.update(buffers[f]); }
  h.update(JSON.stringify(deployment));
  assert.equal(fingerprint(buffers, deployment), h.digest('hex'));
  assert.notEqual(fingerprint({ ...buffers, 'src/rpc.mjs': Buffer.from('drift') }, deployment), fingerprint(buffers, deployment));
  assert.notEqual(fingerprint(buffers, { repositoryRoot: 'D:/foreign' }), fingerprint(buffers, deployment));
});
test('host success envelope is output, never SDK data or inferred successful exit', () => {
  assert.deepEqual(rpcEnvelope({ exit: 0, value: { output: { state: 'confirmed' } } }), { state: 'confirmed' });
  assert.throws(() => rpcEnvelope({ exit: 0, value: { data: {} } }));
  assert.throws(() => rpcEnvelope({ exit: 1, value: { output: {} } }));
});
test('schema and declared owner refusals need actual nonzero exit and exact typed error', () => {
  const invalid = { type: 'rpc.invalid_input', message: 'invalid' };
  assert.equal(rpcEnvelope({ exit: 1, value: invalid }, 'rpc.invalid_input'), invalid);
  const unavailable = { type: 'unavailable', message: 'unavailable', data: { reason: 'OWN reason' } };
  assert.equal(rpcEnvelope({ exit: 1, value: unavailable }, 'unavailable'), unavailable);
  for (const value of [{ ...unavailable, type: 'rpc.invalid_output' }, { ...unavailable, data: {} }, { ...unavailable, data: { reason: 17 } }, { ...unavailable, data: { reason: 'x', extra: true } }])
    assert.throws(() => rpcEnvelope({ exit: 1, value }, 'unavailable'));
  assert.throws(() => rpcEnvelope({ exit: 0, value: invalid }, 'rpc.invalid_input'));
});

test('foreign refusal awaits catalog readiness and uses separate evidence before ONE strict status call', async () => {
  const directory = 'D:/OWN/foreign', trace = [];
  let release;
  const ready = new Promise(resolve => { release = resolve; });
  const probe = verifyForeignRefusal(directory, async (actualDirectory, evidenceFile) => {
    trace.push(['catalog', actualDirectory, evidenceFile]);
    await ready;
    trace.push(['ready']);
  }, async (...args) => {
    trace.push(['status', ...args]);
    return rpcEnvelope({ exit: 1, value: { type: 'unavailable', message: 'unavailable', data: { reason: 'Не относится к проекту-владельцу.' } } }, args[3]);
  });
  assert.deepEqual(trace, [['catalog', directory, 'foreign-catalog.json']]);
  release(); await probe;
  assert.deepEqual(trace, [['catalog', directory, 'foreign-catalog.json'], ['ready'], ['status', directory, 'status', { directory }, 'unavailable']]);
});

test('foreign readiness failure dispatches ZERO status calls without fallback', async () => {
  for (const reason of ['unavailable', 'failed', 'duplicate', 'wrong source', 'wrong location', 'no RPC']) {
    let calls = 0;
    const failure = new Error(reason);
    await assert.rejects(verifyForeignRefusal('D:/OWN/foreign', async () => { throw failure; }, async () => { calls++; }), error => error === failure);
    assert.equal(calls, 0, reason);
  }
});

const refusal = reason => ({ exit: 1, value: { type: 'unavailable', message: 'unavailable', data: { reason } } });
function probeFixture(negativeTotal = 1) {
  const input = { directory: 'D:/OWN/fixture', taskId: 1, requestId: 'a'.repeat(32) };
  const state = { task: { Id: 1, Status: 'active', Session: 'ses_OWN', Branch: 'wishes/wish-000001', Worktree: 'D:/OWN/tree',
    History: [], LockOperations: [{ requestId: input.requestId, command: 'OWN inert; NEVER EXECUTED' }], OperationResolutions: [] }, receipt: Buffer.from('original receipt bytes') };
  const clone = () => ({ task: structuredClone(state.task), receipt: Buffer.from(state.receipt) });
  const original = clone(), trace = [], intents = [], records = [];
  const f = { input, state, original, trace, intents, records, revision: 'b'.repeat(64), sends: 0 };
  f.inspect = async () => ({ ...input, command: state.task.LockOperations[0].command, revision: f.revision, checkedAt: 'NOW',
    executionState: 'Unknown', outcome: 'Unknown', reasonCode: 'LegacyScopeIncomplete', transitionEligible: false,
    transitionAllowed: false, transitionBasis: 'None', lastResolution: null, canResolve: true });
  f.readState = async () => { if (f.readOverride) return f.readOverride(clone); return clone(); };
  f.send = async payload => {
    trace.push('send'); f.sends++;
    assert.deepEqual(intents.at(-1).input, payload, 'Intent must be persisted BEFORE send');
    if (f.sendOverride) return f.sendOverride(payload);
    if (payload.expectedRevision !== f.revision) return refusal(staleRevisionRefusal);
    const resolution = { requestId: input.requestId, ownerSession: original.task.Session, outcome: 'Unknown', historicalScopeProven: false };
    state.task.OperationResolutions.push(resolution);
    return { exit: 0, value: { output: { state: 'confirmed', resolution } } };
  };
  f.probes = createResolveProbes({ input, reason: 'OWN explicit test decision', original, negativeTotal, inspect: f.inspect,
    readState: f.readState, persistIntent: async intent => { trace.push('intent'); if (f.intentError) throw new Error('intent unavailable'); intents.push(structuredClone(intent)); },
    send: f.send, record: async value => { if (f.recordOverride) await f.recordOverride(value); records.push(structuredClone(value)); } });
  return f;
}
test('inspect extras accept ONLY identical full semantics except checkedAt or recognized strict refusal', async () => {
  for (const patch of [{ session: 'ses_foreign' }, { command: 'NEVER' }, { arbitrary: true }]) {
    const f = probeFixture();
    const run = send => inspectExtraProbe({ input: f.input, patch, original: f.original, readState: f.readState, inspect: f.inspect, send, record: async v => f.records.push(v) });
    assert.equal(await run(async () => ({ exit: 0, value: { output: { ...await f.inspect(), checkedAt: 'LATER' } } })), 'identical-inspect-output');
    assert.equal(await run(async () => ({ exit: 1, value: { type: 'rpc.invalid_input', message: 'extra denied' } })), 'schema-refusal');
    assert.equal(await run(async () => refusal(rawInputRefusal)), 'raw-owner-refusal');
    for (const reply of [refusal('backend unavailable'), refusal(staleRevisionRefusal), { exit: 1, value: { type: 'rpc.unavailable', message: 'not registered' } }])
      await assert.rejects(run(async () => reply));
  }
});
test('inspect extras reject modified ID/command/revision/state/policy, extra output keys and owner metadata', async () => {
  for (const patch of [{ requestId: 'c'.repeat(32) }, { command: 'other' }, { revision: 'c'.repeat(64) }, { taskId: 2 },
    { executionState: 'Quiescent' }, { outcome: 'Completed' }, { transitionAllowed: true }, { lastResolution: {} }, { canResolve: false }, { extra: 'new' }]) {
    const f = probeFixture();
    await assert.rejects(inspectExtraProbe({ input: f.input, patch: { session: 'foreign' }, original: f.original,
      readState: f.readState, inspect: f.inspect, send: async () => ({ exit: 0, value: { output: { ...await f.inspect(), ...patch } } }), record: async () => {} }));
    assert.equal(f.sends, 0);
  }
  const f = probeFixture();
  await assert.rejects(inspectExtraProbe({ input: f.input, patch: { command: 'NEVER' }, original: f.original,
    readState: f.readState, inspect: f.inspect, send: async () => { f.state.task.Session = 'foreign'; return { exit: 0, value: { output: await f.inspect() } }; }, record: async () => {} }), /OWN metadata changed/);
});
test('ALL negatives have stale guard, per-call intent and zero events; ONE positive only after completion', async () => {
  const f = probeFixture(2);
  await f.probes.negative({ id: 'stale', kind: 'stale' });
  await f.probes.negative({ id: 'extra-session', kind: 'extra', patch: { session: 'foreign' } });
  assert.equal(f.probes.tracking.negativeCompleted, 2); assert.equal(f.state.task.OperationResolutions.length, 0);
  for (const intent of f.intents) { assert.notEqual(intent.input.expectedRevision, f.revision); assert.match(intent.input.expectedRevision, /^[a-f0-9]{64}$/); }
  await f.probes.positive();
  assert.deepEqual(f.trace, ['intent', 'send', 'intent', 'send', 'intent', 'send']);
  assert.equal(f.state.task.OperationResolutions.length, 1); assert.equal(f.probes.tracking.positiveAttempts, 1);
  assert.equal(f.probes.tracking.writeConfirmed, true); assert.equal(f.probes.tracking.positiveWriteDispatched, true);
  assert.deepEqual(Object.keys(f.intents.at(-1).input).sort(), ['directory', 'taskId', 'requestId', 'expectedRevision', 'reason', 'acceptUnknownScope', 'confirmed'].sort());
  assert.equal(f.intents.at(-1).input.expectedRevision, f.revision);
  await assert.rejects(f.probes.positive()); assert.equal(f.sends, 3, 'No duplicate decision');
});
test('unsafe fresh negative revision, invalid-revision escape and premature positive STOP BEFORE dispatch', async () => {
  for (const invalidRevision of [false, true]) {
    const f = probeFixture();
    await assert.rejects(f.probes.negative({ id: 'unsafe', kind: 'extra', patch: { expectedRevision: f.revision }, invalidRevision }));
    assert.equal(f.sends, 0); assert.equal(f.intents.length, 0);
  }
  const f = probeFixture(); await assert.rejects(f.probes.positive(), /All negative probes/); assert.equal(f.sends, 0);
});
test('scalar refusals remain rpc.invalid_input ONLY; dedicated invalid revisions remain invalid', async () => {
  for (const expectedRevision of ['x', 17, 'a'.repeat(65)]) {
    const f = probeFixture(); f.sendOverride = async () => ({ exit: 1, value: { type: 'rpc.invalid_input', message: 'invalid' } });
    await f.probes.negative({ id: 'schema', kind: 'schema', patch: { expectedRevision }, invalidRevision: true });
    assert.equal(f.intents[0].input.expectedRevision, expectedRevision); assert.equal(f.probes.tracking.negativeCompleted, 1);
  }
  const f = probeFixture(); // Even safe stale owner denial must NOT waive a scalar schema failure.
  await assert.rejects(f.probes.negative({ id: 'false-confirm', kind: 'schema', patch: { confirmed: false } }));
  assert.equal(f.probes.tracking.stopped, true); assert.equal(f.state.task.OperationResolutions.length, 0);
});
test('format and extra-field negatives accept only exact owner/schema reasons, not arbitrary errors', async () => {
  for (const [kind, patch, invalidRevision, reason] of [
    ['request-format', { requestId: 'A'.repeat(32) }, false, rawInputRefusal],
    ['revision-format', { expectedRevision: 'G'.repeat(64) }, true, rawRevisionRefusal],
    ['extra', { arbitrary: true }, false, rawInputRefusal],
    ['extra', { command: 'NEVER' }, false, staleRevisionRefusal],
  ]) {
    const f = probeFixture(); f.sendOverride = async () => refusal(reason);
    await f.probes.negative({ id: 'recognized', kind, patch, invalidRevision }); assert.equal(f.probes.tracking.negativeCompleted, 1);
  }
  for (const reply of [refusal('permission/backend failure'), { exit: 1, value: { type: 'rpc.unavailable', message: 'unknown' } }]) {
    const f = probeFixture(); f.sendOverride = async () => reply;
    await assert.rejects(f.probes.negative({ id: 'wrong', kind: 'extra', patch: { arbitrary: true } })); assert.equal(f.probes.tracking.stopped, true);
  }
});
test('success/unconfirmed/transport/parse uncertainty on ANY negative latches STOP; never later positive', async () => {
  for (const mode of ['accepted-event', 'unconfirmed', 'transport', 'parse']) {
    const f = probeFixture();
    f.sendOverride = async () => {
      if (mode === 'accepted-event') { f.state.task.OperationResolutions.push({ requestId: f.input.requestId, ownerSession: 'ses_OWN' }); return { exit: 0, value: { output: { state: 'confirmed' } } }; }
      if (mode === 'unconfirmed') return { exit: 0, value: { output: { state: 'unconfirmed' } } };
      throw new Error(`${mode} outcome unknown`);
    };
    await assert.rejects(f.probes.negative({ id: 'negative', kind: 'extra', patch: { session: 'foreign' } }));
    await assert.rejects(f.probes.positive(), /STOP latched/);
    assert.equal(f.sends, 1); assert.equal(f.intents.length, 1); assert.equal(f.probes.tracking.resolveAttempts, 1);
    assert.equal(f.probes.tracking.writeDispatched, true); assert.equal(f.probes.tracking.positiveWriteDispatched, false);
    assert.equal(f.probes.tracking.writeConfirmed, false); assert.equal(f.records[0].state, 'StoppedUnexpectedOrUnknown');
    if (mode === 'accepted-event') assert.equal(f.records[0].recoveryState.task.OperationResolutions.length, 1);
  }
});
test('event1 before/after negative or uncertain state read prevents positive; intent failure sends nothing', async () => {
  const before = probeFixture(); before.state.task.OperationResolutions.push({});
  await assert.rejects(before.probes.negative({ id: 'before', kind: 'stale' })); assert.equal(before.sends, 0);
  const after = probeFixture(); after.sendOverride = async () => { after.state.task.OperationResolutions.push({}); return refusal(staleRevisionRefusal); };
  await assert.rejects(after.probes.negative({ id: 'after', kind: 'stale' })); await assert.rejects(after.probes.positive()); assert.equal(after.sends, 1);
  const unreadable = probeFixture(); unreadable.readOverride = clone => { if (unreadable.sends) throw new Error('state inaccessible'); return clone(); };
  await assert.rejects(unreadable.probes.negative({ id: 'read-fails', kind: 'stale' })); await assert.rejects(unreadable.probes.positive());
  assert.equal(unreadable.sends, 1); assert.match(unreadable.records[0].recoveryReadError, /state inaccessible/);
  const noIntent = probeFixture(); noIntent.intentError = true;
  await assert.rejects(noIntent.probes.negative({ id: 'intent-fails', kind: 'stale' })); assert.equal(noIntent.sends, 0);
});
test('positive response loss/unconfirmed result is never replayed or inferred PASS from recovery event', async () => {
  for (const mode of ['unconfirmed', 'transport']) {
    const f = probeFixture(0);
    f.sendOverride = async () => {
      f.state.task.OperationResolutions.push({ requestId: f.input.requestId, ownerSession: 'ses_OWN', outcome: 'Unknown', historicalScopeProven: false });
      if (mode === 'transport') throw new Error('positive response lost after possible event');
      return { exit: 0, value: { output: { state: 'unconfirmed', resolution: null } } };
    };
    await assert.rejects(f.probes.positive()); await assert.rejects(f.probes.positive(), /STOP latched/);
    assert.equal(f.sends, 1); assert.equal(f.intents.length, 1); assert.equal(f.probes.tracking.positiveWriteDispatched, true);
    assert.equal(f.probes.tracking.writeConfirmed, false); assert.equal(f.records[0].recoveryState.task.OperationResolutions.length, 1);
  }
});

test('definitive positive ACK is recorded BEFORE readback; failed readback is not Unknown write', async () => {
  const f = probeFixture(0);
  f.readOverride = clone => { if (f.sends) throw new Error('OWN readback unavailable'); return clone(); };
  await assert.rejects(f.probes.positive(), /readback unavailable/);
  assert.equal(f.probes.tracking.writeConfirmed, true);
  assert.equal(f.records[0].state, 'ConfirmedAckPendingReadback');
  assert.equal(f.records[0].ackConfirmed, true);
  assert.equal(f.records[1].state, 'ConfirmedAckVerificationFailed');
  assert.equal(f.records[1].reply.value.output.resolution.requestId, f.input.requestId);
  assert.deepEqual(f.records[1].input, f.intents[0].input);
  await assert.rejects(f.probes.positive(), /STOP latched/); assert.equal(f.sends, 1);
});

let sdkPromise;
const offlineSdk = () => sdkPromise ??= loadInstalledSdk();
test('OFFLINE existing SDK2.2.7 public import-only exports resolve without discovery/client/network', async () => {
  const originalFetch = globalThis.fetch; let networkCalls = 0, sdk;
  globalThis.fetch = async () => { networkCalls++; throw new Error('Network forbidden in import smoke'); };
  try {
    sdk = await offlineSdk();
    const entry = await import('./operations-installed-sdk-readonly.mjs');
    assert.equal(typeof entry.runInstalledReadonly, 'function');
  } finally { globalThis.fetch = originalFetch; }
  assert.equal(networkCalls, 0);
  assert.equal(sdk.version, '2.2.7');
  assert.equal(typeof sdk.OpenCode.make, 'function');
  assert.equal(typeof sdk.Service.discover, 'function'); assert.equal(typeof sdk.Service.headers, 'function');
  console.log('OFFLINE SDK2.2.7 public exports imported; discover/make NOT invoked by import smoke');
});

// REAL installed public client + synthetic fetch/Service. Never invokes real
// discovery or a network function. Also exercises actual error decoding/serialization.
async function transportFixture({ readinessMs = 30, requestMs = 1000 } = {}) {
  const sdk = await offlineSdk();
  const f = { url: expectedManagedURL, pid: 123, version: '2.2.7', time: 0,
    events: [], requests: [], sleeps: [], discoveries: 0, makes: 0, lifecycle: 0 };
  const endpoint = () => ({ url: f.url, auth: { type: 'basic', username: 'OWN-auth-user', password: 'OWN-secret-password' } });
  f.transport = createInstalledTransport({
    Service: {
      discover: async () => { f.discoveries++; return f.discoverOverride ? f.discoverOverride(endpoint) : endpoint(); },
      headers: sdk.Service.headers,
      ensure: () => { f.lifecycle++; throw new Error('ensure forbidden'); },
      start: () => { f.lifecycle++; throw new Error('start forbidden'); },
      stop: () => { f.lifecycle++; throw new Error('stop forbidden'); },
    },
    OpenCode: { make: options => { f.makes++; return sdk.OpenCode.make(options); } },
    fetch: async (url, init) => {
      const request = { path: url.pathname, method: init.method, body: init.body && JSON.parse(init.body),
        location: url.searchParams.get('location[directory]'), signal: init.signal };
      f.requests.push(request);
      assert.equal(init.redirect, 'error', 'No automatic redirected POST replay');
      assert.equal(init.headers.get('authorization'), `Basic ${Buffer.from('OWN-auth-user:OWN-secret-password').toString('base64')}`);
      assert(init.signal instanceof AbortSignal);
      if (f.fetchOverride) { const result = await f.fetchOverride(request); if (result !== undefined) return result; }
      if (request.path === '/api/info') return Response.json({ pid: f.pid, version: f.version, urls: [f.url], paths: { tmp: 'OWN' } });
      if (request.path === '/api/plugin') return Response.json({ location: { directory: request.location }, data: [] });
      return Response.json({ output: { echo: request.body.input } });
    },
    record: async event => { if (f.recordOverride) await f.recordOverride(event); f.events.push(structuredClone(event)); }, now: () => f.time,
    sleep: async ms => { f.sleeps.push(ms); f.time += ms; }, delayMs: 10, readinessMs, requestMs,
  });
  f.connectRaw = f.transport.connect;
  // Existing adapter regressions now explicitly exercise the approved policy on
  // synthetic Service/fetch. The real helper has NO default-policy bypass.
  f.transport.connect = (policy = managedPolicy()) => f.connectRaw(policy);
  f.business = () => f.requests.filter(r => r.path !== '/api/info');
  return f;
}
test('SDK definitive HTTP400 retains raw RpcError/status, no after-reply health check; extras go unchanged', async () => {
  const f = await transportFixture(); await f.transport.connect();
  f.fetchOverride = async request => request.path.includes('/api/rpc/')
    ? Response.json({ _tag: 'RpcError', type: 'rpc.invalid_input', message: 'invalid scalar', data: { field: 'taskId' } }, { status: 400 }) : undefined;
  const input = { taskId: 0, session: 'foreign', command: 'NEVER', arbitrary: true };
  const reply = await f.transport.rpc('D:/OWN', 'inspectOperation', input);
  assert.equal(reply.status, 400); assert.equal(reply.value._tag, 'RpcError');
  assert.equal(rpcEnvelope(reply, 'rpc.invalid_input').message, 'invalid scalar');
  assert.deepEqual(f.business()[0].body, { input }); assert.equal(f.business()[0].location, 'D:/OWN');
  assert.equal(f.requests.at(-1).path, '/api/rpc/boy-scout-wishes/inspectOperation');
  assert.deepEqual(f.events.at(-1).value, reply.value); assert.equal(f.lifecycle, 0); assert.equal(f.makes, 1);
  assert(!JSON.stringify(f.events).includes('OWN-secret-password')); assert(!JSON.stringify(f.events).includes('OWN-auth-user'));
});

function managedPolicy(patch = {}) { return { mode: 'official-managed-discovery', expectedURL: expectedManagedURL,
  securityContext: managedSecurityContext, acknowledgeDiscoveryBeforeOriginCheck: true, ...patch }; }
test('MANAGED requires explicit mode/URL/boundary acknowledgement/context BEFORE any discovery', async () => {
  for (const policy of [undefined, {}, managedPolicy({ mode: 'unknown' }), managedPolicy({ expectedURL: undefined }),
    managedPolicy({ expectedURL: 'http://127.0.0.1:4097' }), managedPolicy({ acknowledgeDiscoveryBeforeOriginCheck: false }),
    managedPolicy({ acknowledgeDiscoveryBeforeOriginCheck: undefined }), managedPolicy({ securityContext: 'other-auth' })]) {
    const f = await transportFixture();
    await assert.rejects(f.connectRaw(policy)); assert.equal(f.discoveries, 0); assert.equal(f.makes, 0); assert.equal(f.requests.length, 0);
    await assert.rejects(narrowInvalidTaskProbe({ transport: f.transport, policy })); assert.equal(f.discoveries, 0);
  }
});
test('MANAGED validates discovered URL BEFORE constructing client/info/catalog/RPC; no port fallback', async () => {
  const f = await transportFixture(); f.url = 'http://127.0.0.1:4097';
  await assert.rejects(narrowInvalidTaskProbe({ transport: f.transport, policy: managedPolicy() }), /UnexpectedManagedUrl/);
  assert.equal(f.discoveries, 1); assert.equal(f.makes, 0); assert.equal(f.requests.length, 0); assert.equal(f.lifecycle, 0);
  await assert.rejects(f.transport.connect(managedPolicy()), /never reconnect/); assert.equal(f.discoveries, 1);
});
function mockManagedBusiness(f) {
  f.fetchOverride = async request => {
    if (request.path === '/api/plugin') return Response.json(narrowFixture().catalog.value);
    if (request.path.endsWith('/inspectOperation')) return Response.json(narrowFixture().reply.value, { status: 400 });
  };
}
test('MANAGED captures CURRENT PID/version (not historicalPID or SDKversion), exact narrow calls and no after-health', async () => {
  const f = await transportFixture(); f.pid = 59208; f.version = '2.9.4-managed'; mockManagedBusiness(f);
  const result = await narrowInvalidTaskProbe({ transport: f.transport, policy: managedPolicy() });
  assert.deepEqual(result.trace, narrowAllowedOperations);
  assert.deepEqual(result.identity, { url: expectedManagedURL, pid: 59208, version: '2.9.4-managed' });
  assert.equal(f.transport.securityContext, managedSecurityContext); assert.equal(f.transport.originBeforeDiscovery, 'Unsupported');
  assert.deepEqual(f.business().map(r => [r.path, r.method]), [['/api/plugin', 'GET'], ['/api/rpc/boy-scout-wishes/inspectOperation', 'POST']]);
  assert.deepEqual(f.business()[1].body, { input: { directory: canonicalRoot, taskId: 0, requestId: '0'.repeat(32) } });
  assert.equal(f.requests.at(-1).path, '/api/rpc/boy-scout-wishes/inspectOperation');
  assert.equal(f.discoveries, 3); assert.equal(f.requests.filter(r => r.path === '/api/info').length, 3);
  assert.equal(f.events.filter(e => e.operation === 'server-info').length, 3);
  assert.equal(f.events[0].originBeforeDiscovery, 'Unsupported'); assert.equal(f.events[0].sdkProbeMayFollowRedirect, true);
  console.log(JSON.stringify({ proof: 'OFFLINE managed narrow trace', requests: f.requests.map(r => [r.method, r.path]),
    discoveries: f.discoveries, clientMakes: f.makes, identity: result.identity, securityContext: f.transport.securityContext,
    originBeforeDiscovery: f.transport.originBeforeDiscovery, realNetwork: 0 }));
});
test('MANAGED identity change between catalog and inspect STOPs with zero POSTs; no reconnect', async () => {
  for (const field of ['url', 'pid', 'version']) {
    const f = await transportFixture();
    f.fetchOverride = async r => {
      if (r.path === '/api/plugin') {
        f[field] = { url: 'http://127.0.0.1:4097', pid: 124, version: '2.8.0' }[field];
        return Response.json(narrowFixture().catalog.value);
      }
    };
    await assert.rejects(narrowInvalidTaskProbe({ transport: f.transport, policy: managedPolicy() }), /Instance.*Changed/);
    assert.equal(f.business().length, 1); assert.equal(f.business()[0].method, 'GET'); assert.equal(f.makes, 1);
  }
});
test('MANAGED unavailable discovery or fixed-client redirect/transport failure STOP, no retry', async () => {
  const absent = await transportFixture(); absent.discoverOverride = () => undefined;
  await assert.rejects(narrowInvalidTaskProbe({ transport: absent.transport, policy: managedPolicy() }), /InitialServiceUnavailable/);
  assert.equal(absent.makes, 0); assert.equal(absent.discoveries, 1);
  const redirect = await transportFixture();
  redirect.fetchOverride = async r => r.path === '/api/plugin' ? new Response(null, { status: 307, headers: { location: 'http://127.0.0.1:4097' } }) : undefined;
  await assert.rejects(narrowInvalidTaskProbe({ transport: redirect.transport, policy: managedPolicy() }), /UnexpectedStatus/);
  assert.equal(redirect.business().length, 1); assert.equal(redirect.requests.filter(r => r.method === 'POST').length, 0);
  const lost = await transportFixture();
  lost.fetchOverride = async r => {
    if (r.path === '/api/plugin') return Response.json(narrowFixture().catalog.value);
    if (r.path.endsWith('/inspectOperation')) throw new Error('OWN-secret-password response lost');
  };
  await assert.rejects(narrowInvalidTaskProbe({ transport: lost.transport, policy: managedPolicy() }), /Transport/);
  assert.equal(lost.business().filter(r => r.method === 'POST').length, 1);
  await assert.rejects(lost.transport.rpc(canonicalRoot, 'inspectOperation', {}), /STOP/);
});
test('MANAGED HTTP400 logging failure is known reply but workflowFAIL, no next call', async () => {
  const f = await transportFixture(); mockManagedBusiness(f);
  f.recordOverride = async e => { if (e.operation === 'definitive-reply' && e.path.endsWith('/inspectOperation')) throw new Error('OWN-secret-password sink'); };
  let failure;
  await assert.rejects(narrowInvalidTaskProbe({ transport: f.transport, policy: managedPolicy() }), e => { failure = e; return e instanceof DefinitiveReplyEvidenceError; });
  assert.equal(failure.reply.status, 400); assert.equal(failure.reply.value.type, 'rpc.invalid_input');
  assert.equal(failure.workflowFailed, true); assert.equal(f.business().filter(r => r.method === 'POST').length, 1);
  assert.equal(f.requests.at(-1).path, '/api/rpc/boy-scout-wishes/inspectOperation');
});
test('READONLY entry is import-safe, create-only, durable intent BEFORE mock discovery; known reply survives final evidence failure', async t => {
  const { runInstalledReadonly } = await import('./operations-installed-sdk-readonly.mjs');
  const sdk = await offlineSdk();
  for (const blockResult of [false, true]) {
    const output = resolve(`artifacts/wish29-managed-readonly-unit-${randomUUID()}`); t.after(() => rm(output, { recursive: true, force: true }));
    let discoveries = 0, calls = 0; const paths = [];
    const deps = { loadSdk: async () => ({ OpenCode: sdk.OpenCode, Service: {
      headers: sdk.Service.headers, discover: async () => {
        discoveries++;
        const intent = JSON.parse(await readFile(join(output, 'start-intent.json'), 'utf8'));
        assert.deepEqual(intent.allowedOperations, narrowAllowedOperations); assert.equal(intent.policy.expectedURL, expectedManagedURL);
        if (blockResult && discoveries === 1) await writeFile(join(output, 'result.json'), 'OWN final-evidence blocker', { flag: 'wx' });
        return { url: expectedManagedURL };
      },
    } }), fetch: async (url, init) => {
      calls++; paths.push([init.method, url.pathname]); assert.equal(init.redirect, 'error');
      if (url.pathname === '/api/info') return Response.json({ pid: 59208, version: 'current-server', urls: [expectedManagedURL], paths: { tmp: 'OWN' } });
      if (url.pathname === '/api/plugin') return Response.json(narrowFixture().catalog.value);
      assert.equal(url.pathname, '/api/rpc/boy-scout-wishes/inspectOperation');
      return Response.json(narrowFixture().reply.value, { status: 400 });
    } };
    const options = { outputDirectory: output, expectedURL: expectedManagedURL,
      releaseFile: resolve('artifacts/wish29-single-global-036-release.json'), boundaryAcknowledged: true };
    if (blockResult) {
      let failure;
      await assert.rejects(runInstalledReadonly(options, deps), e => { failure = e; return e.code === 'EEXIST'; });
      assert.equal(failure.readonlyEvidence.passed, false); assert.equal(failure.readonlyEvidence.probeReplyReceived, true);
      assert.equal(failure.readonlyEvidence.lastDefinitiveReply.status, 400);
    } else {
      const result = await runInstalledReadonly(options, deps); assert.equal(result.passed, true);
      assert.equal(result.definitiveReply.status, 400); assert.equal(result.pinnedIdentity.pid, 59208);
      assert.deepEqual(result.allowedTrace, narrowAllowedOperations);
      assert.equal(JSON.parse(await readFile(join(output, 'result.json'), 'utf8')).passed, true);
    }
    assert.equal(discoveries, 3); assert.equal(calls, 5);
    assert.deepEqual(paths.at(-1), ['POST', '/api/rpc/boy-scout-wishes/inspectOperation']);
    await assert.rejects(runInstalledReadonly(options, deps), e => e.code === 'EEXIST'); assert.equal(discoveries, 3);
    console.log(JSON.stringify({ proof: 'OFFLINE readonly entry evidence lifecycle', finalEvidenceBlocked: blockResult,
      discoveries, calls, paths, realNetwork: 0, policyWrites: 0, createsOnlyOwnOutput: true }));
  }
});

test('READONLY038 fixed profile/original release matches; wrong id/version/hash/path/root/date or arbitrary target rejects', async () => {
  const profile = readonlyTarget('038');
  const actual = JSON.parse(await readFile(join(profile.packagePath, 'release.json'), 'utf8'));
  assert.equal(validateReadonlyRelease(actual, '038'), profile);
  assert.equal(profile.fingerprint, 'c0c429d5f3a81088dbcce9a7a6612d06eb32843ebba9411a42231eb45e8ea678');
  assert(Object.isFrozen(readonlyTargets) && Object.isFrozen(profile));
  assert.equal(readonlyTarget().packagePath, targetPath); validateReadonlyRelease(release()); validateRelease(release());
  for (const patch of [{ id: 'foreign' }, { version: '0.3.6' }, { fingerprint: '0'.repeat(64) },
    { packagePath: targetPath }, { packagePath: `${profile.packagePath}-foreign` },
    { repositoryRoot: 'D:/foreign' }, { installedAt: '' }])
    assert.throws(() => validateReadonlyRelease({ ...actual, ...patch }, '038'));
  assert.throws(() => validateReadonlyRelease(release(), '038'));
  for (const selector of ['039', '__proto__', profile.packagePath, {}, null]) assert.throws(() => readonlyTarget(selector));
});
test('READONLY038 exact catalog + ONE invalid inspect;036/foreign catalog under038 and038 under036 STOP zero POST', async () => {
  const profile = readonlyTarget('038');
  for (const [selected, actualSource] of [['038', targetPath], ['038', `${profile.packagePath}-other`], ['038', 'C:/foreign'], ['036', profile.packagePath]]) {
    const f = narrowFixture(); f.target = selected; f.catalog.value.data[0].source.path = actualSource;
    await assert.rejects(narrowInvalidTaskProbe(f)); assert.deepEqual(f.trace.map(e => e.operation), ['connect', 'catalog']);
  }
  const f = await transportFixture();
  f.fetchOverride = async request => {
    if (request.path === '/api/plugin') {
      const catalog = narrowFixture().catalog.value; catalog.data[0].source.path = profile.packagePath;
      return Response.json(catalog);
    }
    if (request.path.endsWith('/inspectOperation')) return Response.json(narrowFixture().reply.value, { status: 400 });
  };
  const result = await narrowInvalidTaskProbe({ transport: f.transport, policy: managedPolicy(), target: '038' });
  assert.deepEqual(result.trace, narrowAllowedOperations); assert.equal(result.reply.status, 400);
  assert.equal(f.discoveries, 3); assert.equal(f.makes, 1);
  assert.deepEqual(f.business().map(r => [r.method, r.path]), [['GET', '/api/plugin'], ['POST', '/api/rpc/boy-scout-wishes/inspectOperation']]);
  assert.deepEqual(f.business()[1].body, { input: { directory: canonicalRoot, taskId: 0, requestId: '0'.repeat(32) } });
  assert.equal(f.requests.at(-1).method, 'POST');
  console.log(JSON.stringify({ proof: 'OFFLINE038 target trace', target: '038', source: profile.packagePath,
    trace: result.trace, requests: f.requests.map(r => [r.method, r.path]), realNetwork: 0, resolves: 0 }));
});
test('READONLY038 entry validates original installed eight-file package BEFORE SDK; mock runtime evidence pins selected038', async t => {
  const { runInstalledReadonly } = await import('./operations-installed-sdk-readonly.mjs');
  const sdk = await offlineSdk(), profile = readonlyTarget('038');
  const output = resolve(`artifacts/wish29-readonly038-unit-${randomUUID()}`); t.after(() => rm(output, { recursive: true, force: true }));
  let loads = 0, discoveries = 0; const paths = [];
  const result = await runInstalledReadonly({ outputDirectory: output, expectedURL: expectedManagedURL,
    releaseFile: join(profile.packagePath, 'release.json'), boundaryAcknowledged: true, target: '038' }, {
    loadSdk: async () => {
      loads++;
      const proof = JSON.parse(await readFile(join(output, 'package-proof.json'), 'utf8'));
      const intent = JSON.parse(await readFile(join(output, 'start-intent.json'), 'utf8'));
      assert.equal(proof.fingerprint, profile.fingerprint); assert.equal(proof.sourcePath, profile.packagePath); assert.equal(proof.release.version, '0.3.8');
      assert.equal(intent.target, '038'); assert.deepEqual(intent.targetProfile, profile);
      return { OpenCode: sdk.OpenCode, Service: { headers: sdk.Service.headers, discover: async () => { discoveries++; return { url: expectedManagedURL }; } } };
    },
    fetch: async (url, init) => {
      paths.push([init.method, url.pathname]); assert.equal(init.redirect, 'error');
      if (url.pathname === '/api/info') return Response.json({ pid: 70123, version: 'mock-current', urls: [expectedManagedURL], paths: { tmp: 'OWN' } });
      if (url.pathname === '/api/plugin') { const catalog = narrowFixture().catalog.value; catalog.data[0].source.path = profile.packagePath; return Response.json(catalog); }
      assert.equal(url.pathname, '/api/rpc/boy-scout-wishes/inspectOperation');
      assert.deepEqual(JSON.parse(init.body), { input: { directory: canonicalRoot, taskId: 0, requestId: '0'.repeat(32) } });
      return Response.json(narrowFixture().reply.value, { status: 400 });
    },
  });
  assert.equal(result.passed, true); assert.equal(result.target, '038'); assert.equal(result.targetProfile.fingerprint, profile.fingerprint);
  assert.equal(result.definitiveReply.status, 400); assert.equal(result.pinnedIdentity.pid, 70123);
  assert.equal(loads, 1); assert.equal(discoveries, 3); assert.equal(paths.length, 5);
  assert.deepEqual(paths.at(-1), ['POST', '/api/rpc/boy-scout-wishes/inspectOperation']);
  console.log(JSON.stringify({ proof: 'OFFLINE038 entry package/evidence', target: result.target, fingerprint: profile.fingerprint,
    allowedTrace: result.allowedTrace, paths, loads, discoveries, realNetwork: 0, policyWrites: 0 }));
});
test('READONLY038 unknown selector or non-original release path rejects BEFORE output/SDK; no arbitrary target fallback', async t => {
  const { runInstalledReadonly } = await import('./operations-installed-sdk-readonly.mjs');
  for (const patch of [{ target: '039' }, { target: readonlyTarget('038').packagePath },
    { releaseFile: resolve('artifacts/wish29-single-global-036-release.json') }, { releaseFile: 'C:/foreign/release.json' }]) {
    const output = resolve(`artifacts/wish29-readonly038-negative-${randomUUID()}`); t.after(() => rm(output, { recursive: true, force: true }));
    let loads = 0;
    await assert.rejects(runInstalledReadonly({ outputDirectory: output, expectedURL: expectedManagedURL,
      releaseFile: join(readonlyTarget('038').packagePath, 'release.json'), boundaryAcknowledged: true, target: '038', ...patch },
    { loadSdk: async () => { loads++; throw new Error('SDK must not load'); } }));
    assert.equal(loads, 0); await assert.rejects(access(output), { code: 'ENOENT' });
  }
});

// Real direct CLI/main in isolated child processes, fenced BEFORE entry import.
// No production hook, SDK patch, external loader package or real service probe.
async function cliGuardFixture(t) {
  const parent = join(tmpdir(), 'opencode'); await mkdir(parent, { recursive: true });
  const own = await mkdtemp(join(parent, 'wish29-cli-guard-'));
  t.after(() => rm(own, { recursive: true, force: true }));
  const cwd = fileURLToPath(new URL('../../', import.meta.url));
  const entry = fileURLToPath(new URL('./operations-installed-sdk-readonly.mjs', import.meta.url));
  const preload = new URL('./readonly-cli-guard-preload.mjs', import.meta.url).href;
  const releaseFile = join(own, 'OWN-dummy-release.json');
  await writeFile(releaseFile, JSON.stringify(release()), { flag: 'wx' });
  const execute = promisify(execFile);
  let invocation = 0;
  return { entry, releaseFile, cwd, run: async (name, args, protectedChild = true) => {
    const audit = join(own, `audit-${++invocation}.json`);
    const env = { ...process.env, WISH29_CLI_GUARD_AUDIT: audit };
    for (const key of ['NODE_OPTIONS', 'NODE_PATH', 'OPENCODE_SESSION_ID', 'BOY_SCOUT_LOCK_PARENT']) delete env[key];
    // Inherit the actual parent verification marker; never claim another owner.
    if (!protectedChild) delete env.BOY_SCOUT_VERIFY_SESSION;
    const commandArgs = ['--import', preload, ...args];
    let result;
    try { result = { exit: 0, ...await execute(process.execPath, commandArgs,
      { cwd, env, windowsHide: true, timeout: 30000, maxBuffer: 1024 * 1024, encoding: 'utf8' }) }; }
    catch (error) { result = { exit: typeof error.code === 'number' ? error.code : null,
      stdout: error.stdout ?? '', stderr: error.stderr ?? '', signal: error.signal ?? null, killed: error.killed === true }; }
    let counts, auditReadError;
    try { counts = JSON.parse(await readFile(audit, 'utf8')); }
    catch (error) { auditReadError = error.code ?? error.name; }
    console.log(JSON.stringify({ proof: 'OFFLINE actual CLI guard child', variant: name,
      executable: process.execPath, arguments: commandArgs, cwd, ...result, counts, auditReadError }));
    assert.equal(auditReadError, undefined, 'Child preload audit unavailable; original child diagnostics logged above');
    assert.equal(counts.preloadReady, true, 'Child fence must be installed before entry');
    return { ...result, counts };
  } };
}
test('DIRECT CLI actual missing/malformed args, ack, URL and protected marker reject before output/SDK; import-only is inert', async t => {
  const f = await cliGuardFixture(t);
  const ack = '--acknowledge-discovery-before-origin-check-and-redirects';
  const cases = [
    ['no-arguments', () => []],
    ['missing-output', () => [expectedManagedURL, f.releaseFile, ack]],
    ['missing-expected-url', out => [out, f.releaseFile, ack]],
    ['missing-release', out => [out, expectedManagedURL, ack]],
    ['missing-ack', out => [out, expectedManagedURL, f.releaseFile]],
    ['wrong-ack', out => [out, expectedManagedURL, f.releaseFile, '--not-acknowledged']],
    ['wrong-url', out => [out, 'http://127.0.0.1:4097', f.releaseFile, ack]],
    ['extra-argument', out => [out, expectedManagedURL, f.releaseFile, ack, 'extra']],
    ['missing-protected-marker', out => [out, expectedManagedURL, f.releaseFile, ack]],
    ['unknown-target-selector', out => [out, expectedManagedURL, f.releaseFile, ack, '--target=039']],
    ['missing-target-value', out => [out, expectedManagedURL, f.releaseFile, ack, '--target=']],
    ['missing-target-selector-value', out => [out, expectedManagedURL, f.releaseFile, ack, '--target']],
    ['duplicate-target-selector', out => [out, expectedManagedURL, f.releaseFile, ack, '--target=036', '--target=038']],
    ['038-foreign-release-path', out => [out, expectedManagedURL, f.releaseFile, ack, '--target=038']],
  ];
  for (const [name, args] of cases) {
    const output = join(f.cwd, 'artifacts', `wish29-cli-negative-${randomUUID()}`);
    t.after(() => rm(output, { recursive: true, force: true })); // Only this OWN path if a guard regresses.
    await assert.rejects(access(output), { code: 'ENOENT' });
    const result = await f.run(name, [f.entry, ...args(output)], name !== 'missing-protected-marker');
    assert.equal(typeof result.exit, 'number'); assert.notEqual(result.exit, 0); assert.equal(result.killed ?? false, false);
    assert.match(result.stderr, /Readonly SDK probe failed; STOP\./);
    assert(!result.stderr.includes('OFFLINE_CLI_GUARD_BLOCKED'), 'Entry guard, not safety fence, must reject');
    assert.deepEqual(result.counts, { preloadReady: true, sdkLoadAttempts: 0, networkAttempts: 0, childProcessAttempts: 0 });
    await assert.rejects(access(output), { code: 'ENOENT' }, 'No evidence output before argument/policy guards');
    console.log(JSON.stringify({ proof: 'OFFLINE CLI guard output', variant: name, outputDirectory: output,
      outputExists: false, actualSdkEvaluations: 0, realServiceDiscover: 0, realNetwork: 0 }));
  }
  const url = new URL('./operations-installed-sdk-readonly.mjs', import.meta.url).href;
  const imported = await f.run('import-only', ['--input-type=module', '--eval',
    `const m = await import(${JSON.stringify(url)}); if (typeof m.runInstalledReadonly !== 'function') throw new Error('Missing export'); console.log('IMPORT_ONLY_OK');`]);
  assert.equal(imported.exit, 0); assert.match(imported.stdout, /IMPORT_ONLY_OK/);
  assert.deepEqual(imported.counts, { preloadReady: true, sdkLoadAttempts: 0, networkAttempts: 0, childProcessAttempts: 0 });
});
test('DIRECT CLI child fence self-controls block SDK evaluation and fetch BEFORE real discovery/network', async t => {
  const f = await cliGuardFixture(t);
  const sdkUrl = new URL('../../opencode/plugins/wishes/node_modules/@opencode/client/dist/promise/service.js', import.meta.url).href;
  const sdk = await f.run('fence-sdk-import-control', ['--input-type=module', '--eval', `await import(${JSON.stringify(sdkUrl)});`]);
  assert.equal(sdk.exit, 1); assert.match(sdk.stderr, /OFFLINE_CLI_GUARD_BLOCKED:sdkLoadAttempts/);
  assert.deepEqual(sdk.counts, { preloadReady: true, sdkLoadAttempts: 1, networkAttempts: 0, childProcessAttempts: 0 });
  const network = await f.run('fence-fetch-control', ['--input-type=module', '--eval', "await fetch('http://127.0.0.1:1/OFFLINE-blocked');"]);
  assert.equal(network.exit, 1); assert.match(network.stderr, /OFFLINE_CLI_GUARD_BLOCKED:networkAttempts/);
  assert.deepEqual(network.counts, { preloadReady: true, sdkLoadAttempts: 0, networkAttempts: 1, childProcessAttempts: 0 });
});
test('FULL direct CLI invalid target/ack/original release and marker STOP before SDK/output under offline fence', async t => {
  const f = await cliGuardFixture(t), entry = fileURLToPath(new URL('./operations-installed-rpc.mjs', import.meta.url));
  const original = join(readonlyTarget('038').packagePath, 'release.json');
  for (const [name, args, marker] of [
    ['full-no-args', out => [], true],
    ['full-missing-ack', out => [out, original], true],
    ['full-wrong-ack', out => [out, original, '--wrong', '--target=038'], true],
    ['full-unknown-target', out => [out, original, fullBoundaryArgument, '--target=039'], true],
    ['full-foreign-release', out => [out, f.releaseFile, fullBoundaryArgument, '--target=038'], true],
    ['full-no-marker', out => [out, original, fullBoundaryArgument, '--target=038'], false],
  ]) {
    const output = join(f.cwd, 'artifacts', `wish29-full-cli-negative-${randomUUID()}`);
    t.after(() => rm(output, { recursive: true, force: true }));
    const reply = await f.run(name, [entry, ...args(output)], marker);
    assert.equal(reply.exit, 1); assert(!reply.stderr.includes('OFFLINE_CLI_GUARD_BLOCKED'));
    assert.deepEqual(reply.counts, { preloadReady: true, sdkLoadAttempts: 0, networkAttempts: 0, childProcessAttempts: 0 });
    await assert.rejects(access(output), { code: 'ENOENT' });
  }
});
test('SDK preserves success before unavailable readiness; NEXT business waits read-only on SAME client', async () => {
  const f = await transportFixture(); await f.transport.connect();
  const first = await f.transport.rpc('D:/OWN', 'status', { directory: 'D:/OWN' });
  const saved = structuredClone(first);
  let misses = 2;
  f.discoverOverride = endpoint => misses-- > 0 ? undefined : endpoint();
  await f.transport.catalog('D:/OWN');
  assert.deepEqual(first, saved); assert.equal(f.sleeps.length, 2);
  assert.equal(f.makes, 1); assert.equal(f.lifecycle, 0); assert.equal(f.business().length, 2);
  assert.deepEqual(f.business().map(r => r.method), ['POST', 'GET']);
});
test('SDK initial unavailable stops BEFORE business; changed URL/PID/version prevents next dispatch', async () => {
  const absent = await transportFixture(); absent.discoverOverride = () => undefined;
  await assert.rejects(absent.transport.connect(), /InitialServiceUnavailable/);
  assert.equal(absent.makes, 0); assert.equal(absent.requests.length, 0); assert.equal(absent.lifecycle, 0);
  for (const field of ['url', 'pid', 'version']) {
    const f = await transportFixture(); await f.transport.connect();
    f[field] = { url: 'http://127.0.0.1:4097', pid: 124, version: '2.2.8' }[field];
    await assert.rejects(f.transport.rpc('D:/OWN', 'status', {}), /Instance.*Changed/);
    await assert.rejects(f.transport.rpc('D:/OWN', 'status', {}), /STOP/);
    assert.equal(f.business().length, 0); assert.equal(f.makes, 1); assert.equal(f.lifecycle, 0);
  }
});
test('SDK unavailable readiness is bounded; auth/protocol/transport never become expected validation', async () => {
  const unavailable = await transportFixture(); await unavailable.transport.connect();
  unavailable.discoverOverride = () => undefined;
  await assert.rejects(unavailable.transport.rpc('D:/OWN', 'status', {}), /ReadinessUnavailable/);
  assert.equal(unavailable.time, 30); assert.equal(unavailable.business().length, 0);
  for (const [status, body, contentType] of [
    [401, { _tag: 'RpcError', type: 'rpc.invalid_input', message: 'not validation' }],
    [400, { _tag: 'UnauthorizedError', message: 'OWN-secret-password' }],
    [400, { type: 'rpc.invalid_input', message: 'missing actual RpcError tag' }],
    [400, { _tag: 'HttpError', data: { _tag: 'RpcError', type: 'rpc.invalid_input', message: 'no guessed unwrap' } }],
    [500, { _tag: 'RpcError', type: 'rpc.invalid_input', message: 'wrong HTTP status' }],
    [400, 'malformed', 'application/json'], [400, 'html error', 'text/html'],
  ]) {
    const f = await transportFixture(); await f.transport.connect();
    f.fetchOverride = async r => r.path.includes('/api/rpc/') ? new Response(typeof body === 'string' ? body : JSON.stringify(body),
      { status, headers: { 'content-type': contentType ?? 'application/json' } }) : undefined;
    await assert.rejects(f.transport.rpc('D:/OWN', 'inspectOperation', {}), error => !error.message.includes('OWN-secret-password'));
    assert.equal(f.business().length, 1); await assert.rejects(f.transport.rpc('D:/OWN', 'inspectOperation', {}), /STOP/);
  }
});
test('SDK lost write response is SINGLE dispatch + STOP; original readback cannot infer confirmed ACK', async () => {
  const f = await transportFixture(); await f.transport.connect();
  f.fetchOverride = async r => { if (r.path.endsWith('/resolveInterrupted')) throw new Error('OWN-secret-password lost response'); };
  const p = probeFixture(0);
  p.sendOverride = payload => f.transport.rpc(p.input.directory, 'resolveInterrupted', payload);
  await assert.rejects(p.probes.positive(), /Transport/); await assert.rejects(p.probes.positive(), /STOP latched/);
  assert.equal(p.probes.tracking.writeConfirmed, false); assert.equal(p.sends, 1); assert.equal(f.business().length, 1);
  assert.equal(p.records[0].state, 'StoppedUnexpectedOrUnknown'); assert.equal(f.lifecycle, 0);
  assert(!JSON.stringify(f.events).includes('OWN-secret-password'));
});
test('SDK definitive ACK then unavailable NEXT readback stays confirmed, failed workflow, no second decision', async () => {
  const f = await transportFixture(); await f.transport.connect();
  const p = probeFixture(0);
  f.fetchOverride = async r => {
    if (r.path.endsWith('/resolveInterrupted')) {
      f.discoverOverride = () => undefined;
      return Response.json({ output: { state: 'confirmed', resolution: { requestId: p.input.requestId,
        outcome: 'Unknown', historicalScopeProven: false } } });
    }
  };
  p.sendOverride = payload => f.transport.rpc(p.input.directory, 'resolveInterrupted', payload);
  p.readOverride = async clone => {
    if (p.sends) await f.transport.rpc(p.input.directory, 'inspectOperation', p.input);
    return clone();
  };
  await assert.rejects(p.probes.positive(), /ReadinessUnavailable/);
  assert.equal(p.probes.tracking.writeConfirmed, true); assert.equal(p.records[0].state, 'ConfirmedAckPendingReadback');
  assert.equal(p.records[1].state, 'ConfirmedAckVerificationFailed');
  await assert.rejects(p.probes.positive(), /STOP latched/);
  assert.equal(f.business().length, 1); assert.equal(p.sends, 1); assert.equal(f.makes, 1);
  assert.equal(f.events.filter(e => e.operation === 'definitive-reply').length, 1);
});
test('SDK per-request deadline stops lost write without retry and redacts typed reply credentials', async () => {
  const f = await transportFixture({ requestMs: 20 }); await f.transport.connect();
  f.fetchOverride = async r => {
    if (r.path.endsWith('/resolveInterrupted')) return new Promise(() => {});
  };
  await assert.rejects(f.transport.rpc('D:/OWN', 'resolveInterrupted', {}), /Deadline/);
  assert.equal(f.business().length, 1); assert.equal(f.business()[0].signal.aborted, true);
  await assert.rejects(f.transport.rpc('D:/OWN', 'resolveInterrupted', {}), /STOP/);
  const redacted = await transportFixture(); await redacted.transport.connect();
  redacted.fetchOverride = async r => r.path.includes('/api/rpc/')
    ? Response.json({ _tag: 'RpcError', type: 'unavailable', message: 'OWN-secret-password', data: { reason: 'OWN-auth-user' } }, { status: 400 }) : undefined;
  await redacted.transport.rpc('D:/OWN', 'inspectOperation', {});
  assert(!JSON.stringify(redacted.events).includes('OWN-secret-password'));
  assert(!JSON.stringify(redacted.events).includes('OWN-auth-user'));
});

const mockAck = p => ({ output: { state: 'confirmed', resolution: {
  requestId: p.input.requestId, outcome: 'Unknown', historicalScopeProven: false,
} } });
function breakReplyEvidence(f, secondary) {
  const attempts = [];
  f.recordOverride = async event => {
    attempts.push(event.operation);
    if (event.operation === 'definitive-reply' || (secondary && event.operation === 'request-stopped'))
      throw new Error('OWN-secret-password evidence sink failed');
  };
  return attempts;
}
test('ROUND1 raw SDK ACK survives definitive-reply log failure AND secondary sink failure; envelope FAILS closed', async () => {
  for (const secondary of [false, true]) {
    const f = await transportFixture(); await f.transport.connect();
    const p = probeFixture(0); f.fetchOverride = async r => r.path.endsWith('/resolveInterrupted') ? Response.json(mockAck(p)) : undefined;
    const attempts = breakReplyEvidence(f, secondary); let received;
    await assert.rejects(f.transport.rpc(p.input.directory, 'resolveInterrupted', p.input), error => {
      received = error;
      return error instanceof DefinitiveReplyEvidenceError && error.workflowFailed && !error.evidencePersisted;
    });
    assert.equal(received.reply.value.output.state, 'confirmed'); assert.equal(received.reply.status, 200);
    assert.deepEqual(received.identity, { url: f.url, pid: f.pid, version: f.version });
    assert.equal(!!received.secondaryEvidenceFailed, secondary);
    assert.equal(received.reply.workflowFailed, true);
    assert.throws(() => rpcEnvelope(received.reply), DefinitiveReplyEvidenceError);
    assert(!JSON.stringify(received).includes('OWN-secret-password'));
    assert.deepEqual(attempts.slice(-2), ['definitive-reply', 'request-stopped']);
    assert.equal(f.events.filter(e => e.operation === 'definitive-reply').length, 0, 'No fabricated durable receipt');
    await assert.rejects(f.transport.rpc(p.input.directory, 'resolveInterrupted', p.input), /STOP/);
    assert.equal(f.business().length, 1); assert.equal(f.lifecycle, 0);
  }
});
test('ROUND1 valid ACK remains confirmed when transport AND resolve evidence sinks fail; original typed failure preserved', async () => {
  for (const secondary of [false, true]) {
    const f = await transportFixture(); await f.transport.connect(); const p = probeFixture(0);
    f.fetchOverride = async r => r.path.endsWith('/resolveInterrupted') ? Response.json(mockAck(p)) : undefined;
    breakReplyEvidence(f, secondary);
    p.sendOverride = payload => f.transport.rpc(p.input.directory, 'resolveInterrupted', payload);
    p.recordOverride = async () => { throw new Error('OWN-secret-password resolve sink failed'); };
    let failure;
    await assert.rejects(p.probes.positive(), error => { failure = error; return error instanceof DefinitiveReplyEvidenceError; });
    assert.equal(failure.writeConfirmed, true); assert.equal(failure.secondaryEvidenceFailed, true);
    assert.equal(failure.reply.value.output.resolution.requestId, p.input.requestId);
    assert.equal(p.probes.tracking.writeConfirmed, true); assert.equal(p.probes.tracking.stopped, true);
    assert.equal(p.probes.tracking.attempts[0].state, 'ConfirmedAckVerificationFailed');
    assert.equal(p.probes.tracking.attempts[0].evidenceRecordFailed, true);
    assert.deepEqual(p.probes.tracking.attempts[0].input, p.intents[0].input);
    assert.equal(p.records.length, 0); assert.equal(p.intents.length, 1);
    await assert.rejects(p.probes.positive(), /STOP latched/);
    assert.equal(f.business().length, 1); assert.equal(p.sends, 1);
    assert(!JSON.stringify(failure).includes('OWN-secret-password'));
    console.log(JSON.stringify({ proof: 'OFFLINE ACK sink-failure classification', writeConfirmed: failure.writeConfirmed,
      workflowFailed: failure.workflowFailed, dispatches: f.business().length, evidencePersisted: failure.evidencePersisted }));
  }
});
test('ROUND1 arbitrary success, wrong target/outcome/scope or unconfirmed reply is NOT a confirmed ACK on evidence failure', async () => {
  for (const patch of [{ state: 'unconfirmed' }, { resolution: {} },
    { resolution: { requestId: 'f'.repeat(32), outcome: 'Unknown', historicalScopeProven: false } },
    { resolution: { outcome: 'Completed' } }, { resolution: { historicalScopeProven: true } }]) {
    const f = await transportFixture(); await f.transport.connect(); const p = probeFixture(0);
    f.fetchOverride = async r => r.path.endsWith('/resolveInterrupted') ? Response.json({ output: { ...mockAck(p).output, ...patch } }) : undefined;
    breakReplyEvidence(f, true); p.sendOverride = payload => f.transport.rpc(p.input.directory, 'resolveInterrupted', payload);
    await assert.rejects(p.probes.positive(), DefinitiveReplyEvidenceError);
    assert.equal(p.probes.tracking.writeConfirmed, false); assert.equal(p.probes.tracking.attempts[0].ackValidationFailed, true);
    await assert.rejects(p.probes.positive(), /STOP latched/); assert.equal(f.business().length, 1);
  }
});
test('ROUND1 HTTP400 known reply with failed log is NEVER expected-refusal PASS; inspect and negative probes STOP', async () => {
  for (const consumer of ['raw', 'inspect-extra', 'negative-resolve']) {
    const f = await transportFixture(); await f.transport.connect(); const p = probeFixture();
    f.fetchOverride = async r => r.path.includes('/api/rpc/') ? Response.json({ _tag: 'RpcError', type: 'rpc.invalid_input',
      message: 'Expected a value greater than or equal to 1 at ["taskId"] OWN-secret-password' }, { status: 400 }) : undefined;
    breakReplyEvidence(f, true);
    const send = payload => f.transport.rpc(p.input.directory, consumer === 'negative-resolve' ? 'resolveInterrupted' : 'inspectOperation', payload);
    let failure;
    const action = consumer === 'raw' ? () => send(p.input) : consumer === 'inspect-extra'
      ? () => inspectExtraProbe({ input: p.input, patch: { arbitrary: true }, original: p.original,
        readState: p.readState, inspect: p.inspect, send, record: async () => assert.fail('No success record') })
      : () => { p.sendOverride = send; return p.probes.negative({ id: 'log-failed', kind: 'schema', patch: { taskId: 0 } }); };
    await assert.rejects(action(), error => { failure = error; return error instanceof DefinitiveReplyEvidenceError; });
    assert.equal(failure.reply.status, 400); assert.equal(failure.reply.value.type, 'rpc.invalid_input');
    assert.equal(failure.reply.value._tag, 'RpcError'); assert(!JSON.stringify(failure).includes('OWN-secret-password'));
    assert.throws(() => rpcEnvelope(failure.reply, 'rpc.invalid_input'), DefinitiveReplyEvidenceError);
    if (consumer === 'negative-resolve') {
      assert.equal(p.probes.tracking.negativeCompleted, 0); assert.equal(p.probes.tracking.writeConfirmed, false);
      assert.equal(p.probes.tracking.attempts[0].state, 'KnownReplyEvidenceFailed');
      await assert.rejects(p.probes.positive(), /STOP latched/);
    }
    await assert.rejects(f.transport.rpc(p.input.directory, 'inspectOperation', p.input), /STOP/);
    assert.equal(f.business().length, 1);
  }
});
test('ROUND1 runner-only evidence failure after valid ACK does not lose ACK or expose sink error', async () => {
  const p = probeFixture(0); p.recordOverride = async () => { throw new Error('OWN-secret-password sink unavailable'); };
  let failure;
  await assert.rejects(p.probes.positive(), error => { failure = error; return /Resolve evidence recording failed/.test(error.message); });
  assert.equal(p.probes.tracking.writeConfirmed, true); assert.equal(failure.writeConfirmed, true);
  assert.equal(failure.reply.value.output.state, 'confirmed'); assert.equal(failure.secondaryEvidenceFailed, true);
  assert(!JSON.stringify(failure).includes('OWN-secret-password')); assert(!failure.message.includes('OWN-secret-password'));
  assert.equal(p.records.length, 0); await assert.rejects(p.probes.positive(), /STOP latched/); assert.equal(p.sends, 1);
});
test('ROUND1 secondary stopped-log failure preserves genuinely lost response as unconfirmed Transport, no replay', async () => {
  const f = await transportFixture(); await f.transport.connect();
  f.fetchOverride = async r => { if (r.path.endsWith('/resolveInterrupted')) throw new Error('OWN-secret-password lost'); };
  f.recordOverride = async event => { if (event.operation === 'request-stopped') throw new Error('OWN-secret-password sink failed'); };
  let failure;
  await assert.rejects(f.transport.rpc('D:/OWN', 'resolveInterrupted', {}), error => { failure = error; return error.code === 'Transport'; });
  assert.equal(failure.reply, undefined); assert.equal(failure.secondaryEvidenceFailed, true);
  assert(!failure.message.includes('OWN-secret-password'));
  await assert.rejects(f.transport.rpc('D:/OWN', 'resolveInterrupted', {}), /STOP/); assert.equal(f.business().length, 1);
});

function narrowFixture() {
  const f = { trace: [], policy: { expectedIdentity: { url: 'http://127.0.0.1:4096', pid: 123, version: '2.2.7' },
    securityContext: 'OWN-offline-mock-existing-context', mode: 'offline-mock-only' } };
  f.identity = { ...f.policy.expectedIdentity, securityContext: f.policy.securityContext };
  f.catalog = { exit: 0, status: 200, value: { location: { directory: canonicalRoot }, data: [
    { id: 'boy-scout-wishes', state: { status: 'active' }, source: { type: 'local', path: targetPath }, features: { rpc: true } },
  ] } };
  f.reply = { exit: 1, status: 400, value: { _tag: 'RpcError', type: 'rpc.invalid_input',
    message: 'Expected a value greater than or equal to 1\n  at ["taskId"]' } };
  f.transport = {
    originBeforeDiscovery: 'OfflineMockOnly',
    connect: async policy => { f.trace.push({ operation: 'connect' }); assert.deepEqual(policy, f.policy); return f.identity; },
    catalog: async directory => { f.trace.push({ operation: 'catalog', directory }); if (f.catalogFailure) throw f.catalogFailure; return f.catalog; },
    rpc: async (directory, method, input) => {
      f.trace.push({ operation: `rpc.${method}`, directory, input });
      assert.equal(method, 'inspectOperation');
      assert.deepEqual(input, { directory: canonicalRoot, taskId: 0, requestId: '0'.repeat(32) });
      if (f.rpcFailure) throw f.rpcFailure; return f.reply;
    },
  };
  return f;
}
test('NARROW offline trace ONLY connect -> canonical036 catalog -> ONE taskId0 inspect, then terminates', async () => {
  const f = narrowFixture(); const result = await narrowInvalidTaskProbe(f);
  assert.deepEqual(result.trace, narrowAllowedOperations);
  assert.deepEqual(f.trace.map(e => e.operation), narrowAllowedOperations);
  assert.equal(f.trace[1].directory, canonicalRoot); assert.equal(f.trace[2].directory, canonicalRoot);
  assert.equal(result.passed, true); assert.equal(result.reply.status, 400);
  console.log(JSON.stringify({ proof: 'OFFLINE narrow mock trace', trace: f.trace, resolves: 0, fixtureWrites: 0,
    realDiscovery: 0, realNetwork: 0, strictOriginProof: 'Mock only; actual SDK UNSUPPORTED' }));
});
test('NARROW missing/Unknown policy or actual SDK unsupported strict-origin proof fails BEFORE any call', async () => {
  for (const policy of [undefined, {}, { expectedIdentity: {} },
    { expectedIdentity: { url: 'http://127.0.0.1:4096', pid: 123, version: 'Unknown' }, securityContext: 'OWN', mode: 'offline-mock-only' },
    { expectedIdentity: { url: 'http://127.0.0.1:4096', pid: 123, version: '2.2.7' }, securityContext: 'Unknown', mode: 'offline-mock-only' }]) {
    const f = narrowFixture(); await assert.rejects(narrowInvalidTaskProbe({ transport: f.transport, policy })); assert.equal(f.trace.length, 0);
  }
  const f = narrowFixture(); f.policy.mode = 'runtime'; await assert.rejects(narrowInvalidTaskProbe(f), /UNSUPPORTED/); assert.equal(f.trace.length, 0);
  let calls = 0;
  const actualShape = createInstalledTransport({ OpenCode: { make: () => { calls++; } },
    Service: { discover: () => { calls++; }, headers: () => { calls++; } } });
  await assert.rejects(narrowInvalidTaskProbe({ transport: actualShape, policy: narrowFixture().policy }), /UNSUPPORTED/);
  assert.equal(actualShape.originBeforeDiscovery, 'Unsupported'); assert.equal(calls, 0);
});
test('NARROW changed URL/PID/version/security context stops before catalog; no origin/context switch', async () => {
  for (const [field, value] of [['url', 'http://127.0.0.1:4097'], ['pid', 124], ['version', '2.2.8'], ['securityContext', 'other-context']]) {
    const f = narrowFixture(); f.identity[field] = value;
    await assert.rejects(narrowInvalidTaskProbe(f), /identity\/context changed/);
    assert.deepEqual(f.trace.map(e => e.operation), ['connect']);
  }
});
test('NARROW catalog wrong location/registration/source/state/RPC/evidence stops before ANY inspect', async () => {
  for (const change of [f => { f.catalog.value.location.directory = 'D:/foreign'; },
    f => { f.catalog.value.data = []; }, f => { f.catalog.value.data.push(structuredClone(f.catalog.value.data[0])); },
    f => { f.catalog.value.data[0].state.status = 'failed'; }, f => { f.catalog.value.data[0].source.path = oldPath; },
    f => { f.catalog.value.data[0].source.type = 'npm'; }, f => { f.catalog.value.data[0].features.rpc = false; },
    f => { f.catalog.workflowFailed = true; }]) {
    const f = narrowFixture(); change(f); await assert.rejects(narrowInvalidTaskProbe(f));
    assert.deepEqual(f.trace.map(e => e.operation), ['connect', 'catalog']);
  }
});
test('NARROW unexpected success/error/taskId reason or failed evidence never PASS; known reply retained, no next probe', async () => {
  for (const reply of [{ exit: 0, status: 200, value: { output: {} } },
    { exit: 1, status: 401, value: { _tag: 'RpcError', type: 'rpc.invalid_input', message: 'taskId greater than or equal to 1' } },
    { exit: 1, status: 400, value: { _tag: 'RpcError', type: 'rpc.internal', message: 'taskId greater than or equal to 1' } },
    { exit: 1, status: 400, value: { type: 'rpc.invalid_input', message: 'taskId greater than or equal to 1' } },
    { exit: 1, status: 400, value: { _tag: 'RpcError', type: 'rpc.invalid_input', message: 'other field' } },
    { exit: 1, status: 400, value: { _tag: 'RpcError', type: 'rpc.invalid_input', message: 'taskId arbitrary error' } }]) {
    const f = narrowFixture(); f.reply = reply; let failure;
    await assert.rejects(narrowInvalidTaskProbe(f), error => { failure = error; return true; });
    assert.deepEqual(failure.reply, reply); assert.deepEqual(f.trace.map(e => e.operation), narrowAllowedOperations);
  }
  for (const stage of ['catalog', 'rpc']) {
    const f = narrowFixture(); const failure = new DefinitiveReplyEvidenceError(stage === 'catalog' ? f.catalog : f.reply, f.identity);
    f[`${stage}Failure`] = failure;
    await assert.rejects(narrowInvalidTaskProbe(f), error => error === failure);
    assert.deepEqual(f.trace.map(e => e.operation), stage === 'catalog' ? ['connect', 'catalog'] : narrowAllowedOperations);
  }
});

test('foreign refusal rejects builtin rpc.unavailable and wrong/missing owner reason after readiness', async () => {
  for (const value of [
    { type: 'rpc.unavailable', message: 'RPC is unavailable: boy-scout-wishes' },
    { type: 'unavailable', message: 'unavailable', data: { reason: 'different reason' } },
    { type: 'unavailable', message: 'unavailable', data: {} },
  ]) {
    let calls = 0;
    await assert.rejects(verifyForeignRefusal('D:/OWN/foreign', async () => {}, async (directory, method, input, expectedError) => {
      calls++;
      return rpcEnvelope({ exit: 1, value }, expectedError);
    }));
    assert.equal(calls, 1, 'No POST retry on refusal mismatch');
  }
});

test('OWN local hooks/signing settings protect real child CLI claim -> Git worktree add against fake global config', async t => {
  const parent = join(tmpdir(), 'opencode'); await mkdir(parent, { recursive: true });
  const out = await mkdtemp(join(parent, 'wish29-installed-host-hooks-'));
  t.after(() => rm(out, { recursive: true, force: true })); // Only this disposable OWN tree.
  const root = join(out, 'repo'), foreign = join(out, 'foreign'), control = join(out, 'positive-control');
  const emptyHooks = join(out, 'empty-hooks'), fakeHooks = join(out, 'fake-global-hooks');
  const marker = join(out, 'protected-hook-marker'), controlMarker = join(out, 'positive-hook-marker');
  const fakeGlobal = join(out, 'OWN-global.gitconfig');
  for (const dir of [root, foreign, control, emptyHooks, fakeHooks]) await mkdir(dir);
  const quoteConfig = value => `"${value.replaceAll('\\', '/').replaceAll('"', '\\"')}"`;
  await writeFile(fakeGlobal, `[core]\n hooksPath = ${quoteConfig(fakeHooks)}\n[commit]\n gpgsign = true\n[gpg]\n program = ${quoteConfig(join(out, 'signing-must-not-run'))}\n[user]\n name = OWN hook fixture\n email = own-fixture@example.invalid\n`);
  // Git's shell builtin printf only; marker destination is OWN child environment.
  await writeFile(join(fakeHooks, 'post-checkout'), '#!/bin/sh\nprintf "%s\\n" "OWN fake post-checkout" >> "$OWN_GIT_HOOK_MARKER"\n', { mode: 0o755 });
  const env = { ...process.env, GIT_CONFIG_GLOBAL: fakeGlobal, GIT_CONFIG_NOSYSTEM: '1', OWN_GIT_HOOK_MARKER: marker };
  for (const key of ['GIT_CONFIG_PARAMETERS', 'GIT_CONFIG_COUNT', 'BOY_SCOUT_VERIFY_SESSION', 'BOY_SCOUT_LOCK_PARENT', 'OPENCODE_SESSION_ID']) delete env[key];
  const exec = promisify(execFile);
  const run = async (file, args, cwd, extra = {}) => (await exec(file, args, { cwd, env: { ...env, ...extra }, windowsHide: true, timeout: 60000, maxBuffer: 2 * 1024 * 1024, encoding: 'utf8' })).stdout.trim();
  const rawGit = (args, dir, extra) => run('git', args, dir, extra);
  // Same defense-in-depth -c adapter as runner, but child CLI below gets NO -c.
  const git = (args, dir) => rawGit(['-c', `core.hooksPath=${emptyHooks}`, '-c', 'commit.gpgsign=false', ...args], dir);
  for (const dir of [root, foreign]) await initializeOwnedGitFixture(dir, emptyHooks, git);
  for (const dir of [root, foreign]) {
    assert.equal(await rawGit(['config', '--local', '--get', 'core.hooksPath'], dir), emptyHooks);
    assert.equal(await rawGit(['config', '--local', '--get', 'commit.gpgsign'], dir), 'false');
    assert.equal(await rawGit(['config', '--get', 'commit.gpgsign'], dir), 'false');
  }
  assert.equal(await rawGit(['config', '--file', fakeGlobal, '--get', 'commit.gpgsign'], root), 'true');
  const fakeBefore = await readFile(fakeGlobal);

  // Harmless positive control: prove THIS fake global hook really runs on a
  // disposable worktree when local protection is absent; never reads real global.
  await git(['init', '-q', '--template=', '-b', 'main'], control);
  await writeFile(join(control, 'own.txt'), 'OWN positive control\n');
  await rawGit(['add', '.'], control);
  await rawGit(['-c', 'commit.gpgsign=false', 'commit', '-qm', 'OWN positive control baseline'], control);
  await rawGit(['worktree', 'add', '-q', '--no-track', '-b', 'own-positive', join(out, 'positive-worktree'), 'main'], control, { OWN_GIT_HOOK_MARKER: controlMarker });
  assert.equal((await readFile(controlMarker, 'utf8')).trim(), 'OWN fake post-checkout');

  await mkdir(join(root, 'scripts'));
  const scripts = ['wishes.ps1', 'workspace-lock.ps1', 'wish-lock-lifecycle.ps1', 'wish-pool-status.ps1', 'wish-pool-task.ps1'];
  for (const name of scripts) await copyFile(join(canonicalRoot, 'scripts', name), join(root, 'scripts', name));
  const cliHash = createHash('sha256').update(await readFile(join(root, 'scripts/wishes.ps1'))).digest('hex');
  await writeFile(join(root, '.gitignore'), '/.agent-work/\n/artifacts/\n');
  await rawGit(['add', '.'], root);
  await rawGit(['commit', '-qm', 'OWN actual current canonical CLI baseline'], root); // No per-command signing override.
  const cli = (...args) => run('pwsh', ['-NoProfile', '-File', join(root, 'scripts/wishes.ps1'), ...args, ...(args[0] === 'list' ? ['-Json'] : [])], root);
  await cli('add', '-Title', 'OWN hook-isolation fixture');
  await cli('claim', '-Id', '1', '-Session', 'ses_ownedHookRegression', '-Agent', 'pool-1');
  const claim = JSON.parse(await cli('list', '-Id', '1'))[0];
  const worktree = `${root}-wish-000001`;
  assert.equal(claim.Id, 1); assert.equal(claim.Status, 'active'); assert.equal(claim.Session, 'ses_ownedHookRegression');
  const actualDirectory = await stat(claim.Worktree, { bigint: true });
  const expectedDirectory = await stat(worktree, { bigint: true });
  assert(actualDirectory.isDirectory() && expectedDirectory.isDirectory(), 'Both OWN worktree paths must exist as directories');
  assert(actualDirectory.ino > 0n && expectedDirectory.ino > 0n, 'Filesystem identity unavailable; do not infer equality from a Windows alias');
  assert.equal(actualDirectory.dev, expectedDirectory.dev);
  assert.equal(actualDirectory.ino, expectedDirectory.ino);
  assert.equal(await rawGit(['branch', '--show-current'], worktree), 'wishes/wish-000001');
  assert.equal(await rawGit(['config', '--local', '--get', 'core.hooksPath'], worktree), emptyHooks);
  assert.equal(await rawGit(['config', '--local', '--get', 'commit.gpgsign'], worktree), 'false');
  assert.equal(await rawGit(['config', '--get', 'commit.gpgsign'], worktree), 'false');
  await assert.rejects(access(marker), { code: 'ENOENT' });
  assert.deepEqual(await readFile(fakeGlobal), fakeBefore);
  console.log(JSON.stringify({ proof: 'OWN real child claim/worktree isolation', cliSha256: cliHash, childExit: 0, syntheticSession: claim.Session,
    worktree: claim.Worktree, positiveHookRan: true, protectedHookRan: false, inheritedLocalSigning: false, realGlobalEdited: false, hostCalled: false }));
});
