import { test } from 'node:test';
import assert from 'node:assert/strict';
import { importSmWeb } from './sm-source.mjs';
const { ActionCommands, actionKey, validateActionIntents } = await importSmWeb('action-commands.mjs');
const { statusLabel } = await importSmWeb('state.mjs');

const id = '11111111-1111-4111-8111-111111111111', key = actionKey('Web', 'build-assets');
function fixture(intent = {}) {
  const calls = [], stored = [];
  const action = { id: 'build-assets', contract: 'v1', canRun: true };
  const w = {
    address: 'project/worktree', endpoint: '/launch', directory: 'worktree', intent,
    componentCommands: { pending() {}, busy: new Set() },
    state: { independentComponents: true, directory: 'worktree', profileVersion: 'p1', bindingRevision: 1, services: [{ name: 'Web', actions: [action] }] },
    current(address) { return address === this.address; }, requestUpdate() {},
    save() { stored.push(structuredClone(this.intent)); return true; }, async load() { return true; },
    async request(path, options) { calls.push({ path, options }); return !options && path.startsWith('/launch?') ? structuredClone(this.state) : this.response?.(path, options); },
  };
  const commands = w.actionCommands = new ActionCommands(w);
  return { w, commands, calls, stored, action, posts: () => calls.filter(call => call.options?.method === 'POST') };
}
const receipt = body => ({ operationId: body.operationId, component: body.component, actionId: body.actionId, contract: body.expectedContract, state: 'Running' });
const body = { directory: 'worktree', component: 'Web', actionId: 'build-assets', expectedContract: 'v1', operationId: id, expectedProfileVersion: 'p1', expectedBindingRevision: 1 };

test('write-ahead client intent; lost ACK/reload reads exact UUID without replay or Start', async () => {
  const f = fixture();
  f.w.response = (_, options) => { assert.deepEqual(f.stored[0].componentActions[key].body, JSON.parse(options.body)); throw new Error('Lost acknowledgement'); };
  await f.commands.run('Web', 'build-assets');
  assert.equal(f.posts().length, 1); assert.equal(f.commands.can(f.w.state.services[0], f.action), false);
  const restored = fixture(structuredClone(f.w.intent));
  restored.w.response = path => { assert(path.includes(restored.w.intent.componentActions[key].body.operationId)); return receipt(restored.w.intent.componentActions[key].body); };
  await restored.commands.reconcile();
  assert.equal(restored.posts().length, 0); assert.equal(restored.commands.pending('Web', 'build-assets'), undefined);
});

test('double submit is local; cancel posts original action UUID, not target Stop', async () => {
  const f = fixture(); let release, entered;
  const posting = new Promise(resolve => { entered = resolve; });
  f.w.response = (_, options) => { entered(); return new Promise(resolve => { release = () => resolve(receipt(JSON.parse(options.body))); }); };
  const first = f.commands.run('Web', 'build-assets'); await posting; await f.commands.run('Web', 'build-assets');
  assert.equal(f.posts().length, 1); release(); await first;
  f.w.response = (_, options) => { assert.deepEqual(JSON.parse(options.body), { directory: 'worktree', operationId: id }); return { ...receipt(body), state: 'Cancelled' }; };
  await f.commands.cancel('Web', { ...f.action, operation: { ...receipt(body), canCancel: true } });
  assert.equal(f.posts()[1].path, '/launch/components/actions/cancel');
});

test('404, HTTP refusal and malformed receipt retain original intent; never allocate another UUID', async () => {
  const f = fixture({ componentActions: { [key]: { body } } });
  for (const status of [404, 409, 503]) {
    f.w.response = () => { throw Object.assign(new Error('Unavailable'), { status }); };
    await f.commands.reconcile(); assert.ok(f.commands.pending('Web', 'build-assets'));
  }
  f.w.response = () => ({ ...receipt(body), contract: 'other' }); await f.commands.reconcile(); assert.ok(f.commands.pending('Web', 'build-assets'));
  f.w.response = () => ({ ...receipt(body), state: 'Succeeded' }); await f.commands.reconcile(); assert.equal(f.commands.pending('Web', 'build-assets'), undefined);
  assert.equal(f.posts().length, 0);
});

test('storage failure, stale contract/profile/binding or pending target command prevents POST', async () => {
  const f = fixture(); f.w.save = () => false; await f.commands.run('Web', 'build-assets'); assert.equal(f.posts().length, 0);
  f.w.save = () => true; const request = f.w.request.bind(f.w);
  for (const mutate of [state => state.profileVersion = 'p2', state => state.bindingRevision++, state => state.services[0].actions[0].contract = 'v2']) {
    f.w.request = async (path, options) => { const state = await request(path, options); if (!options) mutate(state); return state; };
    await f.commands.run('Web', 'build-assets'); assert.equal(f.posts().length, 0);
  }
  f.w.componentCommands.busy.add('Web'); assert.equal(f.commands.can(f.w.state.services[0], f.action), false);
});

