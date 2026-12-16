// Informational stdout only: never grants permission or changes runtime admission.
export const progressPrefix = 'TG_APPLICATION_PROGRESS=';
export function readProgress(lines) {
  return readProgressHistory(lines).at(-1) ?? null;
}
export function readProgressHistory(lines) {
  const history = [];
  for (const line of lines ?? []) {
    if (typeof line !== 'string' || line.length > 2000 || !line.startsWith(progressPrefix)) continue;
    try {
      const value = JSON.parse(line.slice(progressPrefix.length));
      if (!value || value.version !== 1 || !['working', 'ready', 'failed'].includes(value.state) ||
          typeof value.phase !== 'string' || !/^[a-z][a-z0-9-]{0,47}$/.test(value.phase) ||
          typeof value.message !== 'string' || !value.message.trim() || value.message.length > 240 || /[\u0000-\u001f\u007f]/.test(value.message) ||
          typeof value.at !== 'string' || !/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d{1,7})?(?:Z|[+-]\d{2}:\d{2})$/.test(value.at) || !Number.isFinite(Date.parse(value.at))) continue;
      history.push({ phase: value.phase, state: value.state, message: value.message, at: value.at });
    } catch { /* Ordinary or incomplete output remains available in the full buffer. */ }
  }
  // Output from different child streams can arrive out of order.
  return history.sort((a, b) => Date.parse(a.at) - Date.parse(b.at));
}
export function servicePresentation(service) {
  const progress = readProgress(service.output), alive = service.processIds.length > 0;
  if (service.error || service.state === 'Failed' || progress?.state === 'failed' || !alive && service.exitCode != null && service.exitCode !== 0 && service.state !== 'Stopped')
    return { label: 'Ошибка', progress, active: false, tone: 'error' };
  if (['Stopping', 'Stopped', 'Exited'].includes(service.state) || !alive)
    return { label: null, progress, active: false, tone: 'neutral' };
  if (progress) return { label: progress.state === 'working' ? 'Выполняется скрипт' : progress.state === 'ready' ? 'Скрипт сообщил о готовности' : 'Скрипт сообщил об ошибке', progress, active: true, tone: progress.state === 'failed' ? 'error' : 'neutral' };
  return { label: service.state === 'Running' && !service.ports.length ? 'Процесс запущен' : null, progress: null, active: true, tone: 'neutral' };
}
