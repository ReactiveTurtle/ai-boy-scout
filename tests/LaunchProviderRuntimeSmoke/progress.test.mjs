import assert from 'node:assert/strict';
import { test } from 'node:test';
import { importSmWeb } from './sm-source.mjs';
const { readProgress, progressPrefix, servicePresentation } = await importSmWeb('progress.mjs');
const { statusLabel } = await importSmWeb('state.mjs');

const record = (values = {}) => progressPrefix + JSON.stringify({ version: 1, phase: 'ports', state: 'working', message: 'Ожидаем порт ExtranetApi', at: '2026-11-26T09:00:00.000Z', ...values });
const service = (values = {}) => ({ processIds: [123], state: 'Running', ports: [], exitCode: null, error: null, output: [], ...values });
test('keeps the newest valid step without treating ordinary text as progress', () => {
  const current = readProgress(['SM_STAND_PHASE=building', record(), record({ at: '2026-11-26T08:00:00Z', message: 'Устаревший шаг' }), progressPrefix + '{', 'password=never-used-as-stage']);
  assert.equal(current.message, 'Ожидаем порт ExtranetApi'); assert.equal(current.phase, 'ports');
  assert.equal(readProgress(['SM_STAND_READY={}']), null);
});
test('rejects unknown, oversized and malformed records', () => {
  for (const values of [{ version: 2 }, { phase: '../ports' }, { state: 'approved' }, { message: '' }, { message: 'x'.repeat(241) }, { message: 'line\nbreak' }, { at: 'yesterday' }, { at: 'not-a-dateT00:00:00Z' }, { phase: null }, { message: {} }]) assert.equal(readProgress([record(values)]), null);
  assert.equal(readProgress([progressPrefix + JSON.stringify({ padding: 'x'.repeat(2100) })]), null);
});
test('working, reported-ready and failure are informational and preserve the message', () => {
  assert.equal(servicePresentation(service({ output: [record()] })).label, 'Выполняется скрипт');
  assert.equal(servicePresentation(service({ output: [record({ state: 'ready' })] })).label, 'Скрипт сообщил о готовности');
  assert.equal(servicePresentation(service({ output: [record({ state: 'failed' })] })).tone, 'error');
  assert.equal(servicePresentation(service()).label, 'Процесс запущен');
});
test('terminal process state overrides stale script readiness', () => {
  for (const state of ['Stopped', 'Stopping', 'Exited']) {
    const view = servicePresentation(service({ state, output: [record({ state: 'ready' })] }));
    assert.equal(view.label, null); assert.equal(view.active, false); assert(view.progress);
  }
  const failed = servicePresentation(service({ state: 'Failed', processIds: [], exitCode: 1, output: [record({ state: 'ready' })] }));
  assert.equal(failed.label, 'Ошибка'); assert.equal(failed.active, false);
  const cleanedFailure = servicePresentation(service({ state: 'Stopped', processIds: [], exitCode: 1, output: [record({ state: 'failed' })] }));
  assert.equal(cleanedFailure.label, 'Ошибка'); assert.equal(cleanedFailure.tone, 'error');
  const userStopped = servicePresentation(service({ state: 'Stopped', processIds: [], exitCode: 1, output: [record()] }));
  assert.equal(userStopped.label, null); assert.equal(userStopped.tone, 'neutral');
});
test('summary does not equate an empty port list or a live coordinator with readiness', () => {
  assert.equal(statusLabel({ services: [service()], canStart: false }), 'Процессы запущены — готовность проверяется отдельно');
  assert.equal(statusLabel({ services: [service({ output: [record()] })], canStart: false }), 'Запуск выполняется');
  assert.equal(statusLabel({ services: [service({ state: 'Failed' })], canStart: true }), 'Есть ошибка');
});