test('late A→B→A response does not clear or overwrite a replacement intent', async () => {
  const f = fixture(); let release, entered;
  const posting = new Promise(resolve => { entered = resolve; });
  f.w.response = (_, options) => { entered(); return new Promise(resolve => { release = () => resolve(receipt(JSON.parse(options.body))); }); };
  const first = f.commands.run('Web', 'build-assets'); await posting; const old = f.w.intent;
  f.w.intent = { componentActions: { [key]: { body } } }; f.w.actionCommands = new ActionCommands(f.w);
  release(); await first; assert.equal(f.w.intent.componentActions[key].body.operationId, id); assert.ok(old.componentActions[key]);
});

test('saved actions validate address, immutable contract, binding and UUID', () => {
  assert.doesNotThrow(() => validateActionIntents({ [key]: { body } }, 'worktree'));
  for (const changed of [{ directory: 'foreign' }, { operationId: 'bad' }, { expectedBindingRevision: NaN }, { expectedContract: '' }])
    assert.throws(() => validateActionIntents({ [key]: { body: { ...body, ...changed } } }, 'worktree'));
  assert.throws(() => validateActionIntents({ Other: { body } }, 'worktree'));
});

test('overall state exposes running/failed action independently of live target status', () => {
  const service = { state: 'Running', processIds: [1], ports: [], output: [], actions: [{ operation: { state: 'Running' } }] };
  assert.equal(statusLabel({ services: [service] }), 'Выполняется действие компонента');
  service.actions[0].operation.state = 'Failed'; assert.equal(statusLabel({ services: [service] }), 'Есть ошибка действия');
  service.state = 'Unknown'; assert.equal(statusLabel({ services: [service] }), 'Состояние не подтверждено');
});

test('explicit local retirement of a missing receipt preserves original UUID/body, performs no POST and cannot override host admission', async () => {
  const pending = { body: structuredClone(body) }, f = fixture({ componentActions: { [key]: pending } });
  f.commands.retireMissing('Web', 'build-assets'); assert.equal(f.commands.pending('Web', 'build-assets'), pending);
  f.w.response = () => { throw Object.assign(new Error('Missing'), { status: 404 }); };
  await f.commands.reconcile(); assert(f.commands.missing.has(key));
  f.commands.retireMissing('Web', 'build-assets');
  assert.equal(f.commands.pending('Web', 'build-assets'), undefined);
  assert.deepEqual(f.w.intent.archivedComponentActions[0].body, body); assert.equal(f.posts().length, 0);
  f.action.canRun = false; assert.equal(f.commands.can(f.w.state.services[0], f.action), false);
});
test('retirement storage failure or a known active/unknown host operation retains the original pending UUID', async () => {
  const f = fixture({ componentActions: { [key]: { body } } });
  f.w.response = () => { throw Object.assign(new Error('Missing'), { status: 404 }); }; await f.commands.reconcile();
  const before = f.w.intent; f.w.save = () => false;
  f.commands.retireMissing('Web', 'build-assets'); assert.equal(f.w.intent, before);
  f.w.save = () => true; f.action.operation = { ...receipt(body), state: 'Unknown' };
  f.commands.retireMissing('Web', 'build-assets'); assert.equal(f.w.intent, before); assert.equal(f.posts().length, 0);
});

test('active or unknown host action fences rerun even with stale canRun=true', () => {
  const f = fixture();
  for (const state of ['Reserved', 'Running', 'Cancelling', 'Unknown', 'Waiting']) {
    f.action.operation = { state }; assert.equal(f.commands.can(f.w.state.services[0], f.action), false, state);
  }
  f.action.operation = { state: 'Succeeded' }; assert(f.commands.can(f.w.state.services[0], f.action));
});

test('receipt reconciliation is single-flight, sequential and persists each result before a delayed sibling', async () => {
  const secondBody = { ...body, component: 'Second', operationId: '22222222-2222-4222-8222-222222222222' };
  const secondKey = actionKey(secondBody.component, secondBody.actionId);
  const f = fixture({ componentActions: { [key]: { body }, [secondKey]: { body: secondBody } } });
  let release, active = 0, max = 0, updates = 0; const pendingReads = [];
  f.w.requestUpdate = () => updates++;
  f.w.request = async path => {
    active++; max = Math.max(max, active); pendingReads.push(path);
    if (pendingReads.length === 1) return new Promise(resolve => { release = () => { active--; resolve(receipt(body)); }; });
    assert.equal(f.commands.pending('Web', 'build-assets'), undefined); assert.equal(f.stored.length, 1); assert(updates >= 1, 'First result must be rendered before the next receipt finishes');
    active--; return receipt(secondBody);
  };
  const first = f.commands.reconcile(); await f.commands.reconcile(); assert.equal(pendingReads.length, 1);
  release(); await first; assert.equal(max, 1); assert.equal(pendingReads.length, 2);
  assert.equal(f.commands.pending(secondBody.component, secondBody.actionId), undefined);
});
