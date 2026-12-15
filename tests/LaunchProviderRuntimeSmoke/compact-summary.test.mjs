import test from 'node:test';
import assert from 'node:assert/strict';
import { importSmWeb } from './sm-source.mjs';
const { compactComponent, compactObservedLabel, groupSummaryNotes, observationFreshness } = await importSmWeb('compact-summary.mjs');

const service = (state = 'NotStarted', extra = {}) => ({ name: 'Api', state, processIds: [], ports: [], output: [], canStart: true, canStop: false, ...extra });
const group = (state = 'ready', active = true) => ({ source: { value: { state: 'ready' }, error: '' }, runs: [{ state, active, observedAt: '2026-12-04T10:00:00Z' }] });

test('ordinary managed states get concise labels and one relevant action, without changing canonical status', () => {
  const idle = compactComponent(service(), []);
  assert.equal(idle.shortLabel, 'Не запущен'); assert.equal(idle.status.label, 'Не запущено'); assert.equal(idle.kind, 'start');
  const running = compactComponent(service('Running', { canStart: false, canStop: true, instanceId: 'original', processIds: [123] }), []);
  assert.equal(running.shortLabel, 'Запущен'); assert.equal(running.kind, 'stop');
  assert.equal(compactComponent(service('Stopped'), []).shortLabel, 'Остановлен');
});
test('a source appears before management but never grants a Start/Stop action', () => {
  const view = compactComponent(undefined, [group()]);
  assert.equal(view.shortLabel, 'Запущен · реестр'); assert.equal(view.kind, null); assert.equal(view.managedPrimary, false);
});
test('managed Running remains primary alongside an independently stopped source', () => {
  const view = compactComponent(service('Running', { processIds: [123], canStop: true, instanceId: 'original' }), [group('stopped', false)]);
  assert.equal(view.shortLabel, 'Запущен'); assert.equal(view.observed[0].presentation.label, 'Последняя запись: остановлено');
  assert.equal(view.kind, 'stop');
});
test('empty source cannot clear an uncertain host outcome, and check is not Start or Stop', () => {
  const original = service('Unknown', { canStart: false, error: 'Unconfirmed cleanup' });
  const view = compactComponent(original, []);
  assert.equal(view.status.label, 'Состояние не подтверждено'); assert.equal(view.kind, 'check'); assert.equal(original.error, 'Unconfirmed cleanup');
  assert.equal(compactComponent({ ...original, instanceId: 'unknown-original' }, []).kind, 'check');
  assert.equal(compactComponent({ ...original, instanceId: 'known-handle', canStop: true }, []).kind, 'stop');
  assert.equal(compactComponent(service(), [group('unreachable', false)]).shortLabel, 'Состояние не подтверждено');
  assert.equal(compactComponent(service(), [group('new-future-state', null)]).shortLabel, 'Состояние не подтверждено');
});
test('decision/progress/action precedence is not replaced by a short ordinary state', () => {
  const view = compactComponent(service('Running', { processIds: [123], actions: [{ operation: { state: 'Running' } }] }), []);
  assert.equal(view.shortLabel, 'Выполняется действие');
  assert.equal(compactComponent(service('Starting'), []).shortLabel, 'Запускается');
});
test('pending Stop and exact-instance ownership preserve the Stop action even while unavailable', () => {
  assert.equal(compactComponent(service('Stopping', { canStart: false, instanceId: 'original', canStop: false }), []).kind, 'stop');
  assert.equal(compactComponent(service(), [], { kind: 'stop' }).kind, 'stop');
  assert.equal(compactComponent(service('Starting', { instanceId: 'original' }), [], { kind: 'start' }).kind, 'start');
});
test('source labels keep registry and uncertainty semantics, without asserting HTTP readiness', () => {
  assert.equal(compactObservedLabel({ label: 'Последняя запись: остановлено' }), 'Запись: остановлен');
  assert.equal(compactObservedLabel({ label: 'Данные не подтверждены' }), 'Данные не подтверждены');
  assert.equal(compactObservedLabel({ label: 'Запущено 2 экземпляра' }), 'Запущено 2 экземпляра');
});
test('freshness retains the range of actual confirmations, never catalog or local clock as successful run time', () => {
  const value = { catalogObservedAt: '2026-12-04T11:00:00Z', runs: [{ observedAt: '2026-12-04T10:01:00Z' }, { observedAt: '2026-12-04T10:00:00Z' }, { observedAt: null }] };
  assert.deepEqual(observationFreshness(value), { first: '2026-12-04T10:00:00Z', last: '2026-12-04T10:01:00Z', catalogAt: value.catalogObservedAt, unconfirmed: 1 });
  assert.equal(observationFreshness(null), null);
  assert.equal(observationFreshness({ runs: [], catalogObservedAt: value.catalogObservedAt }).first, null);
});
test('duplicate reasons are grouped visibly by component without merging errors or receipt actions', () => {
  const notes = groupSummaryNotes([{ name: 'Api', message: 'same' }, { name: 'Web', message: 'same' }, { name: 'Api', message: 'same' },
    { name: 'Tools', message: 'same', tone: 'error' }, { name: 'Api', message: 'same', retry: true }, { name: 'Empty', message: '' }]);
  assert.equal(notes.length, 3); assert.deepEqual(notes[0].names, ['Api', 'Web']); assert.equal(notes[1].tone, 'error'); assert.equal(notes[2].retry, true);
});
