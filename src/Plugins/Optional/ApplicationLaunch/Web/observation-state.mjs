const contract = 'application-launch-observation-v1';
const samePath = (a, b) => typeof a === 'string' && typeof b === 'string' && a.replaceAll('\\', '/').replace(/\/$/, '').toLowerCase() === b.replaceAll('\\', '/').replace(/\/$/, '').toLowerCase();
const date = value => value == null || typeof value === 'string' && Number.isFinite(Date.parse(value));
const uncertainRun = run => run.active == null || !['building', 'starting', 'ready', 'stopping', 'stopped', 'failed'].includes(run.state);

export function observationOperations(descriptor) {
  return descriptor.api?.contractVersion === '1.0' ? (descriptor.api.operations ?? []).filter(op => op.responseSchema?.properties?.contract?.enum?.includes(contract)) : [];
}
export function observationPath(pluginId, operation, projectId, directory) {
  if (!/^[a-z][a-z0-9-]{1,63}$/.test(pluginId) || operation.method !== 'GET' || operation.readOnly !== true ||
      !['project', 'worktree'].includes(operation.context) || !Array.isArray(operation.parameters) || operation.permissions?.length ||
      typeof operation.path !== 'string' || !operation.path.startsWith('/') || operation.path.startsWith('//') ||
      operation.path.split('/').slice(1).some(part => part !== '{projectId}' && (!/^[a-zA-Z0-9_-][a-zA-Z0-9._-]*$/.test(part) || part === '.' || part === '..')) ||
      operation.path.split('{projectId}').length !== 2)
    throw new Error('Источник объявил неподдержанный read-only контракт наблюдения. Требуется совместимая версия плагина.');
  const directoryParameter = operation.parameters.find(p => p.name === 'directory');
  if (directoryParameter?.location !== 'query' || directoryParameter.schema?.type !== 'string' ||
      operation.parameters.some(p => p.name !== 'directory' && p.name !== 'projectId' && p.required))
    throw new Error('Параметры источника наблюдения несовместимы с worktree.');
  return `/api/plugins/${encodeURIComponent(pluginId)}${operation.path.replace('{projectId}', encodeURIComponent(projectId))}?${new URLSearchParams({ directory })}`;
}
export function validateObservation(value, directory) {
  if (value?.contract !== contract || !samePath(value.worktree, directory) || !['loading', 'ready', 'error', 'unavailable', 'stopped'].includes(value.state) ||
      typeof value.sourceCoverage !== 'string' || typeof value.complete !== 'boolean' || !Number.isSafeInteger(value.sequence) || value.sequence < 0 ||
      !date(value.catalogObservedAt) || !Array.isArray(value.runs) || value.runs.some(run => !run || typeof run.manifestPath !== 'string' ||
        typeof run.state !== 'string' || typeof run.checking !== 'boolean' || ![true, false, null].includes(run.active) ||
        run.component != null && typeof run.component !== 'string' || !date(run.observedAt) || !date(run.checkedAt) || run.active === true && !run.observedAt))
    throw new Error('Адрес или данные фонового наблюдения не подтверждены. Последний успешный снимок сохранён.');
  return value;
}
export function observationNames(sources) {
  return [...new Set(sources.flatMap(source => (source.value?.runs ?? []).map(run => run.component ?? source.names.get(run.manifestPath)).filter(Boolean)))];
}
export function componentObservations(sources, name) {
  return sources.map(source => ({ source, runs: (source.value?.runs ?? []).filter(run => (run.component ?? source.names.get(run.manifestPath)) === name) })).filter(item => item.runs.length);
}
export function observedPresentation({ source, runs }) {
  const uncertain = runs.filter(uncertainRun);
  const active = runs.filter(run => run.active === true);
  const latest = [...runs].sort((a, b) => String(b.updatedAt ?? b.startedAt ?? '').localeCompare(String(a.updatedAt ?? a.startedAt ?? '')))[0];
  const at = runs.map(run => run.observedAt).filter(Boolean).sort().at(-1) ?? null;
  if (source.error || ['error', 'unavailable', 'stopped'].includes(source.value?.state))
    return { label: 'Данные не подтверждены', tone: 'attention', icon: 'cloud_off', at };
  if (uncertain.length) return { label: active.length ? `${active.length} запущено · ${uncertain.length} не подтверждено` : 'Состояние не подтверждено', tone: 'attention', icon: 'warning', at };
  if (active.length > 1) return { label: `Запущено ${active.length} экземпляра`, tone: 'running', icon: 'play_circle', at };
  const current = active[0];
  if (current) return { label: ({ building: 'Собирается', starting: 'Запускается', ready: 'Запущено по реестру', stopping: 'Останавливается' })[current.state] ?? 'Процесс обнаружен', tone: current.state === 'ready' ? 'running' : 'pending', icon: current.state === 'ready' ? 'play_circle' : 'hourglass_top', at };
  return { label: latest?.state === 'failed' ? 'Последняя запись: ошибка' : 'Последняя запись: остановлено', tone: latest?.state === 'failed' ? 'error' : 'neutral', icon: latest?.state === 'failed' ? 'error' : 'stop_circle', at };
}
export function observationStartBlock(sources, name) {
  const groups = componentObservations(sources, name);
  if (groups.some(group => group.runs.some(run => run.active === true || uncertainRun(run))))
    return 'В реестре есть запуск или неподтверждённая попытка. Проверьте её у исходного владельца; новый Start не отправляется.';
  return '';
}
