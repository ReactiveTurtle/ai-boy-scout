import assert from 'node:assert/strict';
import { test } from 'node:test';
import { lastAnswerTime, compareAnswers } from '../src/answer-time.mjs';
import { orderBlocked, createQueueController } from '../src/tui-controller.mjs';
import { makeOwner } from '../src/owner.mjs';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';

const now = Date.parse('2026-12-24T12:00:00Z');
const iso = value => new Date(value).toISOString();
const text = time => ({ type: 'assistant', time: { completed: time }, content: [{ type: 'text', text: 'Reply' }] });
test('only completed text answers count; missing, in-flight, invalid and tool activity are not fake dates', () => {
  assert.equal(lastAnswerTime([{ type: 'assistant', time: { completed: now }, content: [{ type: 'tool' }] }, text(now - 1000)], now), iso(now - 1000));
  for (const value of [undefined, null, 0, '123', now + 1, NaN]) assert.equal(lastAnswerTime([text(value), text(now - 1000)], now), null);
  assert.equal(lastAnswerTime([], now), null);
  assert.throws(() => lastAnswerTime(Array(11).fill(text(now)), now), /окно/);
});

const tasks = [1, 2, 3, 4].map(id => ({ id, session: `ses_${id}`, status: 'blocked' }));
const answers = times => Object.fromEntries(times.map((time, index) => [index + 1, {
  sessionID: `ses_${index + 1}`, value: { lastAnswerAt: time == null ? null : iso(time), observedAt: iso(now) }, error: '',
}]));
test('oldest first, stable ID ties, unknown last, stale/error/foreign evidence not current', () => {
  assert.equal(compareAnswers({ id: 2 }, { id: 1 }, {}, now), -1);
  const entries = answers([now - 1000, now - 2000, now - 2000, null]);
  const order = () => [...tasks].sort((a, b) => compareAnswers(a, b, entries, now)).map(task => task.id);
  assert.deepEqual(order(), [3, 2, 1, 4]);
  entries[3].error = 'offline'; assert.deepEqual(order(), [2, 1, 4, 3]);
  entries[2].sessionID = 'ses_other'; assert.deepEqual(order(), [1, 4, 3, 2]);
  entries[1].value.observedAt = iso(now - 30001); assert.deepEqual(order(), [4, 3, 2, 1]);
});
test('topological blocked priority overrides answer time without changing other available rows', () => {
  const rows = tasks.slice(0, 3).map(task => ({ ...task }));
  rows[0].block = { kind: 'wish-dependency', dependsOn: [3], observation: { state: 'Pending', checkedAt: iso(now), pendingIds: [3], integratedIds: [] } };
  const entries = answers([now - 3000, now - 2000, now - 1000]);
  assert.deepEqual(orderBlocked(rows.sort((a, b) => compareAnswers(a, b, entries, now))).map(task => task.id), [2, 3, 1]);
});

const settle = () => new Promise(resolve => setImmediate(resolve));
test('incremental answer reads keep category and selection across updates; failures retain historical evidence', async () => {
  let times = answers([now - 1000, now - 2000, null]);
  let fail = false, active = 0, maximum = 0;
  const controller = createQueueController({ now: () => now, interval: () => 1, cancelInterval() {}, changed() {}, openSession() {},
    call: async (method, input) => {
      if (method === 'status') return { tasks: tasks.slice(0, 3).map((task, i) => ({ ...task, status: i === 2 ? 'blocked' : 'waiting' })), total: 3, observedAt: iso(now) };
      assert.equal(method, 'answerTime'); active++; maximum = Math.max(maximum, active); await settle(); active--;
      if (fail) throw new Error('offline');
      return times[input.taskId].value ? { sessionID: `ses_${input.taskId}`, ...times[input.taskId].value } : null;
    } });
  controller.select({ sessionID: 'ses_current', location: { directory: 'D:/owned' } });
  await settle(); const detach = controller.attach('summary');
  try {
    for (let i = 0; i < 10; i++) await settle();
    assert.deepEqual(controller.rows().map(task => task.id), [2, 1, 3]);
    controller.choose(0); assert.equal(controller.selected().id, 2);
    times = answers([now - 3000, now - 2000, now - 4000]);
    await controller.refresh(); for (let i = 0; i < 10; i++) await settle();
    assert.deepEqual(controller.rows().map(task => task.id), [1, 2, 3]);
    assert.equal(controller.selected().id, 2); assert(maximum <= 2);
    fail = true; await controller.refresh(); for (let i = 0; i < 10; i++) await settle();
    assert.equal(controller.snapshot().answers[2].value.lastAnswerAt, iso(now - 2000));
    assert.match(controller.snapshot().answers[2].error, /offline/);
    assert.equal(controller.selected().id, 2);
  } finally { detach(); controller.dispose(); }
});

