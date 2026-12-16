import { componentSummary } from './summary-state.mjs';
import { observedPresentation } from './observation-state.mjs';

export function compactObservedLabel(view) {
  return ({ 'Запущено по реестру': 'Запущен · реестр', 'Последняя запись: остановлено': 'Запись: остановлен', 'Последняя запись: ошибка': 'Запись: ошибка' })[view.label] ?? view.label;
}
export function compactComponent(managed, groups, pending) {
  const managedPrimary = !!managed && !['NotStarted', 'Stopped', 'Exited'].includes(managed.state);
  const observed = groups.map(group => ({ ...group, presentation: observedPresentation(group) }));
  const status = managedPrimary || !observed.length ? componentSummary(managed) : observed[0].presentation;
  // Only shorten ordinary labels. Error/progress/action precedence remains canonical.
  const shortLabel = managedPrimary || !observed.length
    ? ({ 'Процесс запущен': 'Запущен', 'Не запущено': 'Не запущен', 'Остановлено': 'Остановлен', 'Конфликт порта': 'Порт занят' })[status.label] ?? status.label
    : compactObservedLabel(status);
  const uncertain = managed?.state === 'Unknown' || managed?.state === 'Failed' && !managed.canStart && !managed.canStop;
  const kind = pending?.kind ?? (managed?.canStop ? 'stop' : uncertain ? 'check' : managed?.instanceId ? 'stop' : managed ? 'start' : null);
  return { status, shortLabel, managedPrimary, observed, kind };
}
export function observationFreshness(value) {
  if (!value) return null;
  const times = value.runs.map(run => run.observedAt).filter(Boolean).sort((a, b) => Date.parse(a) - Date.parse(b));
  return { first: times[0] ?? null, last: times.at(-1) ?? null, unconfirmed: value.runs.length - times.length, catalogAt: value.catalogObservedAt };
}
export function groupSummaryNotes(notes) {
  const grouped = new Map();
  for (const note of notes.filter(note => note.message)) {
    const key = JSON.stringify([note.tone ?? 'hint', note.message, !!note.retry]);
    if (!grouped.has(key)) grouped.set(key, { ...note, names: [] });
    const group = grouped.get(key);
    if (!group.names.includes(note.name)) group.names.push(note.name);
  }
  return [...grouped.values()];
}
