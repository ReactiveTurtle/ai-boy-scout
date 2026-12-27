import assert from 'node:assert/strict';
import { test } from 'node:test';
import { createQueueController } from '../src/tui-controller.mjs';
const flush = () => new Promise(resolve => setImmediate(resolve));
const scope = directory => ({ sessionID: 'own', location: { directory } });
test('Done history loads serially, publishes incrementally, preserves selection and owner detail offset', async t => {
  let release, fail = false, calls = [], active = 0, max = 0;
  let tasks = Array.from({ length: 42 }, (_, i) => ({ id: 42 - i, status: i < 20 ? 'waiting' : 'done', session: `native${42 - i}` }));
  const held = new Promise(resolve => { release = resolve; });
  const controller = createQueueController({ call: async (method, input) => {
    calls.push([method, input.offset]);
    if (method === 'detail') return { sessionID: `native${input.taskId}`, state: 'idle' };
    active++; max = Math.max(max, active);
    try {
      if (input.offset === 20) { await held; if (fail) throw new Error('history offline'); }
      return { tasks: tasks.slice(input.offset, input.offset + 20), total: tasks.length,
        nextOffset: input.offset + 20 < tasks.length ? input.offset + 20 : null, observedAt: new Date().toISOString() };
    } finally { active--; }
  }, changed: () => {}, openSession: () => {} });
  t.after(() => controller.dispose());
  controller.select(scope('D:/own')); await flush();
  assert.equal(controller.rows().length, 20, 'ready first page is usable before history');
  assert.equal(controller.snapshot().loading, true);
  controller.choose(3); const selected = controller.selected().id;
  release(); await flush();
  assert.equal(controller.rows().length, 42);
  assert.equal(controller.selected().id, selected);
  assert.equal(max, 1, 'one owner page in flight');
  assert.deepEqual(calls, [['status', 0], ['status', 20], ['status', 40]]);
  controller.choose(controller.rows().findIndex(task => task.id === 1));
  await controller.open(); assert.deepEqual(calls.at(-1), ['detail', 40]);
  controller.choose(controller.rows().findIndex(task => task.id === selected));
  tasks = tasks.map(task => task.id === selected ? { ...task, status: 'done' } : task);
  await controller.refresh();
  assert.equal(controller.selected().id, selected);
  assert.equal(controller.selected().status, 'done');
   assert.equal(controller.group(controller.selected()), 5);
  assert(controller.rows().findIndex(task => task.status === 'done') > 0);
  const stamp = controller.snapshot().data.observedAt;
  fail = true; await controller.refresh();
  assert.equal(controller.rows().length, 42, 'failed older page retains last-good history');
  assert.equal(controller.selected().id, selected);
  assert.equal(controller.snapshot().error, 'history offline');
  assert.equal(controller.snapshot().loading, false);
  assert(stamp);
  fail = false; await controller.refresh();
  assert.equal(controller.snapshot().error, '');
  assert.equal(controller.selected().id, selected);
});
test('history read is cancelled on location change and late old pages cannot append', async t => {
  let release, signal;
  const held = new Promise(resolve => { release = resolve; });
  const controller = createQueueController({ call: async (_, input, options) => {
    if (input.directory === 'D:/old' && input.offset) { signal = options.signal; return held; }
    return { tasks: [{ id: input.directory === 'D:/old' ? 2 : 9, status: 'done' }], total: input.directory === 'D:/old' ? 2 : 1,
      nextOffset: input.directory === 'D:/old' ? 1 : null, observedAt: new Date().toISOString() };
  }, changed: () => {}, openSession: () => {} });
  t.after(() => controller.dispose());
  controller.select(scope('D:/old')); await flush();
  controller.select(scope('D:/new')); await flush();
  assert(signal.aborted); release({ tasks: [{ id: 1, status: 'done' }], total: 2, nextOffset: null }); await flush();
  assert.deepEqual(controller.rows().map(task => task.id), [9]);
});
test('non-progressing owner pagination fails locally rather than looping or hiding last-good rows', async t => {
  let malformed = false, calls = 0;
  const controller = createQueueController({ call: async () => {
    calls++;
    return { tasks: [{ id: 18, status: 'done' }], total: 1, nextOffset: malformed ? 0 : null, observedAt: new Date().toISOString() };
  }, changed: () => {}, openSession: () => {} });
  t.after(() => controller.dispose());
  controller.select(scope('D:/own')); await flush();
  malformed = true; await controller.refresh();
  assert.equal(calls, 2);
  assert.equal(controller.selected().id, 18);
  assert.match(controller.snapshot().error, /Неверная страница/);
  assert.equal(controller.snapshot().loading, false);
});
