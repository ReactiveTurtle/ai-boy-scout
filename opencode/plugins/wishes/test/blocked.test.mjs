import assert from 'node:assert/strict';
import { test } from 'node:test';
import { blockSummary, createQueueController, taskStatus } from '../src/tui-controller.mjs';
const flush = () => new Promise(resolve => setImmediate(resolve));
test('dependency and resource waits differ; unknown never looks unlocked or FIFO zero', () => {
  const dependency = { block: { kind: 'wish-dependency', dependsOn: [9, 10], observation: { state: 'Pending', checkedAt: '2026-12-19T00:00:00Z', pendingIds: [9, 10], integratedIds: [] } } };
  assert.equal(blockSummary(dependency), 'Ожидает №9, №10');
  const resource = { block: { kind: 'build-test.lock', observation: { state: 'Queued', position: 2, queuedCount: 3 } } };
  assert.equal(blockSummary(resource), 'Очередь сборок: 2 из 3');
  resource.block.kind = 'todograph-update.lock';
  assert.equal(blockSummary(resource), 'Очередь обновления: 2 из 3');
  resource.block.observation.state = 'Acquired';
  assert.match(blockSummary(resource), /ожидает слот/);
  resource.block.observation = { state: 'Unknown', position: 0, queuedCount: 0 };
  assert.equal(blockSummary(resource), 'Состояние блокировки не подтверждено');
  resource.block.observation = { state: 'Queued', position: 0, queuedCount: 0 };
  assert.match(blockSummary(resource), /позиция не подтверждена/);
  assert.notEqual(taskStatus.blocked, taskStatus.waiting);
});
test('blocked/deferred are discoverable in current; cancelled has explicit filter; no automatic native writes', async () => {
  const tasks = ['blocked', 'deferred', 'cancelled', 'waiting'].map((status, id) => ({ id, status }));
  let state; const methods = [];
  const controller = createQueueController({ call: async method => { methods.push(method); return { tasks }; },
    changed: value => { state = value; }, openSession: () => assert.fail('must not navigate automatically'), interval: () => 1, cancelInterval: () => {} });
  controller.select({ sessionID: 'own', location: { directory: 'D:/owned' } }); await flush();
  controller.filter('current');
  assert.deepEqual(controller.rows().map(task => task.status), ['waiting', 'blocked', 'deferred']);
  controller.filter('blocked'); assert.deepEqual(controller.rows().map(task => task.status), ['blocked']);
  controller.filter('cancelled'); assert.deepEqual(controller.rows().map(task => task.status), ['cancelled']);
  assert.deepEqual(methods, ['status']); assert(state.data); controller.dispose();
});
