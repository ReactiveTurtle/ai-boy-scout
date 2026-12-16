import { compactComponent } from './compact-summary.mjs';
import { componentObservations, observationNames } from './observation-state.mjs';
import { actionKey } from './action-commands.mjs';
import { summaryReads } from './summary-reads.mjs';

export function indicatorState(widget, name) {
  const service = widget.state?.services.find(service => service.name === name), pending = widget.componentCommands.pending(name);
  const groups = componentObservations(widget.observations.values, name);
  const view = compactComponent(service ? { ...service, actions: [] } : service, groups, pending);
  const reasons = [widget.componentCommands.errors.get(name), service?.error, service?.startDisabledReason, widget.readError].filter(Boolean);
  let state = 'unknown', label = 'Не подтверждено';
  const actions = service?.actions ?? [];
  if (pending && !widget.componentCommands.busy.has(name) || actions.some(action => widget.actionCommands.pending(name, action.id) || ['Unknown', 'Waiting'].includes(action.operation?.state))) {
    label = 'Исход команды не подтверждён';
  } else if (service?.state === 'Unknown' || view.status.tone === 'attention') {
    label = 'Не подтверждено';
  } else if (widget.componentCommands.errors.has(name) || service?.error || actions.some(action => action.operation?.state === 'Failed' || widget.actionCommands.errors.has(actionKey(name, action.id)))) {
    state = 'failed'; label = 'Ошибка';
  } else if (actions.some(action => action.operation?.state === 'Running' || action.operation?.state === 'Cancelling')) {
    state = 'building'; label = actions.some(action => action.operation?.state === 'Cancelling') ? 'Отмена пересборки' : 'Пересобирается';
  } else if (actions.some(action => action.operation?.state === 'Reserved' || widget.actionCommands.busy.has(actionKey(name, action.id))) || widget.componentCommands.busy.has(name)) {
    state = 'queued'; label = actions.some(action => action.operation?.state === 'Reserved') ? 'Пересборка в очереди' : 'Отправляем команду';
  } else if (service?.state === 'Starting') {
    state = 'starting'; label = 'Запускается';
  } else if (['Stopping', 'WaitingForLaunch'].includes(service?.state)) {
    state = 'queued'; label = service.state === 'Stopping' ? 'Останавливается' : 'Ожидает запуска';
  } else if (service?.state === 'Running' && service.indicatorOnly) {
    state = 'running'; label = 'Запущен';
  } else if (view.status.tone === 'running') {
    state = 'running'; label = view.shortLabel;
  } else if (view.status.tone === 'error') {
    state = 'failed'; label = view.shortLabel;
  } else if (view.status.tone === 'neutral' && service) {
    state = 'stopped'; label = 'Остановлен';
  }
  return { name, state, label, title: `${name} — ${label}${reasons.length ? '\n' + [...new Set(reasons)].join('\n') : ''}` };
}

export function indicatorSummary(widget) {
  if (widget.indicators || widget.indicatorError) {
    const state = !widget.state || Date.parse(widget.indicators?.observedAt) >= Date.parse(widget.state.observedAt) ? widget.indicators : widget.state;
    widget = { state, readError: widget.indicatorError || widget.readError, commandError: widget.commandError,
      componentCommands: widget.componentCommands, actionCommands: widget.actionCommands, observations: widget.observations, intent: widget.intent };
  }
  const known = [...new Set([...(widget.state?.services.map(service => service.name) ?? []), ...observationNames(widget.observations.values), ...Object.keys(widget.intent?.componentCommands ?? {})])];
  const declaration = widget.state?.launchPresentation ?? [];
  const entries = declaration.length ? declaration : known.map(component => ({ component, infrastructure: false }));
  const indicators = entries.filter(entry => !entry.infrastructure).map(entry => indicatorState(widget, entry.component));
  const infrastructure = entries.filter(entry => entry.infrastructure).map(entry => indicatorState(widget, entry.component));
  const extra = known.filter(name => !entries.some(entry => entry.component === name)).map(name => indicatorState(widget, name));
  const reads = summaryReads(widget.state, widget.readError, widget.observations);
  const warnings = infrastructure.filter(entry => !['running', 'stopped'].includes(entry.state)).map(entry => entry.title);
  warnings.push(...extra.map(entry => 'Дополнительный компонент: ' + entry.title), ...reads.errors, ...reads.warnings);
  if (widget.commandError) warnings.push(widget.commandError);
  return { indicators, warnings, initial: !widget.state && !known.length && !widget.readError };
}
