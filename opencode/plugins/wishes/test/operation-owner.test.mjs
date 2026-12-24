import assert from 'node:assert/strict';
import { test } from 'node:test';
import { mkdtemp, mkdir, rm, readFile } from 'node:fs/promises';
import { join } from 'node:path';
import { tmpdir } from 'node:os';
import { makeOwner, acquireOwner } from '../src/owner.mjs';

const requestId = 'a'.repeat(32), revision = 'b'.repeat(64);
async function fixture(t) {
  const dir = await mkdtemp(join(tmpdir(), 'wish29-owner-'));
  t.after(() => rm(dir, { recursive: true, force: true }));
  const root = join(dir, 'queue'), tree = `${root}-wish-000042`, foreign = join(dir, 'foreign');
  for (const path of [join(root, '.git'), tree, join(foreign, '.git')]) await mkdir(path, { recursive: true });
  const task = { Id: 42, Session: 'ses_originalOwner', Branch: 'wishes/wish-000042', Worktree: tree,
    LockOperations: [{ requestId, command: 'original command; never execute' }] };
  const caps = { operationResolution: 'workspace-interruption-resolution-v1', operationReconciliation: 'workspace-reconciliation-v1' };
  const proof = { requestId, revision, checkedAt: '2026-12-19T00:00:00Z', executionState: 'Unknown', outcome: 'Unknown',
    reasonCode: 'LegacyScopeIncomplete', transitionEligible: false, transitionAllowed: false, transitionBasis: 'None', lastResolution: null };
  const calls = [];
  const f = { root, tree, foreign, task, caps, proof, calls, writes: 0,
    input: { directory: root, taskId: 42, requestId },
    decision: { directory: root, taskId: 42, requestId, expectedRevision: revision, reason: 'Явное решение владельца', confirmed: true, acceptUnknownScope: true } };
  f.run = async (file, args, { cwd, signal }) => {
    calls.push({ file, args, cwd });
    if (file === 'git') {
      if (args.includes('--git-common-dir')) return join(cwd === foreign ? foreign : root, '.git');
      if (args.includes('--show-toplevel')) return f.top ?? root;
      if (args.includes('--show-current')) return f.branch ?? task.Branch;
      assert.fail(`Unexpected git ${args}`);
    }
    assert.equal(file, 'pwsh'); assert.equal(cwd, root); assert.equal(args[2], join(root, 'scripts/wishes.ps1'));
    assert.equal(args.at(-1), '-Json');
    const action = args[3];
    if (action === 'status') return JSON.stringify({ contract: 'wish-queue-status-v1', capabilities: caps, tasks: [] });
    if (action === 'list') return JSON.stringify([task]);
    assert.equal(args[args.indexOf('-Session') + 1], 'ses_originalOwner');
    assert.equal(args[args.indexOf('-RequestId') + 1], requestId);
    assert(!args.includes('-Command')); assert(!args.includes('reconcile-operation'));
    if (action === 'inspect-operation') { if (f.held) await f.held; if (f.inspectError) throw new Error(f.inspectError); return JSON.stringify(proof); }
    assert.equal(action, 'resolve-interrupted'); assert.equal(signal, undefined);
    f.writes++;
    assert.equal(args[args.indexOf('-ExpectedRevision') + 1], revision);
    assert.equal(args[args.indexOf('-Reason') + 1], f.decision.reason);
    assert(args.includes('-AcceptUnknownScope'));
    proof.lastResolution = { requestId, decision: 'InterruptedUnknown', outcome: 'Unknown', historicalScopeProven: false,
      resolvedAt: '2026-12-19T00:01:00Z', warning: 'Прервано; исход неизвестен; закрыто владельцем.' };
    proof.transitionAllowed = true; proof.transitionBasis = 'OwnerResolution';
    if (f.loseResponse) throw new Error('lost response after append');
    return JSON.stringify(proof.lastResolution);
  };
  f.owner = makeOwner(root, f.run); t.after(() => f.owner.close()); return f;
}
test('fresh addressed inspect is read-only and compact; write derives original owner and preserves Unknown', async t => {
  const f = await fixture(t);
  const view = await f.owner.inspectOperation(f.input);
  assert.equal(view.canResolve, true); assert.equal(view.command, f.task.LockOperations[0].command);
  assert.equal(view.scope, undefined); assert.equal(f.writes, 0);
  const result = await f.owner.resolveInterrupted(f.decision);
  assert.equal(result.state, 'confirmed'); assert.equal(result.resolution.outcome, 'Unknown'); assert.equal(f.writes, 1);
  const after = await f.owner.inspectOperation(f.input);
  assert.equal(after.canResolve, false); assert.equal(after.executionState, 'Unknown'); assert.equal(after.transitionEligible, false);
  assert.equal(after.transitionAllowed, true); assert.equal(after.lastResolution.resolvedAt, '2026-12-19T00:01:00Z');
  assert.equal(after.checkedAt, '2026-12-19T00:00:00Z');
  assert.equal(f.calls.filter(c => c.args[3] === 'inspect-operation').length, 3);
});
test('fresh capability/root/location/identity refusal, no caller session or arbitrary command accepted', async t => {
  const f = await fixture(t);
  for (const patch of [{ session: 'ses_foreign' }, { Command: 'evil' }, { exitCode: 0 }, { taskId: 0 }, { requestId: '../x' },
    { reason: ' ' }, { reason: 'x'.repeat(2001) }, { confirmed: false }, { acceptUnknownScope: false }])
    await assert.rejects(f.owner.resolveInterrupted({ ...f.decision, ...patch }));
  assert.equal(f.calls.length, 0);
  await assert.rejects(f.owner.inspectOperation({ ...f.input, directory: f.foreign }), /проекту-владельцу/);
  f.top = f.foreign; await assert.rejects(f.owner.inspectOperation(f.input), /repositoryRoot/); f.top = null;
  await f.owner.inspectOperation(f.input);
  f.caps.operationResolution = 'old';
  await assert.rejects(f.owner.resolveInterrupted(f.decision), /Canonical/);
  f.caps.operationResolution = 'workspace-interruption-resolution-v1';
  f.branch = 'wrong'; await assert.rejects(f.owner.resolveInterrupted(f.decision), /identity/); f.branch = null;
  f.task.Session = 'foreign'; await assert.rejects(f.owner.inspectOperation(f.input), /identity/);
  assert.equal(f.writes, 0);
});
test('stale revision, resolved history, live/reused/access proof deny before write', async t => {
  const f = await fixture(t);
  await assert.rejects(f.owner.resolveInterrupted({ ...f.decision, expectedRevision: 'c'.repeat(64) }), /Наблюдение изменилось/);
  for (const code of ['LiveScope', 'UnknownEvidenceUnavailable', 'LocalExecutionExcluded']) {
    f.proof.reasonCode = code;
    await assert.rejects(f.owner.resolveInterrupted(f.decision), /нерешённый LegacyScopeIncomplete/);
  }
  f.proof.reasonCode = 'LegacyScopeIncomplete'; f.inspectError = 'access denied / reused identity';
  await assert.rejects(f.owner.resolveInterrupted(f.decision), /access denied/); f.inspectError = null;
  f.proof.lastResolution = { requestId, resolvedAt: 'old', warning: 'old', decision: 'InterruptedUnknown', outcome: 'Unknown', historicalScopeProven: false };
  await assert.rejects(f.owner.resolveInterrupted(f.decision), /нерешённый LegacyScopeIncomplete/);
  assert.equal(f.writes, 0);
});
test('RAW owner rejects EACH session/command/arbitrary extra for BOTH methods before ANY subprocess', async t => {
  const f = await fixture(t);
  for (const patch of [{ session: 'ses_foreign' }, { command: 'NEVER' }, { arbitrary: true }]) {
    await assert.rejects(f.owner.inspectOperation({ ...f.input, ...patch }), /Нужны рабочая копия/);
    await assert.rejects(f.owner.resolveInterrupted({ ...f.decision, ...patch }), /Нужны рабочая копия/);
  }
  assert.equal(f.calls.length, 0); assert.equal(f.writes, 0);
});
test('invalid ID/revision types, coercible values and nonlowercase hex deny BEFORE ANY subprocess', async t => {
  const f = await fixture(t);
  const bad = size => [undefined, null, 17, {}, [ 'a'.repeat(size) ], new String('a'.repeat(size)),
    { toString: () => 'a'.repeat(size) }, 'a'.repeat(size - 1), 'a'.repeat(size + 1), 'A'.repeat(size), 'g'.repeat(size)];
  for (const requestId of bad(32)) {
    await assert.rejects(f.owner.inspectOperation({ ...f.input, requestId }), /32 lowercase hex/);
    await assert.rejects(f.owner.resolveInterrupted({ ...f.decision, requestId }), /32 lowercase hex/);
  }
  for (const expectedRevision of bad(64))
    await assert.rejects(f.owner.resolveInterrupted({ ...f.decision, expectedRevision }), /64 lowercase hex/);
  assert.equal(f.calls.length, 0); assert.equal(f.writes, 0);
  assert.equal((await f.owner.inspectOperation(f.input)).requestId, requestId);
});
test('malformed output revision and lastResolution original ID fail inspection and deny writes', async t => {
  const f = await fixture(t);
  const proofBefore = structuredClone(f.proof), taskBefore = structuredClone(f.task);
  for (const revision of [null, 17, {}, 'B'.repeat(64), 'g'.repeat(64), 'b'.repeat(63), 'b'.repeat(65)]) {
    f.proof.revision = revision;
    await assert.rejects(f.owner.inspectOperation(f.input), /Неверный ответ inspect-operation/);
    await assert.rejects(f.owner.resolveInterrupted(f.decision), /Неверный ответ inspect-operation/);
  }
  f.proof.revision = revision;
  for (const requestId of [null, 17, {}, ['a'.repeat(32)], 'A'.repeat(32), 'g'.repeat(32), 'a'.repeat(31), 'c'.repeat(32)]) {
    f.proof.lastResolution = { requestId };
    await assert.rejects(f.owner.inspectOperation(f.input), /Неверный исходный ID/);
    await assert.rejects(f.owner.resolveInterrupted(f.decision), /Неверный исходный ID/);
  }
  assert.equal(f.writes, 0); assert.deepEqual(f.task, taskBefore);
  f.proof.lastResolution = null;
  assert.deepEqual(f.proof, proofBefore);
  assert.equal((await f.owner.inspectOperation(f.input)).lastResolution, null);
});
test('single bounded operation lane across owner/location instances, no unbounded waiting or replay after lost answer', async t => {
  const f = await fixture(t), first = acquireOwner(f.root, f.run), second = acquireOwner(join(f.root, '.'), f.run);
  t.after(() => { first.release(); second.release(); });
  let release, entered;
  f.held = new Promise(yes => { release = yes; });
  const begun = new Promise(yes => { entered = yes; });
  const original = f.run;
  const heldOwner = makeOwner(f.root, async (...args) => { if (args[1][3] === 'inspect-operation') entered(); return original(...args); });
  t.after(() => heldOwner.close());
  const pending = heldOwner.resolveInterrupted(f.decision); await begun;
  let drained = false;
  const drain = heldOwner.drainOperations().then(() => { drained = true; });
  const before = f.calls.length;
  await assert.rejects(first.owner.resolveInterrupted(f.decision), /уже выполняется/);
  await assert.rejects(second.owner.inspectOperation(f.input), /уже выполняется/);
  assert.equal(f.calls.length, before, 'busy callers must not fan out subprocesses');
  assert.equal(drained, false);
  f.loseResponse = true; release();
  assert.equal((await pending).state, 'unconfirmed'); await drain; assert.equal(drained, true); assert.equal(f.writes, 1);
  const checked = await second.owner.inspectOperation(f.input);
  assert.equal(checked.lastResolution.outcome, 'Unknown'); assert.equal(f.writes, 1);
  await assert.rejects(first.owner.resolveInterrupted(f.decision), /нерешённый LegacyScopeIncomplete/);
  assert.equal(f.writes, 1);
});
test('RPC schemas bind exact targets and location handler denies foreign caller before owner', async () => {
  // SDK-free contract fixture: execute the real module with only Rpc.define and
  // Plugin.define replaced by identity adapters. Installed SDK validation is separate.
  const load = source => import(`data:text/javascript;base64,${Buffer.from(source).toString('base64')}`);
  const rpcSource = await readFile(new URL('../src/rpc.mjs', import.meta.url), 'utf8');
  const { operationMethods } = await load(rpcSource.replace("import { Rpc } from '@opencode/plugin/rpc';", 'const Rpc = { define: value => value };'));
  const walk = value => {
    if (!value || typeof value !== 'object') return;
    assert(!Object.hasOwn(value, 'pattern'), 'Host pattern-policy must not be required anywhere in input/output schemas');
    for (const child of Object.values(value)) walk(child);
  };
  walk(operationMethods);
  const exact = (schema, size) => assert.deepEqual(schema, { type: 'string', minLength: size, maxLength: size });
  exact(operationMethods.inspectOperation.input.properties.requestId, 32);
  exact(operationMethods.resolveInterrupted.input.properties.requestId, 32);
  exact(operationMethods.resolveInterrupted.input.properties.expectedRevision, 64);
  exact(operationMethods.inspectOperation.output.properties.requestId, 32);
  exact(operationMethods.inspectOperation.output.properties.revision, 64);
  for (const field of [operationMethods.inspectOperation.output.properties.lastResolution, operationMethods.resolveInterrupted.output.properties.resolution]) {
    assert.deepEqual(field.anyOf[0], { type: 'null' });
    assert.equal(field.anyOf[1].additionalProperties, false);
    exact(field.anyOf[1].properties.requestId, 32);
  }
  const schema = operationMethods.resolveInterrupted.input;
  assert.equal(schema.additionalProperties, false); assert.equal(schema.properties.reason.maxLength, 2000);
  assert.equal(schema.properties.confirmed.const, true); assert.equal(schema.properties.acceptUnknownScope.const, true);
  assert(!('Session' in schema.properties)); assert(!('Command' in schema.properties)); assert(!('offset' in schema.properties));
  let source = await readFile(new URL('../src/index.mjs', import.meta.url), 'utf8');
  source = source.replace("import { Plugin } from '@opencode/plugin';", 'const Plugin = { define: value => value };')
    .replace("import { Wishes } from './rpc.mjs';", 'const Wishes = {};')
    .replace("from './owner.mjs'", `from '${new URL('../src/owner.mjs', import.meta.url).href}'`);
  const { bindLocation } = await load(source);
  let calls = 0;
  const handler = bindLocation({ location: { directory: 'D:/own' } }, async () => { calls++; return 'ok'; });
  const call = { error: (type, message, data) => ({ type, message, data }) };
  assert.equal((await handler({ directory: 'D:/foreign' }, call)).type, 'unavailable'); assert.equal(calls, 0);
  assert.equal(await handler({ directory: 'D:\\own' }, call), 'ok'); assert.equal(calls, 1);
});
