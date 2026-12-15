import test from 'node:test';
import assert from 'node:assert/strict';
import { importSmWeb } from './sm-source.mjs';
const { LaunchIntentSync } = await importSmWeb('intent-sync.mjs');
const { ComponentCommands, validateComponentIntents } = await importSmWeb('component-commands.mjs');

const id = '11111111-1111-4111-8111-111111111111';
function peers(t) {
  const originalWindow = globalThis.window, originalStorage = globalThis.localStorage;
  globalThis.window = new EventTarget();
  const storage = new Map(), posts = [];
  globalThis.localStorage = { getItem: key => storage.get(key) ?? null, setItem: (key, value) => storage.set(key, value) };
  const views = [0, 1].map(() => {
    const w = { projectId: 'p', directory: 'worktree', address: 'p/worktree', endpoint: '/launch', intent: { selected: ['Api'] },
      state: { independentComponents: true, directory: 'worktree', profileVersion: 'v1', bindingRevision: 1,
        services: ['Api', 'Web'].map(name => ({ name, canStart: true, canStop: true, instanceId: id })) },
      current: address => address === 'p/worktree', requestUpdate() {}, async load() {},
      async request(path, options) {
        if (!options) return this.fresh ? this.fresh() : structuredClone(this.state);
        posts.push({ path, body: JSON.parse(options.body) });
        return this.post?.(path, JSON.parse(options.body));
      },
      save() { return this.sync.save(); },
    };
    w.sync = new LaunchIntentSync(w); w.sync.connect(); w.componentCommands = new ComponentCommands(w); return w;
  });
  t.after(() => { views.forEach(w => w.sync.disconnect()); globalThis.window = originalWindow; globalThis.localStorage = originalStorage; });
  return { a: views[0], b: views[1], storage, posts };
}
test('two actual consumers share the original intent key without losing selection or sibling commands', t => {
  const { a, b, storage } = peers(t), original = b.intent;
  a.intent.componentCommands = { Api: { kind: 'start', body: { directory: 'worktree', component: 'Api', operationId: id, expectedProfileVersion: 'v1', expectedBindingRevision: 1 } } };
  assert(a.save()); assert.equal(b.intent, original); assert.equal(b.intent.componentCommands.Api.body.operationId, id);
  b.intent.componentCommands.Web = { kind: 'stop', body: { directory: 'worktree', component: 'Web', expectedInstanceId: id } };
  assert(b.save()); assert.deepEqual(Object.keys(a.intent.componentCommands), ['Api', 'Web']);
  assert.deepEqual(JSON.parse(storage.get(a.sync.key)).selected, ['Api']);
});
test('listeners detach; corrupt external data fails closed without repairing storage', t => {
  const { a, b, storage } = peers(t); b.sync.disconnect();
  a.intent.selected = ['Web']; a.save(); assert.deepEqual(b.intent.selected, ['Api']);
  b.intent = b.sync.restore(); assert.deepEqual(b.intent.selected, ['Web']); b.sync.connect();
  const event = new Event('storage'); Object.assign(event, { key: b.sync.key, newValue: 'broken' }); window.dispatchEvent(event);
  assert(b.intent.invalid); assert.match(b.commandError, /повреждён/); assert.doesNotThrow(() => JSON.parse(storage.get(a.sync.key)));
});
test('peer preflights cannot send a second UUID for the same component, but sibling stays usable', async t => {
  const { a, b, posts } = peers(t); let freshA, freshB, finishA;
  a.fresh = () => new Promise(resolve => { freshA = resolve; });
  b.fresh = () => new Promise(resolve => { freshB = resolve; });
  a.post = () => new Promise(resolve => { finishA = resolve; });
  const first = a.componentCommands.send('Api', 'start'), second = b.componentCommands.send('Api', 'start');
  freshA(structuredClone(a.state)); await new Promise(resolve => setImmediate(resolve));
  freshB(structuredClone(b.state)); await second;
  assert.equal(posts.length, 1); assert.equal(b.componentCommands.can(b.state.services[1], 'start'), true);
  b.fresh = null; await b.componentCommands.send('Web', 'start'); assert.equal(posts.length, 2);
  finishA({}); await first; assert.equal(a.componentCommands.busy.size, 0);
});
test('late acknowledgement cannot clear a newer peer intent', async t => {
  const { a, b } = peers(t); let finish;
  a.post = () => new Promise(resolve => { finish = resolve; });
  const running = a.componentCommands.send('Api', 'start'); await new Promise(resolve => setImmediate(resolve));
  b.intent.componentCommands.Api = { kind: 'start', body: { directory: 'worktree', component: 'Api', operationId: id, expectedProfileVersion: 'v1', expectedBindingRevision: 1 } };
  b.save(); finish({}); await running;
  assert.equal(a.intent.componentCommands.Api.body.operationId, id);
});
test('Stop persists the exact component and instance; lost acknowledgement restores without replay', async t => {
  const { a, b, posts } = peers(t);
  a.post = () => { throw new Error('lost acknowledgement'); };
  await a.componentCommands.send('Api', 'stop');
  assert.deepEqual(posts[0].body, { directory: 'worktree', component: 'Api', expectedInstanceId: id });
  assert.doesNotThrow(() => validateComponentIntents(b.sync.restore().componentCommands, 'worktree'));
  assert.equal(b.intent.componentCommands.Api.body.expectedInstanceId, id); assert.equal(posts.length, 1);
});
