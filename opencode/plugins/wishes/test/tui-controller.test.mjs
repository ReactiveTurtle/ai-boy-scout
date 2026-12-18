import assert from 'node:assert/strict';
import { test } from 'node:test';
import { createQueueController, taskStatus } from '../src/tui-controller.mjs';
const scope = id => ({ sessionID: id, location: { directory: `D:/${id}` } });
const view = tasks => ({ observedAt: '2026-12-17T00:00:00Z', tasks, total: tasks.length, nextOffset: null });
const flush = () => new Promise(resolve => setImmediate(resolve));
test('last-good survives read failure; retry is read-only and hidden views stop polling', async () => {
  const tasks = [{ id: 9, status: 'waiting', session: 'native9' }];
  let state, fail = false, callback, cancelled = 0, calls = 0;
  const controller = createQueueController({ call: async method => {
    assert.equal(method, 'status'); calls++; if (fail) throw new Error('offline'); return view(tasks);
  }, changed: value => { state = value; }, openSession: () => assert.fail('must not auto-open'),
  interval: fn => { callback = fn; return 1; }, cancelInterval: () => cancelled++ });
  controller.select(scope('a')); await flush(); assert.equal(state.data.tasks[0].id, 9);
  const stamp = state.data.observedAt, detach = controller.attach();
  fail = true; await controller.refresh(); assert.equal(state.data.observedAt, stamp); assert.equal(state.error, 'offline');
  fail = false; await controller.refresh(); assert.equal(state.error, '');
  const other = controller.attach(); detach(); assert.equal(cancelled, 0); other(); assert.equal(cancelled, 1);
  assert.equal(calls, 3); controller.dispose();
});
test('ready queue is published before native preview; only explicit Open navigates', async () => {
  const tasks = [{ id: 9, status: 'waiting', session: 'native9' }];
  let state, release, opened = [];
  const held = new Promise(resolve => { release = resolve; });
  const controller = createQueueController({ call: async method => method === 'status' ? view(tasks) : held,
    changed: value => { state = value; }, openSession: id => opened.push(id), interval: () => 1, cancelInterval: () => {} });
  const detach = controller.attach(true); controller.select(scope('a')); await flush();
  assert.equal(state.data.tasks.length, 1); assert.equal(state.details[9].loading, true); assert.deepEqual(opened, []);
  release({ sessionID: 'native9', state: 'idle', forms: [], permissions: [], lastMessage: 'Как продолжить?' });
  await flush(); assert.equal(state.details[9].value.lastMessage, 'Как продолжить?'); assert.deepEqual(opened, []);
  await controller.open(); assert.deepEqual(opened, ['native9']); detach(); controller.dispose();
});
test('late response cannot overwrite a different session and disposal cancels requests', async () => {
  let state, release, signal;
  const held = new Promise(resolve => { release = resolve; });
  const controller = createQueueController({ call: async (method, input, options) => {
    if (input.directory === 'D:/a') { signal = options.signal; return held; }
    return view([{ id: 12, status: 'active' }]);
  }, changed: value => { state = value; }, openSession: () => assert.fail(), interval: () => 1, cancelInterval: () => {} });
  controller.select(scope('a')); controller.select(scope('b')); await flush();
  assert(signal.aborted); release(view([{ id: 9, status: 'waiting' }])); await flush();
  assert.equal(state.data.tasks[0].id, 12); assert.equal(state.scope.sessionID, 'b');
  controller.dispose();
});
test('one queue exposes rows beyond compact limits, every status and historical pages without navigation writes', async () => {
  const tasks = Array.from({ length: 20 }, (_, i) => ({ id: 24 - i, status: i < 6 ? 'active' : i < 12 ? 'waiting' : 'done' }));
  const history = [{ id: 4, status: 'review' }, { id: 3, status: 'deferred' }, { id: 2, status: 'cancelled' }, { id: 1, status: 'blocked' }];
  let state;
  const controller = createQueueController({ call: async (method, input) => {
    assert.equal(method, 'status');
    return { ...view(input.offset ? history : tasks), total: 24, nextOffset: input.offset ? null : 20 };
  }, changed: value => { state = value; }, openSession: () => assert.fail('Selection must not navigate') });
  controller.select(scope('a')); await flush();
  assert.equal(controller.rows().length, 12);
  controller.choose(11); assert.equal(controller.selected().id, 13);
  controller.filter('waiting'); assert.equal(controller.rows().length, 6);
  controller.filter('all'); assert.equal(controller.rows().length, 20);
  controller.page(1); await flush(); assert.equal(state.offset, 20);
  for (const status of ['review', 'deferred', 'cancelled', 'blocked']) {
    controller.filter(status); assert.equal(controller.rows().length, 1);
    assert.equal(controller.selected().status, status);
  }
  controller.filter('all'); controller.page(-1); await flush(); assert.equal(state.offset, 0);
  assert.equal(taskStatus.active, 'Назначено'); assert.equal(taskStatus.waiting, 'Ожидает ответа');
  controller.dispose();
});
test('refresh preserves selected task identity when new tasks arrive', async () => {
  let tasks = [{ id: 9, status: 'waiting' }, { id: 8, status: 'active' }];
  const controller = createQueueController({ call: async () => view(tasks), changed: () => {}, openSession: () => assert.fail() });
  controller.select(scope('a')); await flush(); controller.choose(1);
  tasks = [{ id: 10, status: 'new' }, ...tasks]; await controller.refresh();
  assert.equal(controller.selected().id, 8); controller.dispose();
});
test('refresh cannot silently replace disappeared selected details with another task', async () => {
  let tasks = [{ id: 9, status: 'waiting' }, { id: 8, status: 'active' }];
  const controller = createQueueController({ call: async () => view(tasks), changed: () => {}, openSession: () => assert.fail() });
  controller.select(scope('a')); await flush();
  tasks = [tasks[1]]; await controller.refresh();
  assert.equal(controller.selected(), undefined);
  controller.move(1); assert.equal(controller.selected().id, 8);
  controller.dispose();
});
