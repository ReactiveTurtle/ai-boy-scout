import assert from 'node:assert/strict';
import { test } from 'node:test';
import { compactText, dependencyChain, createQueueController } from '../src/tui-controller.mjs';

const task = (id, pending = [], integrated = []) => ({ id, status: 'blocked', block: {
  reason: 'Original handoff must remain intact.\n' + 'Long reason. '.repeat(100),
  kind: 'wish-dependency', dependsOn: [...pending, ...integrated],
  observation: { state: pending.length ? 'Pending' : 'Ready', pendingIds: pending, integratedIds: integrated, checkedAt: '2026-12-27T12:00:00Z' },
} });
const graph = tasks => new Map(tasks.map(item => [item.id, item]));
const chain = (item, tasks) => dependencyChain(item, graph(tasks), 'wish-dependencies-v1');

test('40 visible characters plus ellipsis, normalized whitespace, no split Unicode graphemes', () => {
  for (const letter of ['я', 'x', '👩🏽‍💻', 'е\u0301']) {
    assert.equal(compactText(letter.repeat(39)), letter.repeat(39));
    assert.equal(compactText(letter.repeat(40)), letter.repeat(40));
    assert.equal(compactText(letter.repeat(41)), `${letter.repeat(40)}…`);
  }
  assert.equal(compactText(' \r\n Полная\tпричина \n блокировки  '), 'Полная причина блокировки');
  assert.equal(compactText(null), '');
});
test('transitive pending-only chains preserve records, branches and shared leaves', () => {
  const tasks = [task(39, [38]), task(38, [27]), task(27, [22], [21]), { id: 22, status: 'active' },
    task(32, [30, 31]), task(30, [27, 28]), task(28, [22]), task(31, [16]), { id: 16, status: 'waiting' }];
  const original = JSON.stringify(tasks);
  assert.equal(chain(tasks[0], tasks), '№39 → №38 → №27 → №22');
  assert.equal(chain(tasks[4], tasks), '№32 → [№30 → [№27 → №22; №28 → №22]; №31 → №16]');
  assert.equal(JSON.stringify(tasks), original);
});
test('missing, Unknown, invalid, Ready, resource and terminal nodes never invent edges', () => {
  const parent = task(39, [38]), child = task(38, [27]);
  assert.equal(chain(parent, [parent]), '№39 → №38 → ?');
  child.block.observation.state = 'Unknown';
  assert.equal(chain(parent, [parent, child]), '№39 → №38 → ?');
  assert.equal(chain(child, [parent, child]), '');
  child.block.observation.state = 'Pending'; child.block.observation.pendingIds = [1000];
  assert.equal(chain(parent, [parent, child]), '№39 → №38 → ?');
  assert.equal(chain(parent, [parent, task(38, [], [27])]), '№39 → №38');
  assert.equal(chain(parent, [parent, { id: 38, status: 'blocked', block: { kind: 'build-test.lock' } }]), '№39 → №38');
  assert.equal(chain(parent, [parent, { ...task(38, [27]), status: 'done' }]), '№39 → №38');
  assert.equal(dependencyChain(parent, graph([parent]), undefined), '');
});
test('cycles, deep paths and wide branching have explicit bounded endings', () => {
  const cyclic = [task(2, [1]), task(1, [2])];
  assert.equal(chain(cyclic[0], cyclic), '№2 → №1 → №2 ↻');
  const deep = Array.from({ length: 100 }, (_, id) => task(id, [id + 1]));
  assert(chain(deep[0], deep).endsWith('→ …'));
  const wide = [task(0, Array.from({ length: 1000 }, (_, i) => i + 1))];
  const text = chain(wide[0], wide);
  assert(text.endsWith('; …]'));
  assert(text.length < 1000);
  assert(compactText(text).endsWith('…'));
});
test('chain spans progressively loaded pages and hidden filter rows; selection survives refresh failure and recovery', async t => {
  const tasks = [task(39, [38]), task(38, [27]), task(27, [22]), { id: 22, status: 'active' }];
  let release, fail = false;
  const held = new Promise(resolve => { release = resolve; });
  const controller = createQueueController({ call: async (method, input) => {
    assert.equal(method, 'status');
    if (fail) throw new Error('offline');
    if (input.offset === 2) await held;
    return { tasks: tasks.slice(input.offset, input.offset + 2), total: 4, nextOffset: input.offset ? null : 2,
      observedAt: new Date().toISOString(), capabilities: { dependencyObservation: 'wish-dependencies-v1' } };
  }, changed: () => {}, openSession: () => assert.fail() });
  t.after(() => controller.dispose());
  const displayed = id => chain(controller.snapshot().data.tasks.find(item => item.id === id), controller.snapshot().data.tasks);
  controller.select({ sessionID: 'own', location: { directory: 'D:/own' } });
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(displayed(39), '№39 → №38 → №27 → ?');
  controller.choose(controller.rows().findIndex(item => item.id === 39));
  release(); await new Promise(resolve => setImmediate(resolve));
  assert.equal(displayed(39), '№39 → №38 → №27 → №22');
  assert.equal(controller.selected().id, 39);
  controller.filter('blocked');
  assert(!controller.rows().some(item => item.id === 22));
  assert.equal(displayed(39), '№39 → №38 → №27 → №22');
  fail = true; await controller.refresh();
  assert.equal(controller.snapshot().error, 'offline');
  assert.equal(displayed(39), '№39 → №38 → №27 → №22');
  fail = false; tasks[2] = task(27, [], [22]); await controller.refresh();
  assert.equal(displayed(39), '№39 → №38 → №27');
  assert.equal(controller.snapshot().error, '');
});
