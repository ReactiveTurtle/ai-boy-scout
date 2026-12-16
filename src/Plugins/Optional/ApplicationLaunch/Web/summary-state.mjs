import { servicePresentation } from './progress.mjs';

const samePath = (left, right) => left.replaceAll('\\', '/').replace(/\/$/, '').toLowerCase() === right.replaceAll('\\', '/').replace(/\/$/, '').toLowerCase();

export const worktreeUnavailable = tree => tree?.available === false || tree?.exists === false || tree?.prunable === true;

// Missing files do not prove that an earlier process stopped. Keep exact handles,
// pending receipts and independently observed runs readable without allowing Start.
export function shouldReadSummary(widget, explicit = false) {
  if (!worktreeUnavailable(widget.context.tree) || explicit) return true;
  const state = widget.state, intent = widget.intent;
  return !!(intent?.pendingStart || intent?.pendingStop || Object.keys(intent?.componentCommands ?? {}).length || Object.keys(intent?.componentActions ?? {}).length || state?.canStop ||
    state?.services.some(service => service.canStop || service.processIds.length ||
      ['Starting', 'Stopping', 'WaitingForLaunch', 'Unknown'].includes(service.state) ||
      service.actions?.some(action => ['Reserved', 'Running', 'Cancelling', 'Unknown', 'Waiting'].includes(action.operation?.state))) ||
    widget.observations?.values.some(source => source.value?.runs.some(run => run.active === true)));
}

export function validateSummaryState(state, directory) {
  if (!state || typeof state.directory !== 'string' || !samePath(state.directory, directory) ||
      typeof state.observedAt !== 'string' || !Number.isFinite(Date.parse(state.observedAt)) || typeof state.canStart !== 'boolean' ||
      state.launchPresentation != null && (!Array.isArray(state.launchPresentation) || state.launchPresentation.length > 32 ||
        new Set(state.launchPresentation.map(entry => entry?.component?.toLowerCase())).size !== state.launchPresentation.length ||
        state.launchPresentation.some(entry => !entry || typeof entry.component !== 'string' || !/^[A-Za-z][A-Za-z0-9_-]{0,63}$/.test(entry.component) || entry.infrastructure != null && typeof entry.infrastructure !== 'boolean')) ||
      !Array.isArray(state.services) || state.services.some(service =>
        !service || typeof service.name !== 'string' || typeof service.state !== 'string' ||
        !Array.isArray(service.processIds) || !Array.isArray(service.ports) || !Array.isArray(service.output) ||
        service.actions != null && !Array.isArray(service.actions)))
    throw new Error('Адрес или данные состояния запуска не подтверждены. Перечитайте статус.');
  return state;
}

export function componentSummary(service) {
  if (!service) return { label: 'Статус неизвестен', tone: 'attention', icon: 'help_outline' };
  const actions = (service.actions ?? []).map(action => action.operation?.state), view = servicePresentation(service);
  if (service.state === 'Unknown' || actions.some(value => ['Unknown', 'Waiting'].includes(value)))
    return { label: 'Состояние не подтверждено', tone: 'error', icon: 'error' };
  if (view.tone === 'error' || actions.includes('Failed'))
    return { label: 'Ошибка', tone: 'error', icon: 'error' };
  if (service.state === 'Conflict') return { label: 'Конфликт порта', tone: 'error', icon: 'error' };
  if (service.state === 'WaitingForLaunch') return { label: 'Ожидает запуска', tone: 'pending', icon: 'hourglass_top' };
  if (service.state === 'Stopping')
    return { label: 'Останавливается', tone: 'pending', icon: 'hourglass_top' };
  if (service.state === 'Starting' || view.active && view.progress?.state === 'working')
    return { label: 'Запускается', tone: 'pending', icon: 'hourglass_top' };
  if (actions.some(value => ['Reserved', 'Running', 'Cancelling'].includes(value)))
    return { label: 'Выполняется действие', tone: 'pending', icon: 'hourglass_top' };
  if (service.state === 'Running' && service.processIds.length)
    return { label: 'Процесс запущен', tone: 'running', icon: 'play_circle' };
  if (service.state === 'Stopped') return { label: 'Остановлено', tone: 'neutral', icon: 'stop_circle' };
  if (service.state === 'Exited') return { label: 'Завершено', tone: 'neutral', icon: 'stop_circle' };
  if (service.state === 'NotStarted') return { label: 'Не запущено', tone: 'neutral', icon: 'stop_circle' };
  return { label: 'Статус неизвестен', tone: 'attention', icon: 'help_outline' };
}
