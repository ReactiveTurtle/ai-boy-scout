import { validateSummaryState } from './summary-state.mjs';

// Leave connections for the catalog, observations and an explicitly opened panel.
const waiting = [];
let active = 0;
function pump() {
  while (active < 3 && waiting.length) {
    const item = waiting.shift();
    item.signal.removeEventListener('abort', item.cancel);
    active++;
    item.run().then(item.resolve, item.reject).finally(() => { active--; pump(); });
  }
}
export function readIndicators(widget, directory, signal) {
  const url = `${widget.endpoint}/indicators?${new URLSearchParams({ directory })}`;
  return new Promise((resolve, reject) => {
    signal.throwIfAborted();
    if (waiting.length >= 48) throw new Error('Проверка запусков задерживается. Повторим автоматически.');
    const item = { signal, resolve, reject, async run() {
      const data = await widget.request(url, { signal, cache: 'no-store' });
      // Only presentation fields are projected. These never enter the controls' state.
      const services = data.services.map(row => ({ name: row.name, state: row.state,
        actions: row.actions.map(action => ({ id: action.id, operation: action.state ? { state: action.state } : null })) }));
      if (!Array.isArray(data.launchPresentation) || typeof data.directory !== 'string' ||
          typeof data.observedAt !== 'string' || !Number.isFinite(Date.parse(data.observedAt)) ||
          services.some(s => typeof s.name !== 'string' || typeof s.state !== 'string')) throw new Error('Не удалось прочитать статусы. Откройте панель запуска.');
      return validateSummaryState({ directory: data.directory, observedAt: data.observedAt, launchPresentation: data.launchPresentation,
        canStart: false, services: services.map(s => ({ ...s, indicatorOnly: true, processIds: [], ports: [], output: [] })) }, directory);
    }};
    item.cancel = () => { const i = waiting.indexOf(item); if (i >= 0) waiting.splice(i, 1); reject(signal.reason); };
    signal.addEventListener('abort', item.cancel, { once: true });
    waiting.push(item); pump();
  });
}
