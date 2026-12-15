import test from 'node:test';
import assert from 'node:assert/strict';
import { importSmWeb } from './sm-source.mjs';
const { summaryReads } = await importSmWeb('summary-reads.mjs');

const at = '2026-12-10T10:00:00Z', later = '2026-12-10T11:00:00Z';
const run = (extra = {}) => ({ component: 'Api', manifestPath: 'own/run.json', state: 'ready', active: true, observedAt: at, ...extra });
const source = (runs = [run()], extra = {}) => ({ label: 'Fixture source', available: true, reading: false, error: '', names: new Map(),
  value: { runs, state: 'ready', complete: true, catalogObservedAt: '2026-12-10T12:00:00Z' }, ...extra });
const controller = (values = [], extra = {}) => ({ values, discovered: true, discovering: false, error: '', ...extra });

test('one initial pending state, not a confirmed zero or a synthetic catalog timestamp', () => {
  const reads = summaryReads(null, '', controller([], { discovering: true, discovered: false }));
  assert(reads.pending); assert(reads.busy); assert.equal(reads.first, null); assert.equal(reads.last, null);
  const empty = summaryReads(null, '', controller([source([])]));
  assert.equal(empty.first, null); assert(!empty.pending); assert.deepEqual(empty.errors, []);
});
test('timestamps combine only real confirmations across sources and management', () => {
  const reads = summaryReads({ observedAt: later }, '', controller([source(), source([run({ observedAt: null, active: null })])]));
  assert.equal(reads.first, at); assert.equal(reads.last, later); assert.equal(reads.warnings.length, 1);
});
test('failed refresh keeps last-good times; all read errors share one model', () => {
  const value = controller([source(undefined, { error: 'read failed' })], { error: 'descriptor failed' });
  const reads = summaryReads({ observedAt: later }, 'management failed', value);
  assert.deepEqual(reads.errors, ['management failed', 'descriptor failed', 'Fixture source: read failed']);
  assert.equal(reads.first, at); assert.equal(reads.last, later);
  value.discovering = true; value.values[0].reading = true;
  const retrying = summaryReads({ observedAt: later }, 'management failed', value);
  assert(retrying.busy); assert(!retrying.pending, 'Background refresh cannot re-enter initial loading');
  assert.deepEqual(retrying.errors, reads.errors); assert.equal(retrying.first, at);
});
test('a late source stays local and does not erase ready timestamps', () => {
  const reads = summaryReads({ observedAt: later }, '', controller([source(), source([], { value: null, reading: true })]));
  assert(reads.pending); assert.equal(reads.first, at); assert.equal(reads.last, later);
});
test('disabled/error sources are not reported as successfully empty', () => {
  for (const state of ['error', 'unavailable', 'stopped']) {
    const item = source([]); item.value.state = state;
    assert.match(summaryReads(null, '', controller([item])).errors[0], /не подтверждено/);
  }
  assert.equal(summaryReads(null, '', controller([source([], { available: false })])).errors.length, 1);
});
test('unnamed and timestamp-less runs stay visible, remembered names suppress only the name warning', () => {
  const item = source([run({ component: null, observedAt: null, active: null })]);
  const reads = summaryReads(null, '', controller([item]));
  assert.equal(reads.warnings.length, 2); assert.equal(reads.first, null);
  item.names.set('own/run.json', 'Api');
  assert.equal(summaryReads(null, '', controller([item])).warnings.length, 1);
});
