import { observationFreshness } from './compact-summary.mjs';

// One presentation; controllers/ownership/commands remain independent. A slow
// source never hides a ready component or discards last-good data.
export function summaryReads(state, readError, observations) {
  const sources = observations?.values ?? [], errors = [], warnings = [], times = [];
  const add = (list, value) => { if (typeof value === 'string' && value.trim() && !list.includes(value.trim())) list.push(value.trim()); };
  const time = value => { if (typeof value === 'string' && Number.isFinite(Date.parse(value))) times.push(value); };
  add(errors, readError); add(errors, observations?.error); time(state?.observedAt);
  for (const source of sources) {
    const label = source.label || 'Источник состояния', problem = source.error || source.value?.error;
    if (problem) add(errors, `${label}: ${problem}`);
    else if (source.available === false || ['error', 'unavailable', 'stopped'].includes(source.value?.state))
      add(errors, `${label}: состояние приложений не подтверждено. Проверьте подключение источника.`);
    const freshness = observationFreshness(source.value);
    time(freshness?.first); time(freshness?.last);
    if (freshness?.unconfirmed) add(warnings, `${label}: есть запуски без подтверждённого состояния.`);
    if (source.value?.runs.some(run => !run.component && !source.names?.has(run.manifestPath)))
      add(warnings, `${label}: для части запусков ещё не установлено имя приложения.`);
  }
  times.sort((a, b) => Date.parse(a) - Date.parse(b));
  return { errors, warnings, first: times[0] ?? null, last: times.at(-1) ?? null,
    pending: !!observations?.discovering && !observations?.discovered || sources.some(source => !source.value && source.reading || source.value?.state === 'loading'),
    busy: !!observations?.discovering || sources.some(source => source.reading) };
}
