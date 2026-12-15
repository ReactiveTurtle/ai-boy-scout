import { test } from 'node:test';
import assert from 'node:assert/strict';
import { importSmWeb } from './sm-source.mjs';
const { ComponentCommands, validateComponentIntents } = await importSmWeb('component-commands.mjs');

const id = '11111111-1111-4111-8111-111111111111';
function fixture(intent = {}) {
  const calls = [], stored = [];
  const w = {
    address: 'project/worktree', endpoint: '/launch', directory: 'worktree', intent,
    state: { independentComponents: true, directory: 'worktree', profileVersion: 'v1', bindingRevision: 1,
      services: ['Api', 'Web'].map(name => ({ name, canStart: true, canStop: true, instanceId: id })) },
    current(address) { return address === this.address; }, requestUpdate() {},
    save() { stored.push(structuredClone(this.intent)); return true; }, async load() { return true; },
    async request(path, options) {
      calls.push({ path, options });
      if (!options && path.startsWith('/launch?')) return structuredClone(this.state);
      return this.response?.(path, options);
    },
  };
  const commands = w.componentCommands = new ComponentCommands(w);
  return { w, commands, calls, stored, posts: () => calls.filter(call => call.options?.method === 'POST') };
}
const lost = () => { throw new Error('Connection lost'); };
const receipt = (operationId, component, state) => ({ operationId, component, state });

test('persist original UUID before POST; lost response/reload reconciles with GET only', async () => {
  const f = fixture();
  f.w.response = (_, options) => {
    assert.equal(f.stored.length, 1);
    assert.deepEqual(f.stored[0].componentCommands.Api.body, JSON.parse(options.body));
    return lost();
  };
  await f.commands.send('Api', 'start');
  assert.equal(f.posts().length, 1);
  const pending = f.commands.pending('Api'), commandId = pending.body.operationId;
  assert.ok(commandId); assert.equal(f.commands.can(f.w.state.services[0], 'start'), false);
  const restored = fixture(structuredClone(f.w.intent));
  restored.w.response = path => { assert.match(path, new RegExp(commandId)); return receipt(commandId, 'Api', 'Unknown'); };
  await restored.commands.reconcile();
  assert.equal(restored.posts().length, 0); assert.equal(restored.commands.pending('Api'), undefined);
});

test('duplicate click is fenced locally and a different component remains usable', async () => {
  const f = fixture(); let release, entered;
  const posting = new Promise(resolve => { entered = resolve; });
  f.w.response = (_, options) => {
    if (JSON.parse(options.body).component === 'Web') return {};
    entered(); return new Promise(resolve => { release = resolve; });
  };
  const first = f.commands.send('Api', 'start'); await posting;
  await f.commands.send('Api', 'start'); await f.commands.send('Web', 'start');
  assert.equal(f.posts().length, 2); assert.equal(f.commands.busy.has('Api'), true);
  release({}); await first;
  assert.equal(f.commands.busy.size, 0);
});

test('404/malformed receipt preserves original intent; a known terminal Stop clears it', async () => {
  const pending = { Api: { kind: 'stop', body: { directory: 'worktree', component: 'Api', expectedInstanceId: id } } };
  const f = fixture({ componentCommands: pending });
  f.w.response = () => { throw Object.assign(new Error('not found'), { status: 404 }); };
  await f.commands.reconcile(); assert.ok(f.commands.pending('Api'));
  f.w.response = () => receipt(id, 'Other', 'Completed');
  await f.commands.reconcile(); assert.ok(f.commands.pending('Api'));
  f.w.response = () => receipt(id, 'Api', 'Closing');
  await f.commands.reconcile(); assert.ok(f.commands.pending('Api'));
  f.w.response = () => receipt(id, 'Api', 'Completed');
  await f.commands.reconcile(); assert.equal(f.commands.pending('Api'), undefined);
  assert.equal(f.posts().length, 0);
});

test('storage failure or changed prerequisites sends no command', async () => {
  const f = fixture(); f.w.save = () => false;
  await f.commands.send('Api', 'start'); assert.equal(f.posts().length, 0); assert.equal(f.commands.pending('Api'), undefined);
  f.w.save = () => true;
  const request = f.w.request.bind(f.w);
  f.w.request = async (path, options) => { const state = await request(path, options); if (!options) state.profileVersion = 'changed'; return state; };
  await f.commands.send('Api', 'start'); assert.equal(f.posts().length, 0);
});

test('late response after scope change, including A→B→A, cannot clear a new intent', async () => {
  const f = fixture(); let release, entered;
  const posting = new Promise(resolve => { entered = resolve; });
  f.w.response = () => { entered(); return new Promise(resolve => { release = resolve; }); };
  const first = f.commands.send('Api', 'start'); await posting;
  const previous = f.w.intent;
  f.w.intent = { componentCommands: { Api: { kind: 'start', body: { operationId: id } } } };
  f.w.componentCommands = new ComponentCommands(f.w);
  release({}); await first;
  assert.equal(f.w.intent.componentCommands.Api.body.operationId, id);
  assert.ok(previous.componentCommands.Api);
});

test('saved component commands validate exact directory, component and UUID', () => {
  const valid = { Api: { kind: 'start', body: { directory: 'worktree', component: 'Api', operationId: id, expectedProfileVersion: 'v1', expectedBindingRevision: 1 } } };
  assert.doesNotThrow(() => validateComponentIntents(valid, 'worktree'));
  assert.throws(() => validateComponentIntents(valid, 'different'));
  assert.throws(() => validateComponentIntents({ Other: valid.Api }, 'worktree'));
  assert.throws(() => validateComponentIntents({ Api: { ...valid.Api, body: { ...valid.Api.body, operationId: 'bad' } } }, 'worktree'));
});
