import assert from 'node:assert/strict';
import { test } from 'node:test';
import { createQueueController } from '../src/tui-controller.mjs';

const requestId = 'a'.repeat(32), revision = 'b'.repeat(64);
const tick = () => new Promise(yes => setImmediate(yes));
async function fixture(t) {
  const tasks = [42, 43].map(id => ({ id, title: `Task${id}`, status: 'blocked', session: `ses_own${id}`,
    operationsRequiringInspection: [{ requestId, command: 'original' }] }));
  const proof = { taskId: 42, requestId, revision, command: 'original', canResolve: true, checkedAt: '2026-12-19T00:00:00Z',
    executionState: 'Unknown', outcome: 'Unknown', transitionEligible: false, transitionAllowed: false, lastResolution: null };
  const f = { tasks, proof, calls: [], confirms: [], prompts: [], scope: { sessionID: 'ses_caller', location: { directory: 'D:/own' } } };
  f.controller = createQueueController({ changed() {}, openSession() {}, call: async (method, input, options) => {
    f.calls.push({ method, input, options });
    if (method === 'status') return { tasks, observedAt: '2026-12-19T00:00:00Z' };
    if (method === 'inspectOperation') { if (f.heldInspect) await f.heldInspect; if (f.readError) throw new Error('read denied'); return { ...proof, taskId: input.taskId }; }
    assert.equal(method, 'resolveInterrupted');
    if (f.heldWrite) await f.heldWrite;
    if (f.writeError) throw f.writeError;
    return f.result ?? { state: 'confirmed', resolution: { requestId, resolvedAt: '2026-12-19T00:01:00Z', outcome: 'Unknown' } };
  } });
  t.after(() => f.controller.dispose());
  f.dialog = { prompt: async input => { f.prompts.push(input); return f.reason ?? 'Адресное решение владельца'; },
    confirm: async input => { f.confirms.push(input); if (f.heldConfirm) await f.heldConfirm; return f.confirm !== false; } };
  f.controller.select(f.scope); await tick(); return f;
}
const writes = f => f.calls.filter(item => item.method === 'resolveInterrupted');
test('selection/inspect/cancel never writes; explicit exact target, reason and informed confirmation send once', async t => {
  const f = await fixture(t), c = f.controller;
  const index = c.rows().findIndex(task => task.id === 42);
  assert(index >= 0);
  c.choose(index);
  assert.equal(c.selected().id, 42);
  assert.equal(writes(f).length, 0);
  await c.inspectOperation(requestId); assert.equal(writes(f).length, 0);
  f.confirm = false; await c.resolveInterrupted(requestId, f.dialog);
  assert.equal(writes(f).length, 0); assert.equal(c.operation(requestId).reason, 'Адресное решение владельца');
  f.confirm = true; await c.resolveInterrupted(requestId, f.dialog);
  assert.equal(f.prompts.length, 1); assert.equal(writes(f).length, 1);
  assert.deepEqual(writes(f)[0].input, { directory: 'D:/own', taskId: 42, requestId, expectedRevision: revision,
    reason: 'Адресное решение владельца', confirmed: true, acceptUnknownScope: true });
  assert.equal(writes(f)[0].options.signal, undefined);
  assert(f.confirms[0].message.includes(requestId)); assert(f.confirms[0].title.includes('№42'));
  assert.match(f.confirms[0].message, /НЕ доказана.*Unknown/s);
  await c.resolveInterrupted(requestId, f.dialog); assert.equal(writes(f).length, 1);
});
test('reason cancel, blank and over-limit are local; no confirmation/write or changed revision', async t => {
  const f = await fixture(t), c = f.controller;
  await c.inspectOperation(requestId);
  for (const reason of ['', ' ', 'x'.repeat(2001)]) {
    f.reason = reason; await c.resolveInterrupted(requestId, f.dialog);
    assert.equal(writes(f).length, 0); assert.equal(f.confirms.length, 0);
    await c.inspectOperation(requestId);
  }
  const cancel = { prompt: async () => undefined, confirm: async () => assert.fail('cancel must not confirm') };
  await c.resolveInterrupted(requestId, cancel); assert.equal(writes(f).length, 0);
});
test('local read retry preserves last good and timestamps; historical resolution differs from fresh policy', async t => {
  const f = await fixture(t), c = f.controller;
  const history = { requestId, resolvedAt: '2026-12-18T00:00:00Z', warning: 'Прервано; исход неизвестен; закрыто владельцем.' };
  f.proof.lastResolution = history; f.proof.canResolve = false; f.proof.transitionAllowed = false;
  await c.inspectOperation(requestId);
  const good = c.operation(requestId).value;
  assert.equal(good.lastResolution.resolvedAt, history.resolvedAt); assert.equal(good.transitionAllowed, false);
  f.readError = true; await c.inspectOperation(requestId);
  assert.equal(c.operation(requestId).value, good); assert.match(c.operation(requestId).error, /read denied/);
  assert.equal(c.snapshot().data.tasks.length, 2);
  f.readError = false; await c.inspectOperation(requestId); assert.equal(c.operation(requestId).error, '');
  await c.resolveInterrupted(requestId, f.dialog); assert.equal(writes(f).length, 0);
});
test('navigation while confirm/inspect/write is pending never applies reply to another task or scope and cannot replay', async t => {
  const f = await fixture(t), c = f.controller;
  await c.inspectOperation(requestId);
  let release;
  f.heldConfirm = new Promise(yes => { release = yes; });
  const pending = c.resolveInterrupted(requestId, f.dialog); await tick();
  c.choose(1); release(); await pending; assert.equal(writes(f).length, 0); assert.equal(c.operation(requestId), undefined);
  c.choose(0); f.heldConfirm = null;
  f.heldWrite = new Promise(yes => { release = yes; });
  const writing = c.resolveInterrupted(requestId, f.dialog); await tick(); assert.equal(writes(f).length, 1);
  c.select({ sessionID: 'ses_elsewhere', location: { directory: 'D:/elsewhere' } }); await tick();
  release(); await writing; assert.equal(c.operation(requestId), undefined);
  c.select(f.scope); await tick(); assert.equal(c.operation(requestId).decision, 'confirmed');
  await c.resolveInterrupted(requestId, f.dialog); assert.equal(writes(f).length, 1);
  // Late read is stored only under its exact original scope/task key.
  f.heldInspect = new Promise(yes => { release = yes; });
  const reading = c.inspectOperation(requestId); await tick(); c.choose(1);
  release(); assert.equal(await reading, undefined); assert.equal(c.operation(requestId), undefined);
});
test('lost response only permits addressed inspection, one event; stale revision asks fresh inspect, never automatic retry', async t => {
  const f = await fixture(t), c = f.controller;
  await c.inspectOperation(requestId); f.writeError = new Error('transport response lost');
  await c.resolveInterrupted(requestId, f.dialog); assert.equal(c.operation(requestId).decision, 'unconfirmed');
  await c.resolveInterrupted(requestId, f.dialog); assert.equal(writes(f).length, 1);
  await c.inspectOperation(requestId); // Even absent event does not license replay.
  assert.equal(c.operation(requestId).decision, 'unconfirmed');
  await c.resolveInterrupted(requestId, f.dialog); assert.equal(writes(f).length, 1);
  f.proof.lastResolution = { requestId, resolvedAt: 'now', outcome: 'Unknown' }; f.proof.canResolve = false;
  await c.inspectOperation(requestId); assert.equal(c.operation(requestId).decision, 'confirmed'); assert.equal(writes(f).length, 1);
  c.choose(1); await c.inspectOperation(requestId);
  f.proof.lastResolution = null; f.proof.canResolve = true;
  await c.inspectOperation(requestId);
  f.writeError = Object.assign(new Error('Наблюдение изменилось. Повторите проверку.'), { type: 'unavailable' });
  await c.resolveInterrupted(requestId, f.dialog); assert.equal(writes(f).length, 2);
  await c.resolveInterrupted(requestId, f.dialog); assert.equal(writes(f).length, 2);
  assert.match(c.operation(requestId).error, /Наблюдение изменилось/);
});
test('delayed decision has duplicate guard and local draft can be edited without mutation', async t => {
  const f = await fixture(t), c = f.controller; await c.inspectOperation(requestId);
  await c.editReason(requestId, f.dialog); f.reason = 'Уточнённая причина'; await c.editReason(requestId, f.dialog);
  let release; f.heldWrite = new Promise(yes => { release = yes; });
  const pending = c.resolveInterrupted(requestId, f.dialog); await tick();
  await c.resolveInterrupted(requestId, f.dialog); await c.inspectOperation(requestId);
  assert.equal(writes(f).length, 1); assert.equal(writes(f)[0].input.reason, 'Уточнённая причина');
  assert.equal(c.snapshot().loading, false); release(); await pending;
});
test('dialog failure is local and never submits a write', async t => {
  const f = await fixture(t), c = f.controller; await c.inspectOperation(requestId);
  await c.editReason(requestId, { prompt: async () => { throw new Error('dialog unavailable'); } });
  assert.match(c.operation(requestId).error, /Причина не подтверждена/); assert.equal(writes(f).length, 0);
  await c.inspectOperation(requestId); await c.editReason(requestId, f.dialog);
  await c.resolveInterrupted(requestId, { confirm: async () => { throw new Error('dialog unavailable'); } });
  assert.match(c.operation(requestId).error, /Подтверждение не получено/); assert.equal(writes(f).length, 0);
  assert.equal(c.operation(requestId).busy, '');
});
