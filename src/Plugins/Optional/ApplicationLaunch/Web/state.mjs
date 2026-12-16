import { servicePresentation } from './progress.mjs';

export const scopeKey = (project, directory) => JSON.stringify([project, directory]);
export const sameSelection = (left, right) => JSON.stringify(left ?? null) === JSON.stringify(right ?? null);
export function compositionError(components, selected) {
  if (!components?.length) return '';
  if (!selected.length) return 'Выберите хотя бы один компонент.';
  if (selected.some(name => !components.some(item => item.name === name))) return 'Состав профиля изменился. Проверьте выбор компонентов.';
  const missing = components.filter(item => selected.includes(item.name)).flatMap(item => item.requires.filter(name => !selected.includes(name)));
  return missing.length ? `Дополнительно выберите: ${[...new Set(missing)].join(', ')}. Зависимости не включаются автоматически.` : '';
}
export function statusLabel(state) {
  if (!state) return 'Состояние ещё не прочитано';
  if (state.services.some(service => service.state === 'Unknown')) return 'Состояние не подтверждено';
  const actions = state.services.flatMap(service => service.actions ?? []).map(action => action.operation?.state);
  if (actions.includes('Failed')) return 'Есть ошибка действия';
  if (actions.some(state => ['Reserved', 'Running', 'Cancelling'].includes(state))) return 'Выполняется действие компонента';
  const views = state.services.map(servicePresentation);
  if (views.some(view => view.tone === 'error')) return 'Есть ошибка';
  if (views.some(view => view.active && view.progress?.state === 'working')) return 'Запуск выполняется';
  if (state.services.some(item => item.state === 'Starting')) return 'Запуск выполняется';
  if (state.services.some(item => item.processIds.length)) return 'Процессы запущены — готовность проверяется отдельно';
  if (state.services.some(item => item.state === 'Failed' || item.error)) return 'Есть ошибка';
  return state.canStart ? 'Готово к запуску' : state.startDisabledReason ? 'Запуск недоступен' : 'Не запущено';
}
