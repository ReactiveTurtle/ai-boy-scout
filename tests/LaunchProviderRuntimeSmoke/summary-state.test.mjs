import assert from 'node:assert/strict';
import test from 'node:test';
import { importSmWeb } from './sm-source.mjs';
const { componentSummary, validateSummaryState } = await importSmWeb('summary-state.mjs');

const service = (extra = {}) => ({ name: 'ExtranetWeb', state: 'NotStarted', processIds: [], ports: [], output: [], ...extra });
const state = (extra = {}) => ({ directory: 'C:\\repo\\feature', observedAt: '2026-12-03T10:20:30Z', providerId: 'fixture', canStart: true, services: [service()], ...extra });
test('each application has its own state; unknown is not stopped or ready', () => {
  assert.equal(componentSummary(null).label, 'Статус неизвестен');
  assert.equal(componentSummary(service()).label, 'Не запущено');
  assert.equal(componentSummary(service({ state: 'Running', processIds: [1] })).label, 'Процесс запущен');
  assert.equal(componentSummary(service({ state: 'Running' })).label, 'Статус неизвестен');
  assert.equal(componentSummary(service({ state: 'Stopped' })).label, 'Остановлено');
  assert.equal(componentSummary(service({ state: 'Exited' })).label, 'Завершено');
  assert.equal(componentSummary(service({ state: 'Unknown' })).tone, 'error');
});
test('decision/error/starting/stopping/action precedence and setup', () => {
  assert.equal(componentSummary(service({ error: 'failure' })).label, 'Ошибка');
  assert.equal(componentSummary(service({ error: 'failure' })).tone, 'error');
  assert.equal(componentSummary(service({ state: 'Starting' })).label, 'Запускается');
  assert.equal(componentSummary(service({ state: 'Stopping', processIds: [2] })).label, 'Останавливается');
  assert.equal(componentSummary(service({ state: 'Conflict', processIds: [2] })).label, 'Конфликт порта');
  assert.equal(componentSummary(service({ state: 'WaitingForLaunch', processIds: [2] })).label, 'Ожидает запуска');
  assert.equal(componentSummary(service({ actions: [{ operation: { state: 'Unknown' } }] })).label, 'Состояние не подтверждено');
  assert.equal(componentSummary(service({ actions: [{ operation: { state: 'Running' } }] })).tone, 'pending');
  assert.equal(componentSummary(service({ canStart: false, startDisabledReason: 'dependency' })).label, 'Не запущено');
});
test('script progress is recognized without claiming HTTP readiness', () => {
  const line = 'TG_APPLICATION_PROGRESS=' + JSON.stringify({ version: 1, phase: 'build', state: 'working', message: 'Сборка', at: '2026-12-03T10:20:30Z' });
  assert.equal(componentSummary(service({ state: 'Running', processIds: [1], output: [line] })).label, 'Запускается');
});
test('only exact directory, successful timestamp and usable service data are accepted', () => {
  assert.equal(validateSummaryState(state(), 'c:/repo/feature/').providerId, 'fixture');
  for (const invalid of [state({ directory: 'C:/other' }), state({ observedAt: null }), state({ services: [{}] }), state({ services: null }), state({ canStart: null })])
    assert.throws(() => validateSummaryState(invalid, 'C:/repo/feature'));
});
