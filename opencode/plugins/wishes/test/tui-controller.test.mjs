import assert from 'node:assert/strict';
import { test } from 'node:test';
import { createQueueController } from '../src/tui-controller.mjs';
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
