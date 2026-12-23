import assert from 'node:assert/strict';
import { test } from 'node:test';
import { createQueueController, taskStatus, taskGroup } from '../src/tui-controller.mjs';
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
  controller.choose(controller.rows().findIndex(task => task.id === 13)); assert.equal(controller.selected().id, 13);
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
test('presentation groups require fresh native proof and do not infer running from assignment or resource wait', () => {
  const now = Date.parse('2026-12-19T00:00:00Z');
  const proof = { value: { state: 'running', observedAt: new Date(now).toISOString(), forms: [], permissions: [] } };
  assert.equal(taskGroup({ status: 'active' }, proof, now), 0);
  assert.equal(taskGroup({ status: 'waiting' }, proof, now), 1);
  assert.equal(taskGroup({ status: 'blocked' }, proof, now), 2);
  for (const status of ['new', 'deferred', 'cancelled', 'done', 'review']) assert.equal(taskGroup({ status }, proof, now), 3);
  for (const detail of [undefined, { ...proof, error: 'offline' }, { value: { ...proof.value, state: 'idle' } },
    { value: { ...proof.value, observedAt: 'invalid' } }, { value: { ...proof.value, observedAt: new Date(now - 30001).toISOString() } }])
    assert.equal(taskGroup({ status: 'active' }, detail, now), 3);
  assert.equal(taskGroup({ status: 'active' }, proof, now, 'queue failed'), 3);
  assert.equal(taskGroup({ status: 'active' }, { value: { ...proof.value, forms: [{}] } }, now), 1);
  assert.equal(taskGroup({ status: 'active' }, { value: { ...proof.value, permissions: [{}] } }, now), 1);
});
test('mixed groups and native transitions retain selected identity; failed/stale reads never confirm execution', async t => {
  let time = Date.parse('2026-12-19T00:00:00Z'), failStatus = false, failDetail = false, running = true;
  t.mock.timers.enable({ apis: ['Date'], now: time });
  const advance = () => { time += 31000; t.mock.timers.setTime(time); };
  let tasks = [{ id: 8, status: 'new' }, { id: 7, status: 'blocked' }, { id: 6, status: 'active', session: 'native6' },
    { id: 5, status: 'waiting' }, { id: 4, status: 'blocked' }, { id: 3, status: 'waiting' }, { id: 2, status: 'done' }];
  const original = JSON.stringify(tasks);
  const controller = createQueueController({ call: async method => {
    if (method === 'status') { if (failStatus) throw new Error('queue offline'); return view(tasks); }
    if (failDetail) throw new Error('native offline');
    return { sessionID: 'native6', state: running ? 'running' : 'idle', observedAt: new Date(time).toISOString(), forms: [], permissions: [] };
  }, changed: () => {}, openSession: () => assert.fail('grouping must not navigate'), now: () => time });
  t.after(() => controller.dispose());
  controller.select(scope('a')); await flush();
  assert.deepEqual(controller.rows().map(task => task.id), [5, 3, 7, 4, 8, 6]);
  controller.choose(1); assert.equal(controller.selected().id, 3);
  const detach = controller.attach('summary'); await flush();
  assert.deepEqual(controller.rows().map(task => task.id), [6, 5, 3, 7, 4, 8]);
  assert.equal(controller.selected().id, 3);
  // Source registration order can change without reshuffling equivalent rows.
  tasks = [...tasks].reverse(); await controller.refresh();
  assert.deepEqual(controller.rows().map(task => task.id), [6, 5, 3, 7, 4, 8]);
  controller.choose(0); assert.equal(controller.selected().id, 6);
  advance(); running = false; await controller.refresh(); await flush();
  assert.equal(controller.group(controller.selected()), 3); assert.equal(controller.selected().id, 6);
  advance(); running = true; await controller.refresh(); await flush();
  assert.equal(controller.group(controller.selected()), 0);
  failStatus = true; await controller.refresh();
  assert.equal(controller.group(controller.selected()), 3); assert.equal(controller.selected().id, 6);
  failStatus = false; failDetail = true; advance(); await controller.refresh(); await flush();
  assert.equal(controller.snapshot().details[6].error, 'native offline');
  assert.equal(controller.group(controller.selected()), 3);
  failDetail = false; advance(); await controller.refresh(); await flush();
  assert.equal(controller.group(controller.selected()), 0);
  detach(); controller.filter('all'); assert.equal(controller.rows().length, 7);
  assert.equal(JSON.stringify([...tasks].reverse()), original, 'source tasks are never sorted/mutated in place');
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
