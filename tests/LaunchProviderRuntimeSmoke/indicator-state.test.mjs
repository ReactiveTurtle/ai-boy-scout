import { test } from 'node:test';
import assert from 'node:assert/strict';
import { importSmWeb } from './sm-source.mjs';
const { indicatorSummary, indicatorState } = await importSmWeb('indicator-state.mjs');
const { validateSummaryState } = await importSmWeb('summary-state.mjs');
const { actionKey } = await importSmWeb('action-commands.mjs');

function fixture() {
  return { state: { directory: 'worktree', canStart: true, observedAt: '2026-12-14T06:00:00Z', launchPresentation: [
    { component: 'Api' }, { component: 'Web' }, { component: 'Internal' }, { component: 'Public' }, { component: 'Proxy', infrastructure: true }],
    services: ['Proxy', 'Public', 'Internal', 'Web', 'Api'].map(name => ({ name, state: 'NotStarted', processIds: [], ports: [], output: [], canStart: true, actions: [] })) },
    intent: {}, readError: '', componentCommands: { pending() {}, busy: new Set(), errors: new Map() }, actionCommands: { pending() {}, busy: new Set(), errors: new Map() },
    observations: { values: [], discovered: true, discovering: false, error: '' } };
}
test('provider declaration fixes order independently of state arrival and isolates infrastructure warnings', () => {
  const w = fixture(); validateSummaryState(w.state, 'worktree');
  assert.deepEqual(indicatorSummary(w).indicators.map(dot => dot.name), ['Api', 'Web', 'Internal', 'Public']);
  assert.deepEqual(indicatorSummary(w).warnings, []);
  w.state.services[0].state = 'Unknown';
  assert(indicatorSummary(w).warnings.some(text => text.includes('Proxy'))); assert.equal(indicatorSummary(w).indicators.length, 4);
  w.state.services = w.state.services.filter(service => service.name !== 'Web');
  assert.equal(indicatorSummary(w).indicators[1].state, 'unknown', 'Missing does not shift positions or mean stopped');
});
test('process states, queued vs running action and uncertain outcome remain distinct', () => {
  const w = fixture(), service = w.state.services.find(service => service.name === 'Web');
  assert.equal(indicatorState(w, 'Web').state, 'stopped');
  service.state = 'Starting'; assert.equal(indicatorState(w, 'Web').state, 'starting');
  service.state = 'Running'; service.processIds = [100]; assert.equal(indicatorState(w, 'Web').state, 'running');
  service.actions = [{ id: 'assets', operation: { state: 'Reserved' } }]; assert.equal(indicatorState(w, 'Web').state, 'queued');
  service.actions[0].operation.state = 'Running'; assert.equal(indicatorState(w, 'Web').state, 'building');
  service.actions[0].operation.state = 'Failed'; assert.equal(indicatorState(w, 'Web').state, 'failed');
  service.actions[0].operation.state = 'Unknown'; assert.equal(indicatorState(w, 'Web').state, 'unknown');
  service.actions[0].operation = null; w.actionCommands.pending = () => ({ body: { operationId: 'original' } });
  assert.equal(indicatorState(w, 'Web').state, 'unknown');
  w.actionCommands.pending = () => undefined; w.actionCommands.busy.add(actionKey('Web', 'assets')); assert.equal(indicatorState(w, 'Web').state, 'queued');
});
test('failed refresh retains last-good dot and exposes a separate warning, without confirmed zero', () => {
  const w = fixture(); const service = w.state.services.find(service => service.name === 'Api'); service.state = 'Running'; service.processIds = [100];
  w.readError = 'Read unavailable'; assert.equal(indicatorState(w, 'Api').state, 'running'); assert(indicatorSummary(w).warnings.includes('Read unavailable'));
  w.state = null; assert(indicatorSummary(w).initial); assert.equal(indicatorSummary(w).indicators.length, 0);
});
test('bad presentation is rejected and undeclared extra services are not silently hidden', () => {
  const w = fixture(); w.state.launchPresentation.push({ component: 'api' }); assert.throws(() => validateSummaryState(w.state, 'worktree'));
  w.state.launchPresentation.pop(); w.state.services.push({ ...w.state.services[0], name: 'Unexpected' });
  assert(indicatorSummary(w).warnings.some(text => text.includes('Unexpected')));
});
test('standalone SM declares all five fixed dots including nginx, with Unknown warnings', () => {
  const w = fixture();
  const names = ['ExtranetApi', 'ExtranetWeb', 'InternalApi', 'PublicApi', 'nginx'];
  w.state.launchPresentation = names.map(component => ({ component }));
  w.state.services = [...names].reverse().map(name => ({ name, state: 'NotStarted', processIds: [], ports: [], output: [], canStart: true, actions: [] }));
  validateSummaryState(w.state, 'worktree');
  assert.deepEqual(indicatorSummary(w).indicators.map(dot => dot.name), names);
  w.state.services[0].state = 'Unknown';
  assert.equal(indicatorSummary(w).indicators[4].state, 'unknown');
  assert(indicatorSummary(w).warnings.some(text => text.includes('nginx')));
  w.state.services = w.state.services.filter(service => service.name !== 'InternalApi');
  assert.equal(indicatorSummary(w).indicators[2].state, 'unknown');
  assert.equal(indicatorSummary(w).indicators.length, 5);
});
