import { Reads } from './reads.mjs';

export const taskStatus = { new: 'В очереди', active: 'Назначено', waiting: 'Ожидает ответа', blocked: 'Заблокировано', deferred: 'Отложено', cancelled: 'Отменено', done: 'В main', review: 'Историческая проверка' };
export const taskGroups = ['Выполняются', 'Ожидают ответа', 'Заблокированы', 'Другие задачи'];
// Two poll periods; a cached/failed read is never a new confirmation.
export function nativeConfirmed(detail, now) {
  const age = now - Date.parse(detail?.value?.observedAt);
  return !detail?.error && Number.isFinite(age) && age >= 0 && age <= 30000;
}
export function taskGroup(task, detail, now, queueError = '') {
  if (task.status === 'blocked') return 2;
  if (task.status === 'waiting') return 1;
  if (task.status !== 'active' || queueError || !nativeConfirmed(detail, now)) return 3;
  if (detail.value.forms?.length || detail.value.permissions?.length) return 1;
  return detail.value.state === 'running' ? 0 : 3;
}
export function blockSummary(task) {
  const block = task.block, observation = block?.observation;
  if (!block) return 'Причина не опубликована; откройте сессию для проверки.';
  if (observation?.state === 'Unknown') return 'Состояние блокировки не подтверждено';
  if (block.kind === 'wish-dependency') return observation?.state === 'Ready' ? 'Зависимости готовы; проверяется допуск' : `Ожидает ${block.dependsOn?.map(id => `№${id}`).join(', ') || 'проверки зависимостей'}`;
  if (observation?.state === 'Acquired') return 'Ресурс получен; ожидает слот исполнителя';
  if (observation?.state === 'Failed') return 'Исходная команда не завершилась успешно';
  if (observation?.state === 'Completed') return 'Команда завершена; проверьте результат';
  const resource = { 'build-test.lock': 'Очередь сборок', 'todograph-update.lock': 'Очередь обновления' }[block.kind];
  if (!resource) return 'Неизвестный вид блокировки; проверьте владельца очереди';
  return Number.isInteger(observation?.position) && observation.position > 0 && Number.isInteger(observation.queuedCount) && observation.queuedCount >= observation.position
    ? `${resource}: ${observation.position} из ${observation.queuedCount}` : `${resource}: позиция не подтверждена`;
}
export function createQueueController({ call, changed, openSession, interval = setInterval, cancelInterval = clearInterval, now = Date.now }) {
  let state = { scope: null, data: null, loading: false, error: '', details: {}, filter: 'current', offset: 0, selected: 0, now: now() };
  let generation = 0, views = 0, previews = 0, summaries = 0, timer, disposed = false;
  let requests = new AbortController();
  let reads = new Reads({ concurrency: 2, waiting: 2, capacity: 24, ttl: 5000 });
  const group = task => taskGroup(task, state.details[task.id], state.now, state.error);
  const publish = patch => {
    const selectedId = selected()?.id;
    state = { ...state, ...patch, now: now() };
    if (!Object.hasOwn(patch, 'selected') && selectedId != null) {
      state.selected = rows().findIndex(task => task.id === selectedId);
    }
    changed(state);
  };
  const rows = () => (state.data?.tasks ?? []).filter(task => state.filter === 'all' ||
    (state.filter === 'current' ? ['new', 'active', 'waiting', 'blocked', 'deferred'].includes(task.status) : task.status === state.filter))
    .sort((left, right) => group(left) - group(right) || right.id - left.id);
  const selected = () => rows()[state.selected];
  const errorText = error => error?.data?.reason ?? error?.message ?? 'Источник недоступен. Повторите чтение.';
  const reset = () => {
    generation++; requests.abort(); reads.close(); requests = new AbortController();
    reads = new Reads({ concurrency: 2, waiting: 2, capacity: 24, ttl: 5000 });
  };
  const detail = async task => {
    if (!task?.session || !state.scope || disposed) return;
    const ownGeneration = generation, scope = state.scope, offset = state.offset;
    publish({ details: { ...state.details, [task.id]: { ...state.details[task.id], loading: true, error: '' } } });
    try {
      const value = await reads.get(`${scope.sessionID}:${task.id}`, signal =>
        call('detail', { directory: scope.location.directory, taskId: task.id, offset }, { location: scope.location, signal }));
      if (ownGeneration !== generation || disposed) return;
      publish({ details: { ...state.details, [task.id]: { value, loading: false, error: '' } } });
      return value;
    } catch (error) {
      if (ownGeneration === generation && !disposed)
        publish({ details: { ...state.details, [task.id]: { ...state.details[task.id], loading: false, error: errorText(error) } } });
    }
  };
  const preview = () => {
    const targets = new Map();
    if (previews && selected()) targets.set(selected().id, selected());
    if (summaries) for (const task of (state.data?.tasks ?? []).filter(task => task.status === 'active').slice(0, 3)) targets.set(task.id, task);
    const tasks = [...targets.values()]; let cursor = 0; const ownGeneration = generation;
    const worker = async () => { while (!disposed && ownGeneration === generation && cursor < tasks.length) await detail(tasks[cursor++]); };
    void Promise.all(Array.from({ length: Math.min(2, tasks.length) }, worker));
  };
  const openTask = async task => {
    const ownGeneration = generation;
    const value = await detail(task);
    if (value && ownGeneration === generation && !disposed) openSession(value.sessionID);
  };
  const refresh = async () => {
    if (!state.scope || state.loading || disposed) return;
    const ownGeneration = generation, scope = state.scope;
    publish({ loading: true });
    try {
      const data = await call('status', { directory: scope.location.directory, offset: state.offset }, { location: scope.location, signal: requests.signal });
      if (ownGeneration !== generation || disposed) return;
      publish({ data, loading: false, error: '' });
      preview();
    } catch (error) {
      if (ownGeneration === generation && !disposed) publish({ loading: false, error: errorText(error) });
    }
  };
  return {
    snapshot: () => state, rows, selected, refresh, group,
    select(scope) {
      if (JSON.stringify(scope) === JSON.stringify(state.scope)) return;
      reset(); publish({ scope, data: null, loading: false, error: '', details: {}, offset: 0, selected: 0 });
      // One initial read enables menu entry + local retry even while sidebar is hidden.
      if (scope) void refresh();
    },
    attach(previewDetails = false) {
      views++; if (previewDetails === true) previews++; if (previewDetails === 'summary') summaries++;
      if (!timer) timer = interval(() => void refresh(), 15000);
      if (previewDetails) preview();
      let detached = false;
      return () => {
        if (detached) return; detached = true;
        views--; if (previewDetails === true) previews--; if (previewDetails === 'summary') summaries--;
        if (!views && timer) { cancelInterval(timer); timer = undefined; }
      };
    },
    choose(index) { publish({ selected: Math.max(0, Math.min(rows().length - 1, index)) }); preview(); },
    move(delta) { publish({ selected: Math.max(0, Math.min(rows().length - 1, state.selected + delta)) }); preview(); },
    filter(value) { publish({ filter: value, selected: 0 }); preview(); },
    page(delta) {
      if (state.loading || (delta > 0 && state.data?.nextOffset == null) || (delta < 0 && !state.offset)) return;
      const offset = delta > 0 ? state.data.nextOffset : Math.max(0, state.offset - 20);
      reset(); publish({ offset, data: null, details: {}, selected: 0, loading: false, error: '' }); void refresh();
    },
    retryDetail() { if (selected()) void detail(selected()); },
    open: () => openTask(selected()), openTask,
    dispose() {
      disposed = true; reset(); reads.close();
      if (timer) cancelInterval(timer); timer = undefined;
    },
  };
}