test('answer endpoint checks owner location and uses one bounded window without cursors or writes', async () => {
  const root = fileURLToPath(new URL('../../../../', import.meta.url)).replace(/[\\/]$/, '');
  const paths = [];
  const completed = Date.now() - 1000;
  const owner = makeOwner(root, async (file, args) => {
    if (file === 'git') return join(root, '.git');
    if (file === 'pwsh') return JSON.stringify({ contract: 'wish-queue-status-v1', tasks: [{ id: 40, session: 'ses_owned' }] });
    assert.equal(file, 'opencode'); assert.deepEqual(args.slice(0, 2), ['api', 'get']); paths.push(args[2]);
    return JSON.stringify(args[2].includes('/message?') ? { data: [text(completed)] } : { data: { location: { directory: root } } });
  });
  try {
    const result = await owner.answerTime({ directory: root, taskId: 40 });
    assert.equal(result.lastAnswerAt, iso(completed));
    assert.deepEqual(paths, ['/api/session/ses_owned', '/api/session/ses_owned/message?limit=10&order=desc&type=assistant']);
    await owner.answerTime({ directory: root, taskId: 40 }); assert.equal(paths.length, 2);
    await assert.rejects(owner.answerTime({ directory: root, taskId: 99 }), /нет сохранённой/);
  } finally { owner.close(); }
});

test('answer requests across location leases share two-reader budget', { timeout: 5000 }, async () => {
  const { acquireOwner } = await import('../src/owner.mjs');
  const root = fileURLToPath(new URL('../../../../', import.meta.url)).replace(/[\\/]$/, '');
  let release, ready, active = 0, maximum = 0;
  const hold = new Promise(resolve => { release = resolve; });
  const started = new Promise(resolve => { ready = resolve; });
  const run = async (file, args, { signal }) => {
    if (file === 'git') return join(root, '.git');
    if (file === 'pwsh') return JSON.stringify({ contract: 'wish-queue-status-v1', tasks: tasks.slice(0, 3) });
    assert(!signal.aborted); active++; maximum = Math.max(maximum, active); if (active === 2) ready(); await hold; active--;
    return JSON.stringify(args[2].includes('/message?') ? { data: [] } : { data: { location: { directory: root } } });
  };
  const first = acquireOwner(root, run), second = acquireOwner(root, run);
  const calls = tasks.slice(0, 3).map((task, index) => (index % 2 ? first : second).owner.answerTime({ directory: root, taskId: task.id }));
  try {
    await started;
    assert.equal(maximum, 2); release(); await Promise.all(calls); assert.equal(maximum, 2);
    first.release(); assert.equal((await second.owner.answerTime({ directory: root, taskId: 1 })).lastAnswerAt, null);
  } finally { release(); await Promise.allSettled(calls); first.release(); second.release(); }
});

test('scope change discards delayed answer metadata from previous session', async () => {
  let release;
  const hold = new Promise(resolve => { release = resolve; });
  const controller = createQueueController({ now: () => now, interval: () => 1, cancelInterval() {}, changed() {}, openSession() {},
    call: async (method, input) => {
      if (method === 'status') return { tasks: [{ id: 1, status: 'waiting', session: input.directory }], total: 1, observedAt: iso(now) };
      if (input.directory === 'D:/old') await hold;
      return { sessionID: input.directory, observedAt: iso(now), lastAnswerAt: iso(now - 1000) };
    } });
  const detach = controller.attach('summary');
  try {
    controller.select({ sessionID: 'old', location: { directory: 'D:/old' } }); await settle();
    controller.select({ sessionID: 'new', location: { directory: 'D:/new' } });
    for (let i = 0; i < 5; i++) await settle(); release();
    for (let i = 0; i < 5; i++) await settle();
    assert.equal(controller.snapshot().answers[1].sessionID, 'D:/new');
  } finally { release(); detach(); controller.dispose(); }
});
