import { Reads } from './reads.mjs';

export const taskStatus = { new: 'В очереди', active: 'Назначено', waiting: 'Ожидает ответа', blocked: 'Заблокировано', deferred: 'Отложено', cancelled: 'Отменено', done: 'В main', review: 'Историческая проверка' };
export function dependencyObservation(task) {
  const block = task.block, value = block?.observation;
  if (block?.kind !== 'wish-dependency' || !['Pending', 'Ready'].includes(value?.state) ||
      !Array.isArray(value.pendingIds) || !Array.isArray(value.integratedIds) || !value.checkedAt) return null;
  const ids = [...value.pendingIds, ...value.integratedIds];
  if (!Array.isArray(block.dependsOn) || !ids.length || ids.some(id => !Number.isInteger(id) || !block.dependsOn.includes(id)) ||
      new Set(ids).size !== ids.length || ids.length !== block.dependsOn.length ||
      (value.state === 'Ready') !== (value.pendingIds.length === 0)) return null;
  return value;
}
export function blockSummary(task) {
  const block = task.block, observation = block?.observation;
  if (!block) return 'Причина не опубликована; откройте сессию для проверки.';
  if (observation?.state === 'Unknown') return 'Состояние блокировки не подтверждено';
  if (block.kind === 'wish-dependency') {
    const confirmed = dependencyObservation(task);
    if (!confirmed) return 'Зависимости не подтверждены; обновите владельца очереди';
    return confirmed.state === 'Ready' ? 'Зависимости готовы; проверяется допуск' : `Ожидает ${confirmed.pendingIds.map(id => `№${id}`).join(', ')}`;
  }
  if (observation?.state === 'Acquired') return 'Ресурс получен; ожидает слот исполнителя';
  if (observation?.state === 'Failed') return 'Исходная команда не завершилась успешно';
  if (observation?.state === 'Completed') return 'Команда завершена; проверьте результат';
  const resource = { 'build-test.lock': 'Очередь сборок', 'todograph-update.lock': 'Очередь обновления' }[block.kind];
  if (!resource) return 'Неизвестный вид блокировки; проверьте владельца очереди';
  return Number.isInteger(observation?.position) && observation.position > 0 && Number.isInteger(observation.queuedCount) && observation.queuedCount >= observation.position
    ? `${resource}: ${observation.position} из ${observation.queuedCount}` : `${resource}: позиция не подтверждена`;
}
export function createQueueController({ call, changed, openSession, interval = setInterval, cancelInterval = clearInterval }) {
  let state = { scope: null, data: null, loading: false, error: '', details: {}, operations: {}, dependencyChecks: {}, filter: 'current', offset: 0, selected: 0 };
  let selection = 0;
  let generation = 0, views = 0, previews = 0, summaries = 0, timer, disposed = false;
  let requests = new AbortController();
  let reads = new Reads({ concurrency: 2, waiting: 2, capacity: 24, ttl: 5000 });
  const publish = patch => { state = { ...state, ...patch }; changed(state); };
  const rows = () => (state.data?.tasks ?? []).filter(task => state.filter === 'all' ||
    (state.filter === 'current' ? ['new', 'active', 'waiting', 'blocked', 'deferred'].includes(task.status) : task.status === state.filter));
  const selected = () => rows()[state.selected];
  const errorText = error => error?.data?.reason ?? error?.message ?? 'Источник недоступен. Повторите чтение.';
  const operationKey = (taskId, requestId, scope = state.scope) => `${scope?.location.directory}:${taskId}:${requestId}`;
  const operation = requestId => state.operations[operationKey(selected()?.id, requestId)];
  const capture = requestId => {
    const task = selected(), scope = state.scope;
    if (disposed || !scope || !task?.operationsRequiringInspection?.some(item => item.requestId === requestId)) return;
    const key = operationKey(task.id, requestId);
    if (!state.operations[key] && Object.keys(state.operations).length >= 128) {
      publish({ operationError: 'Достигнут лимит 128 просмотренных операций. Сохраните исходные ID и завершите проверки у владельца очереди; неизвестные записи автоматически не повторяются.' });
      return;
    }
    const originalSelection = selection;
    return { key, task, input: { directory: scope.location.directory, taskId: task.id, requestId }, options: { location: scope.location },
      current: () => !disposed && selection === originalSelection && state.scope === scope && selected()?.id === task.id && selected()?.session === task.session };
  };
  const updateOperation = (target, patch) => {
    if (!disposed) publish({ operations: { ...state.operations, [target.key]: { ...state.operations[target.key], ...patch } } });
  };
  const inspectOperation = async requestId => {
    const target = capture(requestId);
    if (!target || state.operations[target.key]?.busy) return;
    updateOperation(target, { busy: 'inspect', error: '' });
    try {
      // No Reads cache, no old ExpectedRevision, no selection-triggered writes.
      const value = await call('inspectOperation', target.input, target.options);
      if (value.taskId !== target.task.id || value.requestId !== requestId) throw new Error('Ответ относится к другой операции. Повторите чтение.');
      updateOperation(target, { value, busy: '', error: '',
        decision: value.lastResolution ? 'confirmed' : state.operations[target.key]?.decision === 'unconfirmed' ? 'unconfirmed' : '' });
      return target.current() ? value : undefined;
    } catch (error) { updateOperation(target, { busy: '', error: errorText(error) }); }
  };
  const editReason = async (requestId, dialog) => {
    const target = capture(requestId);
    if (!target || state.operations[target.key]?.busy) return;
    updateOperation(target, { busy: 'reason', error: '' });
    try {
      const reason = await dialog.prompt({ title: `Причина решения №${target.task.id} · ${requestId} (до 2000 символов)`, placeholder: 'Почему владелец закрывает прерванную операцию с неизвестным исходом?' });
      if (!target.current() || reason === undefined) return;
      if (!reason.trim() || reason.length > 2000) { updateOperation(target, { error: 'Введите непустую причину до 2000 символов; решение не отправлялось.' }); return; }
      updateOperation(target, { reason });
    } catch (error) { updateOperation(target, { error: `${errorText(error)} Причина не подтверждена; запись не отправлялась.` }); }
    finally { updateOperation(target, { busy: '' }); }
  };
  const resolveInterrupted = async (requestId, dialog) => {
    const target = capture(requestId);
    if (!target || state.operations[target.key]?.busy) return;
    let local = state.operations[target.key];
    if (!local?.value?.canResolve || local.error || ['confirmed', 'unconfirmed'].includes(local.decision)) return;
    if (!local.reason) {
      await editReason(requestId, dialog);
      if (!target.current()) return;
      local = state.operations[target.key];
      if (!local.reason || local.error) return;
    }
    updateOperation(target, { busy: 'confirm' });
    try {
      const confirmed = await dialog.confirm({ title: `Закрыть как прерванную · №${target.task.id}`,
        message: `Исходный ID: ${requestId}\nКоманда: ${local.value.command}\n\nИсторическая полнота scope НЕ доказана. Исход останется Unknown, не PASS и не Quiescent. Решение не остановит процессы, не повторит команду и не изменит статус задачи.\nПричина: ${local.reason}\n\nПодтвердить именно это решение?`,
        label: { confirm: 'Принять неизвестный scope и закрыть', cancel: 'Назад без записи' } });
      if (!confirmed || !target.current()) return;
      updateOperation(target, { busy: 'write', error: '' });
      try {
        const result = await call('resolveInterrupted', { ...target.input, expectedRevision: local.value.revision,
          reason: local.reason, confirmed: true, acceptUnknownScope: true }, target.options);
        updateOperation(target, { decision: result.state === 'confirmed' ? 'confirmed' : 'unconfirmed',
          resolution: result.resolution, value: { ...local.value, canResolve: false }, error: '' });
      } catch (error) {
        // Declared unavailable errors precede dispatch in the owner. Every other
        // failure may have lost a successful response: only inspect, never replay.
        updateOperation(target, { decision: error?.type === 'unavailable' ? '' : 'unconfirmed',
          value: { ...local.value, canResolve: false }, error: `${errorText(error)} Проверить результат по исходному ID; запись не повторять.` });
      }
    } catch (error) { updateOperation(target, { error: `${errorText(error)} Подтверждение не получено; запись не отправлялась.` }); }
    finally { updateOperation(target, { busy: '' }); }
  };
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
      const selectedId = selected()?.id;
      const dependencyChecks = {};
      for (const task of data.tasks) {
        const observation = data.capabilities?.dependencyObservation === 'wish-dependencies-v1' && dependencyObservation(task);
        const previous = state.dependencyChecks[task.id];
        if (observation) dependencyChecks[task.id] = { blockId: task.block.id, observation };
        else if (previous && previous.blockId === task.block?.id) dependencyChecks[task.id] = previous;
      }
      publish({ data, dependencyChecks, loading: false, error: '' });
      const retained = rows().findIndex(task => task.id === selectedId);
      publish({ selected: retained >= 0 ? retained : selectedId != null ? -1 : Math.min(state.selected, Math.max(0, rows().length - 1)) });
      preview();
    } catch (error) {
      if (ownGeneration === generation && !disposed) publish({ loading: false, error: errorText(error) });
    }
  };
  return {
    snapshot: () => state, rows, selected, refresh, operation, inspectOperation, editReason, resolveInterrupted,
    select(scope) {
      if (JSON.stringify(scope) === JSON.stringify(state.scope)) return;
      selection++; reset(); publish({ scope, data: null, loading: false, error: '', details: {}, dependencyChecks: {}, offset: 0, selected: 0 });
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
    choose(index) { selection++; publish({ selected: Math.max(0, Math.min(rows().length - 1, index)) }); preview(); },
    move(delta) { selection++; publish({ selected: Math.max(0, Math.min(rows().length - 1, state.selected + delta)) }); preview(); },
    filter(value) { selection++; publish({ filter: value, selected: 0 }); preview(); },
    page(delta) {
      if (state.loading || (delta > 0 && state.data?.nextOffset == null) || (delta < 0 && !state.offset)) return;
      const offset = delta > 0 ? state.data.nextOffset : Math.max(0, state.offset - 20);
      selection++; reset(); publish({ offset, data: null, details: {}, selected: 0, loading: false, error: '' }); void refresh();
    },
    retryDetail() { if (selected()) void detail(selected()); },
    open: () => openTask(selected()), openTask,
    dispose() {
      disposed = true; reset(); reads.close();
      if (timer) cancelInterval(timer); timer = undefined;
    },
  };
}
