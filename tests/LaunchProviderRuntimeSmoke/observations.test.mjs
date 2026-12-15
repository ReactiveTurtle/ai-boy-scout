import test from 'node:test';
import assert from 'node:assert/strict';
import { importSmWeb } from './sm-source.mjs';
const { LaunchObservations } = await importSmWeb('observations.mjs');
const { observationPath, validateObservation, observedPresentation, observationStartBlock, componentObservations } = await importSmWeb('observation-state.mjs');
const { ComponentCommands } = await importSmWeb('component-commands.mjs');

const directory = 'C:/own/worktree', at = '2026-12-04T10:00:00Z';
const operation = { id: 'whatever.read', method: 'GET', readOnly: true, context: 'worktree', path: '/projects/{projectId}/custom-snapshot', permissions: [],
  parameters: [{ name: 'directory', location: 'query', required: true, schema: { type: 'string' } }], responseSchema: { properties: { contract: { enum: ['application-launch-observation-v1'] } } } };
const descriptor = id => ({ id, name: id, available: true, ownerProjectId: 'p', api: { contractVersion: '1.0', operations: [operation] } });
const snapshot = () => ({ contract: 'application-launch-observation-v1', worktree: directory, state: 'ready', sourceCoverage: 'fixture-only', sequence: 2, complete: false,
  catalogObservedAt: at, runs: [{ component: 'Api', manifestPath: 'own/run.json', runId: '11111111-1111-4111-8111-111111111111', state: 'ready', checking: false, active: true, observedAt: at, checkedAt: at }] });
