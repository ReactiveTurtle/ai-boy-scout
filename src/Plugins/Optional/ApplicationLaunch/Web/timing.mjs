import { readProgressHistory } from './progress.mjs';

const phaseLabels = {
  ownership: 'Владелец', 'build-ownership': 'Владелец сборки', 'ui-inputs': 'Проверка сборки',
  'ui-build': 'Сборка UI', 'ui-rebuild': 'Сборка UI', 'restore-build': 'Сборка API',
  'ui-cached': 'Готовая сборка', 'build-step-complete': 'Сборка завершена', 'run-artifacts': 'Файлы запуска',
  'process-start': 'Запуск процесса', ports: 'Ожидание порта', http: 'Проверка HTTP',
  docker: 'Проверка Docker', 'nginx-start': 'Запуск nginx', 'nginx-routes': 'Маршруты nginx',
};
const timestamp = value => typeof value === 'string' && Number.isFinite(Date.parse(value)) ? Date.parse(value) : null;

export function duration(milliseconds) {
  if (!Number.isFinite(milliseconds) || milliseconds < 0) return '—';
  const seconds = Math.floor(milliseconds / 1000), parts = [Math.floor(seconds / 60) % 60, seconds % 60];
  if (seconds >= 3600) parts.unshift(Math.floor(seconds / 3600));
  return parts.map(value => String(value).padStart(2, '0')).join(':');
}

// Informational script timestamps cannot change readiness, permission or journal state.
// Missing bounded-output history is not reconstructed from a browser timer or UpdatedAt.
export function launchTiming(value, observedAt, now, { action = false, stale = false } = {}) {
  const start = timestamp(value?.startedAt), observed = timestamp(observedAt);
  if (start === null || observed === null || start > observed) return null;
  const history = readProgressHistory(value.output).filter(item => Date.parse(item.at) >= start && Date.parse(item.at) <= observed);
  const uncertain = ['Unknown', 'Waiting'].includes(value.state);
  const terminal = action || uncertain ? null : history.find(item => item.state === 'ready' || item.state === 'failed');
  const completed = action && ['Succeeded', 'Failed', 'Cancelled'].includes(value.state) ? timestamp(value.completedAt) : null;
  const end = completed !== null && completed >= start && completed <= observed ? completed : terminal ? Date.parse(terminal.at) : null;
  const active = !uncertain && !stale && !value.error && (action ? ['Reserved', 'Running', 'Cancelling'].includes(value.state)
    : !['NotStarted', 'Stopped', 'Stopping', 'Exited', 'Failed', 'Conflict'].includes(value.state));
  const current = active && Number.isFinite(now) ? Math.max(observed, now) : observed;
  const until = end ?? current;
  const events = [];
  for (const item of history) {
    if (Date.parse(item.at) > until || item.state !== 'working') continue;
    if (events.at(-1)?.phase !== item.phase) events.push(item);
  }
  const stages = events.map((item, index) => {
    const next = events[index + 1], at = Date.parse(item.at), stop = next ? Date.parse(next.at) : until;
    return { label: phaseLabels[item.phase] ?? item.message, elapsed: duration(Math.max(0, stop - at)) };
  });
  const failed = action ? value.state === 'Failed' : terminal?.state === 'failed';
  const noLongerReady = !action && terminal?.state === 'ready' && (value.error || ['Failed', 'Exited', 'Stopped', 'Stopping'].includes(value.state) || history.at(-1)?.state === 'failed');
  const label = end !== null ? action && value.state === 'Cancelled' ? 'Отменено через' : failed ? 'Ошибка через' : noLongerReady ? 'Запуск был готов за' : 'Готово за'
    : uncertain ? 'Исход не подтверждён · на момент чтения' : active ? 'Всего с начала запуска' : 'С начала попытки · на момент чтения';
  return { label, elapsed: duration(until - start), phase: end === null && stages.length ? stages.at(-1) : null,
    stages: end !== null ? stages : stages.slice(0, -1), reported: !!terminal,
    incomplete: history.length === 0 };
}
