import { Reads } from './reads.mjs';
import { compareAnswers } from './answer-time.mjs';

export const taskStatus = { new: 'В очереди', active: 'Назначено', waiting: 'Ожидает ответа', blocked: 'Заблокировано', deferred: 'Отложено', cancelled: 'Отменено', done: 'В main', review: 'Историческая проверка' };
export const taskGroups = ['Назначено', 'Выполняются', 'Ожидают ответа', 'Заблокированы', 'Другие задачи', 'Завершены'];
// Two poll periods; a cached/failed read is never a new confirmation.
export function nativeConfirmed(detail, now) {
  const age = now - Date.parse(detail?.value?.observedAt);
  return !detail?.error && Number.isFinite(age) && age >= 0 && age <= 30000;
}
export function taskGroup(task, detail, now, queueError = '') {
  if (task.status === 'done') return 5;
  if (task.status === 'blocked') return 3;
  if (task.status === 'waiting') return 2;
  if (task.status !== 'active') return 4;
  // Preserve the installed 0.3.11 assignment group without claiming execution.
  if (queueError || !nativeConfirmed(detail, now)) return 0;
  if (detail.value.forms?.length || detail.value.permissions?.length) return 2;
  return detail.value.state === 'running' ? 1 : 0;
}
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
// Presentation only: use the owner's confirmed pending edges on this bounded
// page. Never resolve dependencies, inspect Git or infer missing/Unknown edges.
export function orderBlocked(tasks) {
  const remaining = [...tasks], ordered = [], ids = new Set(tasks.map(task => task.id));
  while (remaining.length) {
    const index = remaining.findIndex(task => !(dependencyObservation(task)?.pendingIds ?? [])
      .some(id => ids.has(id)));
    // Inconsistent/cyclic evidence must not produce an invented partial order.
    if (index < 0) return tasks;
    const [task] = remaining.splice(index, 1);
    ids.delete(task.id); ordered.push(task);
  }
  return ordered;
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
const characters = new Intl.Segmenter('ru', { granularity: 'grapheme' });
export function compactText(value) {
  const text = String(value ?? '').replace(/\s+/gu, ' ').trim();
  let result = '', count = 0;
  for (const { segment } of characters.segment(text)) {
    if (count++ === 40) return `${result}…`;
    result += segment;
  }
  return result;
}
// Read-only presentation of confirmed pending edges, across loaded pages and
// regardless of the visible filter. Never parse reasons or infer missing edges.
export function dependencyChain(task, byId, capability) {
  if (capability !== 'wish-dependencies-v1' || dependencyObservation(task)?.state !== 'Pending') return '';
  let remaining = 64;
  const walk = (item, path) => {
    if (remaining-- <= 0 || path.length >= 16) return '…';
    const label = `№${item.id}`;
    if (path.includes(item.id)) return `${label} ↻`;
    if (!['blocked', 'waiting', 'deferred'].includes(item.status) || item.block?.kind !== 'wish-dependency') return label;
    const observation = dependencyObservation(item);
    if (!observation) return `${label} → ?`;
    if (observation.state === 'Ready') return label;
    const branches = [];
    for (const id of observation.pendingIds) {
      if (remaining <= 0) { branches.push('…'); break; }
      const next = byId.get(id);
      branches.push(next ? walk(next, [...path, item.id]) : `№${id} → ?`);
      // Missing rows also consume the shared expansion budget.
      if (!next) remaining--;
    }
    return `${label} → ${branches.length === 1 ? branches[0] : `[${branches.join('; ')}]`}`;
  };
  return walk(task, []);
}
export function createQueueController({ call, changed, openSession, interval = setInterval, cancelInterval = clearInterval, now = Date.now }) {
  let state = { scope: null, data: null, loading: false, error: '', details: {}, answers: {}, operations: {}, dependencyChecks: {}, filter: 'all', offset: 0, selected: 0, now: now() };
  let answerPass;
  let taskOffsets = new Map();
  let selection = 0;
  let generation = 0, views = 0, previews = 0, summaries = 0, timer, disposed = false;
  let requests = new AbortController();
  let reads = new Reads({ concurrency: 2, waiting: 2, capacity: 24, ttl: 5000 });
  const group = task => taskGroup(task, state.details[task.id], state.now,
    nativeConfirmed({ value: state.data, error: state.error }, state.now) ? '' : 'queue unconfirmed');
  const publish = patch => {
    const selectedId = selected()?.id;
    state = { ...state, ...patch, now: now() };
    if (!Object.hasOwn(patch, 'selected') && selectedId != null) {
      state.selected = rows().findIndex(task => task.id === selectedId);
    }
    changed(state);
  };
  const rows = () => {
    const tasks = (state.data?.tasks ?? []).filter(task => state.filter === 'all' ||
      (state.filter === 'current' ? ['new', 'active', 'waiting', 'blocked', 'deferred'].includes(task.status) : task.status === state.filter))
      .sort((left, right) => group(left) - group(right) || compareAnswers(left, right, state.answers, state.now));
    if (state.data?.capabilities?.dependencyObservation !== 'wish-dependencies-v1') return tasks;
    const blocked = orderBlocked(tasks.filter(task => group(task) === 3));
    let index = 0;
    return tasks.map(task => group(task) === 3 ? blocked[index++] : task);
  };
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
    const ownGeneration = generation, scope = state.scope, offset = taskOffsets.get(task.id) ?? 0;
    publish({ details: { ...state.details, [task.id]: { ...state.details[task.id], loading: true } } });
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
  const answerPreview = () => {
    if (!summaries || !state.scope || disposed || answerPass?.generation === generation) return;
    const pass = answerPass = { generation }, scope = state.scope;
    // At most two workers, no per-row promises or transcript pagination. The
    // source list already belongs to this view; reads publish independently.
    const tasks = rows().filter(task => task.session); let cursor = 0;
    const worker = async () => {
      while (!disposed && pass.generation === generation && summaries && cursor < tasks.length) {
        const task = tasks[cursor++], offset = taskOffsets.get(task.id) ?? 0;
        if (!rows().some(row => row.id === task.id && row.session === task.session)) continue;
        try {
          const value = await call('answerTime', { directory: scope.location.directory, taskId: task.id, offset }, { location: scope.location, signal: requests.signal });
          if (disposed || generation !== pass.generation) return;
          if (value.sessionID !== task.session) throw new Error('Ответ относится к другой сессии.');
          publish({ answers: { ...state.answers, [task.id]: { sessionID: task.session, value, error: '' } } });
        } catch (error) {
          if (disposed || generation !== pass.generation) return;
          publish({ answers: { ...state.answers, [task.id]: { ...state.answers[task.id], sessionID: task.session, error: errorText(error) } } });
        }
      }
    };
    void Promise.all(Array.from({ length: Math.min(2, tasks.length) }, worker)).finally(() => { if (answerPass === pass) answerPass = undefined; });
  };
  const preview = () => {
    answerPreview();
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
      // The owner returns bounded pages, newest first. Read one at a time and
      // publish each immediately: Done history must not depend on a hidden filter
      // or happen to fit in the first page. No fan-out or native history previews.
      let offset = 0, tasks = new Map(), offsets = new Map(), observedAt;
      do {
        const page = await call('status', { directory: scope.location.directory, offset }, { location: scope.location, signal: requests.signal });
        if (ownGeneration !== generation || disposed) return;
        const total = page.total ?? (page.nextOffset == null ? page.tasks?.length : undefined);
        if (!Array.isArray(page.tasks) || page.tasks.length > 20 || !Number.isSafeInteger(total) || total < 0 ||
            (page.nextOffset != null && (!Number.isSafeInteger(page.nextOffset) || page.nextOffset <= offset || page.nextOffset > 100000 || page.nextOffset >= total)))
          throw new Error('Неверная страница очереди. Повторите чтение владельца.');
        observedAt ??= page.observedAt;
        for (const task of page.tasks) { tasks.set(task.id, task); offsets.set(task.id, offset); }
        const complete = page.nextOffset == null;
        // Keep last-good older rows during refresh, never replace selected details
        // with another task while an older page is still in flight.
        const merged = new Map(complete ? [] : (state.data?.tasks ?? []).map(task => [task.id, task]));
        for (const [id, task] of tasks) merged.set(id, task);
        taskOffsets = complete ? offsets : new Map([...taskOffsets, ...offsets]);
        const data = { ...page, total, observedAt, tasks: [...merged.values()], loaded: tasks.size, nextOffset: null };
        const dependencyChecks = {};
        for (const task of data.tasks) {
          const observation = data.capabilities?.dependencyObservation === 'wish-dependencies-v1' && dependencyObservation(task);
          const previous = state.dependencyChecks[task.id];
          if (observation) dependencyChecks[task.id] = { blockId: task.block.id, observation };
          else if (previous && previous.blockId === task.block?.id) dependencyChecks[task.id] = previous;
        }
        const answers = complete ? Object.fromEntries(Object.entries(state.answers).filter(([id, entry]) => tasks.get(Number(id))?.session === entry.sessionID)) : state.answers;
        publish({ data, answers, dependencyChecks, loading: !complete, error: '' });
        if (offset === 0 || complete) preview();
        offset = page.nextOffset;
      } while (offset != null && ownGeneration === generation && !disposed);
    } catch (error) {
      if (ownGeneration === generation && !disposed) publish({ loading: false, error: errorText(error) });
    }
  };
  return {
    snapshot: () => state, rows, selected, refresh, group, operation, inspectOperation, editReason, resolveInterrupted,
    select(scope) {
      if (JSON.stringify(scope) === JSON.stringify(state.scope)) return;
      selection++; reset(); taskOffsets = new Map(); publish({ scope, data: null, loading: false, error: '', details: {}, answers: {}, dependencyChecks: {}, offset: 0, selected: 0 });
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
    retryDetail() { if (selected()) void detail(selected()); },
    open: () => openTask(selected()), openTask,
    dispose() {
      disposed = true; reset(); reads.close();
      if (timer) cancelInterval(timer); timer = undefined;
    },
  };
}
