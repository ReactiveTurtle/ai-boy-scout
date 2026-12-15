import assert from 'node:assert/strict';
import { test } from 'node:test';
import { importSmWeb } from './sm-source.mjs';
const { launchTiming, duration } = await importSmWeb('timing.mjs');
const { progressPrefix } = await importSmWeb('progress.mjs');

const startedAt = '2026-11-27T09:00:00Z', at = seconds => new Date(Date.parse(startedAt) + seconds * 1000).toISOString();
const event = (phase, seconds, state = 'working') => progressPrefix + JSON.stringify({ version: 1, phase, state, message: phase, at: at(seconds) });
const service = (values = {}) => ({ startedAt, state: 'Running', output: [event('restore-build', 2)], ...values });

test('formats elapsed duration without a date/timezone or dependency', () => {
  assert.equal(duration(0), '00:00'); assert.equal(duration(134999), '02:14');
  assert.equal(duration(3661000), '01:01:01'); assert.equal(duration(100 * 3600000), '100:00:00');
  assert.equal(duration(-1), '—'); assert.equal(duration(NaN), '—');
});
test('server start and observed time survive a fresh projection/reload; local tick only advances elapsed', () => {
  const value = service(), view = launchTiming(value, at(138), Date.parse(at(140)));
  assert.equal(view.elapsed, '02:20'); assert.equal(view.phase.label, 'Сборка API'); assert.equal(view.phase.elapsed, '02:18');
  assert.equal(launchTiming(JSON.parse(JSON.stringify(value)), at(140), Date.parse(at(140))).elapsed, '02:20');
  assert.equal(launchTiming(value, at(138), Date.parse(at(-100))).elapsed, '02:18');
});
test('stage transitions sorted by timestamp, repeated same phase does not reset its clock', () => {
  const value = service({ output: [event('http', 20), event('restore-build', 5), event('restore-build', 2), event('process-start', 15)] });
  const view = launchTiming(value, at(30), Date.parse(at(31)));
  assert.deepEqual(view.stages, [{ label: 'Сборка API', elapsed: '00:13' }, { label: 'Запуск процесса', elapsed: '00:05' }]);
  assert.deepEqual(view.phase, { label: 'Проверка HTTP', elapsed: '00:11' });
});
test('first reported readiness freezes startup despite later nginx reloads or runtime failure', () => {
  const value = service({ output: [event('docker', 1), event('nginx-start', 3), event('nginx-ready', 8, 'ready'), event('nginx-routes', 60), event('nginx-ready', 65, 'ready'), event('runtime', 80, 'failed')] });
  const view = launchTiming(value, at(100), Date.parse(at(110)));
  assert.equal(view.label, 'Запуск был готов за'); assert.equal(view.elapsed, '00:08'); assert.equal(view.phase, null);
  assert.deepEqual(view.stages, [{ label: 'Проверка Docker', elapsed: '00:02' }, { label: 'Запуск nginx', elapsed: '00:05' }]); assert(view.reported);
});
test('failed start freezes at reported failure, not polling time or cleanup UpdatedAt', () => {
  const value = service({ state: 'Failed', output: [event('restore-build', 2), event('build-failed', 25, 'failed')] });
  const view = launchTiming(value, at(100), Date.parse(at(110)));
  assert.equal(view.label, 'Ошибка через'); assert.equal(view.elapsed, '00:25'); assert.equal(view.stages[0].elapsed, '00:23');
});
test('unknown outcome is not completed even with old reported readiness; stale read does not tick', () => {
  const value = service({ state: 'Unknown', output: [event('http', 5), event('ready', 10, 'ready')] });
  const view = launchTiming(value, at(40), Date.parse(at(90)));
  assert.match(view.label, /Исход не подтверждён/); assert.equal(view.elapsed, '00:40'); assert.equal(view.reported, false);
  const stale = launchTiming(service(), at(40), Date.parse(at(90)), { stale: true });
  assert.equal(stale.elapsed, '00:40'); assert.match(stale.label, /на момент чтения/);
});
test('missing timestamps/history and out-of-range script times are not fabricated', () => {
  assert.equal(launchTiming(service({ startedAt: undefined }), at(10), Date.now()), null);
  assert.equal(launchTiming(service(), at(-1), Date.now()), null);
  const view = launchTiming(service({ output: [event('http', -2), event('ready', 100, 'ready'), 'TG_APPLICATION_PROGRESS={'] }), at(20), Date.parse(at(20)));
  assert(view.incomplete); assert.equal(view.elapsed, '00:20'); assert.equal(view.phase, null); assert(!view.reported);
});
test('actions use durable terminal timestamps, never UpdatedAt/progress as completion evidence', () => {
  const value = service({ state: 'Succeeded', completedAt: at(15), updatedAt: at(99), output: [event('ui-build', 2), event('ready', 10, 'ready')] });
  const view = launchTiming(value, at(100), Date.parse(at(110)), { action: true });
  assert.equal(view.label, 'Готово за'); assert.equal(view.elapsed, '00:15'); assert.equal(view.reported, false);
  const unknown = launchTiming({ ...value, state: 'Unknown', completedAt: null }, at(100), Date.parse(at(110)), { action: true });
  assert.match(unknown.label, /Исход не подтверждён/); assert.equal(unknown.elapsed, '01:40');
  assert.equal(launchTiming({ ...value, state: 'Cancelled' }, at(100), Date.parse(at(110)), { action: true }).label, 'Отменено через');
});