const deferred = () => { let resolve; const promise = new Promise(done => { resolve = done; }); return { promise, resolve }; };
const tick = () => new Promise(resolve => setImmediate(resolve));
function fixture(t) {
  const calls = [], widget = { context: { projectId: 'p', directory, epoch: 1 }, isConnected: true, requestUpdate() {},
    get projectId() { return this.context.projectId; }, get directory() { return this.context.directory; },
    async request(path, init) {
      calls.push({ path, init });
      if (path.startsWith('/api/plugin-catalog?')) return { plugins: [{ id: 'source-a', name: 'Source A', contractVersion: '1.0' }] };
      if (path.startsWith('/api/plugin-catalog/')) return descriptor('source-a');
      return this.read ? this.read(path) : snapshot();
    },
  };
  const client = new LaunchObservations(widget); t.after(() => client.dispose()); return { client, widget, calls };
}
test('only declared safe read-only paths are used; no ID or SM route is assumed', () => {
  assert.equal(observationPath('source-a', operation, 'p', directory), '/api/plugins/source-a/projects/p/custom-snapshot?directory=C%3A%2Fown%2Fworktree');
  for (const patch of [{ method: 'POST' }, { readOnly: false }, { path: '//external.test/x' }, { path: '/projects/{projectId}/../secret' }, { permissions: ['admin'] },
    { parameters: [...operation.parameters, { name: 'command', required: true }] }]) assert.throws(() => observationPath('source-a', { ...operation, ...patch }, 'p', directory));
});
test('snapshot address, server times and pending are validated without treating zero as success', () => {
  assert.equal(validateObservation(snapshot(), directory).runs[0].observedAt, at);
  assert.throws(() => validateObservation({ ...snapshot(), worktree: 'foreign' }, directory));
  assert.throws(() => validateObservation({ ...snapshot(), catalogObservedAt: 'bad' }, directory));
  const loading = { ...snapshot(), state: 'loading', complete: false, catalogObservedAt: null, runs: [] };
  assert.equal(validateObservation(loading, directory).state, 'loading');
});
test('partial public source appears independently; failure retains data/time and retry restores', async t => {
  const { client, widget, calls } = fixture(t);
  await client.discover(); await tick();
  const source = client.values[0]; assert.equal(source.value.runs[0].component, 'Api');
  assert(calls.every(call => !call.path.includes('/worktree/application')));
  assert(calls.every(call => call.init.redirect === 'error'));
  widget.read = () => { throw Object.assign(new Error('offline'), { status: 503 }); };
  await client.read(source); assert.equal(source.value.runs[0].observedAt, at); assert.match(source.error, /offline/);
  assert.equal(observedPresentation(componentObservations(client.values, 'Api')[0]).tone, 'attention');
  widget.read = null; await client.retry(source); assert.equal(source.error, ''); assert.equal(source.value.runs[0].observedAt, at);
});
test('old scope including A→B→A and disconnected responses cannot restore a value', async t => {
  const { client, widget } = fixture(t); const pending = deferred(); widget.read = () => pending.promise;
  await client.discover(); await tick(); const first = client.values[0];
  widget.context = { ...widget.context, directory: directory + '-b', epoch: 2 }; client.reset();
  widget.context = { ...widget.context, directory, epoch: 3 }; client.reset();
  pending.resolve(snapshot()); await tick(); assert.equal(first.value, null); assert.equal(client.values.length, 0);
  await client.discover(); await tick(); const source = client.values[0]; const next = deferred(); widget.read = () => next.promise;
  const read = client.read(source); client.dispose(); next.resolve({ ...snapshot(), sequence: 500 }); await read;
  assert.notEqual(source.value?.sequence, 500);
});
test('source 403 is addressed unavailability, never a successful empty fallback', async t => {
  const { client, widget, calls } = fixture(t); await client.discover(); await tick(); const source = client.values[0];
  widget.read = () => { throw Object.assign(new Error('disabled'), { status: 403 }); };
  await client.read(source); assert.equal(source.available, false); assert.equal(source.value.runs.length, 1);
  const count = calls.length; await client.read(source); assert.equal(calls.length, count);
  widget.read = null; await client.retry(source); await tick(); assert.equal(source.available, true); assert.equal(source.error, '');
});
test('external observations fence Start but cannot grant Stop or retire a host decision', async t => {
  const { client } = fixture(t); await client.discover(); await tick();
  const state = { name: 'Api', canStart: true, canStop: false, state: 'NotStarted' };
  const widget = { state: { independentComponents: true }, intent: {}, startBlock: service => client.blockStart(service.name) };
  const commands = new ComponentCommands(widget);
  assert.equal(commands.can(state, 'start'), false); assert.equal(commands.can(state, 'stop'), false);
  assert.match(observationStartBlock(client.values, 'Api'), /новый Start/);
  state.canStop = true; state.instanceId = 'original-host-handle'; assert.equal(commands.can(state, 'stop'), true);
  client.values[0].value.runs = []; client.values[0].value.complete = true;
  assert.equal(commands.can(state, 'start'), true); assert.equal(state.instanceId, 'original-host-handle');
});
test('future run states remain uncertain, not stopped, and fence duplicate Start', async t => {
  const { client } = fixture(t); await client.discover(); await tick();
  Object.assign(client.values[0].value.runs[0], { state: 'future-state', active: false });
  assert.equal(observedPresentation(componentObservations(client.values, 'Api')[0]).tone, 'attention');
  assert.match(client.blockStart('Api'), /неподтверждённая/);
});
test('catalog disable wins over an older in-flight response; re-enable can recover', async t => {
  const { client, widget } = fixture(t); await client.discover(); await tick(); const source = client.values[0];
  const pending = deferred(); widget.read = () => pending.promise; const read = client.read(source);
  const original = widget.request; widget.request = function(path, init) {
    if (path.startsWith('/api/plugin-catalog/')) return { ...descriptor('source-a'), available: false, reason: 'project-disabled' };
    return original.call(this, path, init);
  };
  await client.discover(); pending.resolve({ ...snapshot(), sequence: 999 }); await read;
  assert.equal(source.available, false); assert.equal(source.error, 'project-disabled'); assert.equal(source.value.sequence, 2);
  widget.request = original; widget.read = null; await client.retry(source); await tick();
  assert.equal(source.available, true); assert.equal(source.error, '');
});
test('discovery and per-source reads never form a barrier behind a slow source', async t => {
  const { client, widget } = fixture(t); const delayed = deferred();
  widget.request = async path => {
    if (path.startsWith('/api/plugin-catalog?')) return { plugins: ['source-a', 'source-b'].map(id => ({ id, contractVersion: '1.0' })) };
    if (path.startsWith('/api/plugin-catalog/source-b')) return delayed.promise;
    if (path.startsWith('/api/plugin-catalog/')) return descriptor('source-a');
    return snapshot();
  };
  const discover = client.discover(); await tick(); assert.equal(client.values[0].value.runs[0].component, 'Api');
  assert.equal(client.discovering, true); delayed.resolve(descriptor('source-b')); await discover; await tick();
  assert.equal(client.values.length, 2);
});
