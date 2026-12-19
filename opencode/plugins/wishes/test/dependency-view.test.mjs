import assert from 'node:assert/strict';
import { test } from 'node:test';
import { blockSummary, dependencyObservation, createQueueController } from '../src/tui-controller.mjs';
const flush = () => new Promise(resolve => setImmediate(resolve));
const stamp = '2026-12-19T00:00:00Z';
const task = (pendingIds, integratedIds, state = pendingIds?.length ? 'Pending' : 'Ready', checkedAt = stamp) => ({
  id: 19, status: 'blocked', block: { id: 'original-block', kind: 'wish-dependency', reason: 'original reason', dependsOn: [17, 18],
    observation: { state, pendingIds, integratedIds, checkedAt } },
});
test('only typed unresolved dependencies are awaited; original set is never rewritten', () => {
  assert.equal(blockSummary(task([17, 18], [])), 'Ожидает №17, №18');
  const value = task([17], [18]);
  assert.equal(blockSummary(value), 'Ожидает №17');
  assert.deepEqual(value.block.dependsOn, [17, 18]);
  assert.equal(blockSummary(task([], [17, 18])), 'Зависимости готовы; проверяется допуск');
  assert.match(blockSummary(task(null, null, 'Unknown')), /не подтверждено/);
  for (const observation of [
    { state: 'Pending', message: 'Ожидается интеграция: 17.' },
    { state: 'Ready' },
    { state: 'Pending', pendingIds: [17], integratedIds: [], checkedAt: stamp },
    { state: 'Ready', pendingIds: [17], integratedIds: [18], checkedAt: stamp },
    { state: 'Pending', pendingIds: [17, 17], integratedIds: [18], checkedAt: stamp },
  ]) {
    const invalid = { ...value, block: { ...value.block, observation } };
    assert.equal(dependencyObservation(invalid), null);
    assert.match(blockSummary(invalid), /не подтверждены/);
  }
});
test('polling updates partial integration, preserves last success on Unknown/error, recovers and survives reopen', async () => {
  let value = task([17, 18], []), error = false, callback, snapshot;
  const methods = [];
  const make = () => createQueueController({ call: async method => {
    methods.push(method); assert.equal(method, 'status');
    if (error) throw new Error('owner read failed');
    return { capabilities: { dependencyObservation: 'wish-dependencies-v1' }, observedAt: value.block.observation.checkedAt, tasks: [value] };
  }, changed: state => { snapshot = state; }, openSession: () => assert.fail('no execution/navigation'),
  interval: fn => { callback = fn; return 1; }, cancelInterval: () => {} });
  let controller = make(); controller.select({ sessionID: 'own', location: { directory: 'D:/own' } }); await flush();
  const detach = controller.attach();
  value = task([17], [18]); callback(); await flush();
  assert.equal(blockSummary(controller.selected()), 'Ожидает №17');
  const lastGood = snapshot.dependencyChecks[19];
  value = task(null, null, 'Unknown', '2026-12-19T00:01:00Z'); callback(); await flush();
  assert.match(blockSummary(controller.selected()), /не подтверждено/);
  assert.equal(snapshot.dependencyChecks[19], lastGood);
  error = true; callback(); await flush();
  assert.equal(snapshot.error, 'owner read failed'); assert.equal(snapshot.dependencyChecks[19], lastGood);
  assert.equal(lastGood.observation.checkedAt, stamp);
  error = false; value = task([], [17, 18], 'Ready', '2026-12-19T00:02:00Z'); callback(); await flush();
  assert.match(blockSummary(controller.selected()), /проверяется допуск/);
  assert.equal(snapshot.error, ''); assert.equal(snapshot.dependencyChecks[19].observation.checkedAt, value.block.observation.checkedAt);
  detach(); controller.dispose();
  controller = make(); controller.select({ sessionID: 'own', location: { directory: 'D:/own' } }); await flush();
  assert.match(blockSummary(controller.selected()), /проверяется допуск/);
  assert.deepEqual(controller.selected().block.dependsOn, [17, 18]);
  assert(methods.every(method => method === 'status')); controller.dispose();
});
