import { Plugin } from '@opencode/plugin/tui';
import { createEffect, createMemo, createSignal, For, onCleanup, Show, untrack } from 'solid-js';
import deployment from '../deployment.json';
import { Wishes } from './rpc.mjs';
import { createQueueController, taskStatus, blockSummary, dependencyObservation, dependencyChain, compactText, taskGroups, nativeConfirmed } from './tui-controller.mjs';

const normalize = (value: string = '') => value.replaceAll('\\', '/').replace(/\/$/, '').toLowerCase();
const panelName = 'boy-scout-wishes.queue';
const nativeStateText = (value: string) => ({ running: 'выполняется', idle: 'не выполняется' }[value] ?? 'Unknown');
// The same registration is used by the real plugin and owned-client fixtures.
// Decisions use only the addressed owner RPC, never a fixture option or shell.
export function setupQueueUi(ctx) {
  // 2.2.7 may omit server options in the TUI; deployment is explicit installer data,
  // not a guessed directory or another registry of tasks/sessions.
  const root = String(ctx.options.repositoryRoot ?? deployment.repositoryRoot);
  const [state, setState] = createSignal<any>();
  const preserveViews = new Set<() => void>();
  // Presentation state only: survives a Sidebar remount in this TUI, not a
  // second task store or an unbounded history of renderables/DTOs.
  type Viewport = { scrollTop: number, anchors: { id: number, top: number }[] };
  const viewports = new Map<string, Viewport>();
  const controller = createQueueController({
    call: (method, input, options) => ctx.client.rpc(Wishes)[method](input, options),
    changed: value => { untrack(() => { for (const preserve of preserveViews) preserve(); }); setState(value); },
    openSession: sessionID => {
      if (!ctx.ui.tabs.focus(sessionID)) ctx.ui.router.navigate({ type: 'session', sessionID });
    },
  });
  setState(controller.snapshot());
  const rows = () => { state(); return controller.rows(); };
  // Keep the mounted row (and scroll geometry) when a poll replaces DTO objects.
  const rowIds = createMemo(() => rows().map(task => task.id));
  const taskById = createMemo(() => new Map<number, any>((state().data?.tasks ?? []).map(task => [task.id, task])));
  const chain = task => dependencyChain(task, taskById(), state().data?.capabilities?.dependencyObservation);
  const group = task => { state(); return controller.group(task); };
  const queueConfirmed = () => nativeConfirmed({ value: state().data, error: state().error }, state().now);
  const scope = () => {
    const route = ctx.ui.router.current();
    if (route.type !== 'session') return null;
    const session = ctx.data.session.get(route.sessionID);
    const project = session && ctx.data.project.get(session.projectID);
    if (!root || normalize(project?.canonical) !== normalize(root) || !session?.location?.directory) return null;
    return { sessionID: session.id, location: session.location };
  };
  let queueBox: any;
  const open = () => {
    if (!scope()) return;
    ctx.ui.panel.close();
    if (!queueBox) ctx.keymap.dispatch('session.sidebar.toggle');
    queueMicrotask(() => {
      if (queueBox) queueBox.focus();
      else ctx.ui.toast.show({ message: 'Правая боковая панель недоступна. Включите её командой Toggle sidebar в палитре OpenCode.', variant: 'warning' });
    });
  };
  const showDetails = () => { if (scope() && controller.selected()) ctx.ui.panel.open(panelName); };
  const text = ctx.theme.text.base;
  const muted = ctx.theme.text.muted;
  const info = ctx.theme.text.feedback.info.base;
  const warning = ctx.theme.text.feedback.warning.base;
  const success = ctx.theme.text.feedback.success.base;
  const errorColor = ctx.theme.text.feedback.error.base;
  const statusColor = (status: string) => ({ active: info, waiting: warning, blocked: errorColor, deferred: muted, cancelled: muted, done: success, review: muted, new: text }[status] ?? text);
  function Lifecycle() {
    createEffect(() => controller.select(scope()));
    ctx.keymap.layer(() => ({ mode: 'global', commands: [{
      id: 'boy-scout-wishes.open', title: 'Очередь задач boy-scout (wishes)', group: 'Проект',
      palette: true, slash: { name: 'wishes' }, enabled: () => !!scope(), run: open,
    }] }));
    return null;
  }
  function Sidebar(props: { sessionID: string }) {
    let list: any, ownBox: any;
    const rowNodes = new Map<number, any>();
    let releaseAnchor: (() => void) | undefined;
    let restoring = false, savedView: Viewport | undefined;
    const viewKey = () => {
      const directory = ctx.data.session.get(props.sessionID)?.location?.directory;
      return directory ? JSON.stringify([directory, props.sessionID, state().filter]) : undefined;
    };
    const cancelAnchor = () => { releaseAnchor?.(); releaseAnchor = undefined; };
    const takeControl = () => { restoring = false; savedView = undefined; cancelAnchor(); };
    const rememberView = () => {
      if (restoring || !list || list.isDestroyed) return;
      const ids = rowIds(), top = list.viewport.screenY, bottom = top + list.viewport.height;
      // Geometry is in row order. Find the first intersecting row without
      // scanning the complete history on every wheel/frame.
      let low = 0, high = ids.length;
      while (low < high) {
        const mid = (low + high) >>> 1, node = rowNodes.get(ids[mid]);
        if (node && node.screenY + node.height <= top) low = mid + 1;
        else high = mid;
      }
      const anchors: Viewport['anchors'] = [];
      for (let index = low; index < ids.length && anchors.length < 32; index++) {
        const node = rowNodes.get(ids[index]);
        if (!node || node.isDestroyed || node.screenY >= bottom) break;
        if (node.height > 0) anchors.push({ id: ids[index], top: node.screenY - top });
      }
      if (!anchors.length) return; // A transient empty/loading frame is not a new reading position.
      const key = viewKey();
      if (!key) return;
      viewports.delete(key);
      viewports.set(key, { scrollTop: list.scrollTop, anchors });
      if (viewports.size > 32) {
        const oldest = viewports.keys().next().value;
        if (oldest !== undefined) viewports.delete(oldest);
      }
    };
    const restoreView = () => {
      if (!restoring || !list || list.isDestroyed) return;
      if (!savedView) { revealSelection(); return; }
      const anchor = savedView.anchors.find(item => {
        const node = rowNodes.get(item.id);
        return node && !node.isDestroyed;
      });
      // Pagination may not have reached the saved task yet. A partial failure
      // also retains this target for retry, not a clamped first-page position.
      if (!anchor && (state().loading || state().data?.loaded < state().data?.total)) return;
      const previous = savedView;
      takeControl();
      if (anchor) {
        const node = rowNodes.get(anchor.id);
        list.scrollBy(node.screenY - list.viewport.screenY - anchor.top);
      } else list.scrollTo(previous.scrollTop); // All visible IDs removed: native clamps, no invented selection.
    };
    const preserve = () => {
      if (!list || list.isDestroyed) return;
      if (restoring) { list.afterLayout(restoreView); return; }
      // These memoized IDs still describe the painted state; the controller
      // already holds its next DTO/order when it invokes changed().
      const current = rowIds();
      const inView = node => node && node.screenY < list.viewport.screenY + list.viewport.height &&
        node.screenY + node.height > list.viewport.screenY;
      // The reader may have wheeled away from selection. Hold what they are
      // reading, not an offscreen selected row. Only our own nodes are inspected.
      const selected = rowNodes.get(current[state().selected]);
      const node = inView(selected) ? selected : current.map(id => rowNodes.get(id)).find(inView);
      if (!node) return;
      const id = current.find(id => rowNodes.get(id) === node);
      const top = node.screenY - list.viewport.screenY;
      cancelAnchor();
      const release = releaseAnchor = list.anchor(node);
      list.afterLayout(() => {
        // A keyed Solid reorder can temporarily detach the node, ending its
        // native anchor. Restore by ID against the final layout before paint.
        // Explicit navigation or a newer publication cancels this callback.
        if (releaseAnchor !== release) return;
        release(); releaseAnchor = undefined;
        const current = rowNodes.get(id);
        if (current && !current.isDestroyed) list.scrollBy(current.screenY - list.viewport.screenY - top);
      });
    };
    preserveViews.add(preserve);
    onCleanup(() => { preserveViews.delete(preserve); takeControl(); if (queueBox === ownBox) queueBox = undefined; });
    const visible = () => scope()?.sessionID === props.sessionID;
    createEffect(() => {
      const current = rows();
      for (const id of rowNodes.keys()) if (!current.some(task => task.id === id)) rowNodes.delete(id);
    });
    const revealSelection = () => {
      takeControl();
      const id = controller.selected()?.id;
      // Native nearest scrolling reapplies after layout, including reordering
      // and variable-height rows. Polling alone never invokes selection reveal.
      if (id != null && list && !list.isDestroyed) list.scrollChildIntoView(`wish-${id}`);
    };
    const move = delta => { controller.move(delta); revealSelection(); };
    createEffect(() => {
      if (!visible()) return;
      const detach = controller.attach('summary'); onCleanup(detach);
    });
    const filter = async () => {
      const value = await ctx.ui.dialog.select({ title: 'Показать задачи', current: state().filter,
        options: [{ title: 'Все задачи', value: 'all' }, { title: 'Текущие', value: 'current' },
          ...Object.entries(taskStatus).map(([value, title]) => ({ title, value }))] });
      if (value) { controller.filter(value); revealSelection(); }
      queueBox?.focus();
    };
    ctx.keymap.layer(() => ({ enabled: () => visible() && !!ownBox, target: () => ownBox, commands: [
      { id: 'boy-scout-wishes.down', bind: 'down', run: () => move(1) },
      { id: 'boy-scout-wishes.up', bind: 'up', run: () => move(-1) },
      { id: 'boy-scout-wishes.enter', bind: 'enter', run: showDetails },
      { id: 'boy-scout-wishes.filter', bind: 'a', run: filter },
      { id: 'boy-scout-wishes.refresh', bind: 'r', run: () => void controller.refresh() },
      { id: 'boy-scout-wishes.blur', bind: 'escape', run: () => queueBox?.blur() },
    ] }));
    return <Show when={visible()}><box ref={node => { ownBox = queueBox = node; }} focusable={true} flexDirection="column" marginTop={1}
      onMouseDown={() => { takeControl(); queueBox?.focus(); }}>
      <text fg={text}><b>Очередь задач</b></text>
      <Show when={state().data} fallback={<text fg={state().error ? errorColor : muted}>{state().error || '◌ Чтение очереди'}</text>}>
        <text fg={muted}>{`Проверено ${new Date(state().data.observedAt).toLocaleTimeString()}`}</text>
        <text fg={muted}>В группах: старые ответы выше</text>
        <text fg={info} onMouseDown={event => { event.stopPropagation(); void filter(); }}>{`Фильтр: ${state().filter === 'current' ? 'Текущие' : state().filter === 'all' ? 'Все' : taskStatus[state().filter]} · a`}</text>
        <scrollbox ref={node => { list = node; const key = viewKey(); savedView = key ? viewports.get(key) : undefined; restoring = true; node.afterLayout(restoreView); }} height={22} focusable={false}
          renderAfter={() => untrack(rememberView)} onMouseScroll={takeControl}>
          <Show when={!rows().length}><text fg={muted}>{state().loading ? '◌ Чтение истории очереди' : 'Нет задач. Смените фильтр.'}</text></Show>
          <For each={rowIds()}>{(id, index) => { const task = () => taskById().get(id); return <box ref={node => { rowNodes.set(id, node); }} id={`wish-${id}`} flexDirection="column">
            <Show when={index() === 0 || group(rows()[index() - 1]) !== group(task())}>
              <text fg={muted}><b>{taskGroups[group(task())]}</b></text>
            </Show>
            <box flexDirection="column" marginBottom={1}
            backgroundColor={state().selected === index() ? ctx.theme.background.raised.high : undefined}
            onMouseDown={event => { if (event.button === 0) { event.preventDefault(); event.stopPropagation(); controller.choose(index()); showDetails(); } }}>
            <text fg={statusColor(task().status)}>{`${state().selected === index() ? '▶ ' : ''}№${id} · ${taskStatus[task().status] ?? task().status}`}</text>
              <text fg={text}>{compactText(task().title)}</text>
             <Show when={task().session}>
               <text fg={muted}>{state().answers[id]?.sessionID === task().session && !state().answers[id]?.error && nativeConfirmed(state().answers[id], state().now) && state().answers[id]?.value?.lastAnswerAt
                 ? `Ответ: ${new Date(state().answers[id].value.lastAnswerAt).toLocaleString()}`
                 : 'Время ответа: не подтверждено · r'}</text>
             </Show>
            <Show when={['Prepared', 'Sending', 'Unknown'].includes(task().resumeDelivery?.state)}>
              <text fg={warning}>{`Доставка продолжения: ${{ Prepared: 'подготовлена', Sending: 'отправляется', Unknown: 'Unknown' }[task().resumeDelivery.state]} · проверьте подробности`}</text>
            </Show>
             <Show when={task().status === 'blocked'}>
               <Show when={!queueConfirmed()}><text fg={warning}>Последние данные · r Повторить чтение</text></Show>
               <text fg={errorColor}>{compactText(chain(task()) || blockSummary(task()))}</text>
               <Show when={task().block?.reason}><text fg={muted}>{compactText(task().block.reason)}</text></Show>
            </Show>
            <Show when={task().status === 'active'}>
              <Show when={state().details[id]?.error}><text fg={warning}>Сессия: Unknown · повторите в подробностях</text></Show>
              <text fg={muted}>{state().details[id]?.value ? `${!queueConfirmed() || !nativeConfirmed(state().details[id], state().now) ? 'Последнее подтверждение' : 'Сессия'}: ${nativeStateText(state().details[id].value.state)} · ${new Date(state().details[id].value.observedAt).toLocaleTimeString()}` : 'Сессия: Unknown · активность не проверена'}</text>
              <Show when={state().details[id]?.value && !state().details[id]?.error && !nativeConfirmed(state().details[id], state().now)}><text fg={warning}>Сессия: Unknown · активность устарела · r Повторить чтение</text></Show>
            </Show>
          </box></box>; }}</For>
        </scrollbox>
        <text fg={muted}>{`Прочитано ${state().data.loaded} / ${state().data.total}${state().loading ? ' · ◌ Чтение истории' : ''}`}</text>
      </Show>
      <text fg={info} onMouseDown={open}>Выбрать задачу /wishes</text>
      <text fg={muted}>↑↓ Выбор · Enter Подробности</text>
      <text fg={info} onMouseDown={() => void controller.refresh()}>r Повторить чтение</text>
      <Show when={state().error && state().data}><text fg={errorColor}>Ошибка чтения · {state().error}</text></Show>
      <Show when={state().data && !state().error && !queueConfirmed()}><text fg={warning}>Очередь устарела · r Повторить чтение</text></Show>
    </box></Show>;
  }
  function QueuePanel(props: { panel: any }) {
    const visible = () => props.panel.name === panelName && scope()?.sessionID === props.panel.sessionID;
    createEffect(() => { if (visible()) { const detach = controller.attach(true); onCleanup(detach); } });
    const operationAction = async (action: string) => {
      const task = controller.selected();
      const originalScope = controller.snapshot().scope;
      const operations = task?.operationsRequiringInspection ?? [];
      const requestId = operations.length === 1 ? operations[0].requestId : await ctx.ui.dialog.select({
        title: `Исходная операция · №${task?.id}`, options: operations.map(item => ({
          title: item.requestId, value: item.requestId, description: item.command,
        })),
      });
      if (!requestId || controller.snapshot().scope !== originalScope || controller.selected()?.id !== task?.id || controller.selected()?.session !== task?.session) return;
      if (action === 'inspect') await controller.inspectOperation(requestId);
      else if (action === 'reason') await controller.editReason(requestId, ctx.ui.dialog);
      else await controller.resolveInterrupted(requestId, ctx.ui.dialog);
    };
    ctx.keymap.layer(() => ({ enabled: () => visible() && props.panel.focused,
      commands: [
        { id: 'boy-scout-wishes.refresh', bind: 'r', run: () => void controller.refresh() },
        { id: 'boy-scout-wishes.open-session', bind: 'enter', run: () => controller.open() },
        { id: 'boy-scout-wishes.retry-session', bind: 's', run: () => controller.retryDetail() },
        { id: 'boy-scout-wishes.inspect-operation', bind: 'i', run: () => operationAction('inspect') },
        { id: 'boy-scout-wishes.resolve-interrupted', bind: 'c', run: () => operationAction('resolve') },
        { id: 'boy-scout-wishes.operation-reason', bind: 'e', run: () => operationAction('reason') },
        { id: 'boy-scout-wishes.fullscreen', bind: 'f', run: props.panel.toggleFullscreen },
        { id: 'boy-scout-wishes.close', bind: 'escape', run: props.panel.close },
      ],
    }));
    const selected = () => { state(); return controller.selected(); };
    const detail = () => state().details[selected()?.id];
    function OperationDetails(props: { item: any }) {
      const local = () => { state(); return controller.operation(props.item.requestId); };
      const proof = () => local()?.value;
      const resolution = () => local()?.resolution ?? proof()?.lastResolution ?? props.item.lastResolution;
      const canResolve = () => proof()?.canResolve && !local()?.error && !local()?.busy && !['confirmed', 'unconfirmed'].includes(local()?.decision);
      return <box flexDirection="column" gap={1}>
        <text fg={warning}><b>Исходная операция · {props.item.requestId}</b></text>
        <text fg={text}>{props.item.command}</text>
        <text fg={warning}>{`Наблюдение очереди: ${props.item.observation?.state ?? 'Unknown'} · исход ${props.item.lastReconciliation?.outcome ?? 'Unknown'}`}</text>
        <Show when={resolution()}>{value => <>
          <text fg={warning}>{value().warning}</text>
          <text fg={muted}>{`Историческое решение: ${new Date(value().resolvedAt).toLocaleString()}. Это не свежий допуск и не доказательство завершения.`}</text>
        </>}</Show>
        <Show when={proof()}>{value => <>
          <text fg={local()?.error ? warning : text}>{`${local()?.error ? 'Последняя успешная проверка' : 'Проверка'}: ${new Date(value().checkedAt).toLocaleString()} · выполнение ${value().executionState} · исход ${value().outcome}`}</text>
          <text fg={muted}>{`Дальнейшее выполнение исключено: ${value().transitionEligible ? 'да' : 'нет'}. Отдельный policy-допуск на момент проверки: ${value().transitionAllowed ? 'да' : 'нет'} (${value().transitionBasis}).`}</text>
          <text fg={warning}>{value().message}</text>
          <Show when={!value().canResolve && !resolution()}><text fg={info}>{value().nextAction || 'Восстановите доступ или исходные свидетельства у владельца очереди и повторите проверку. Закрытие этого состояния недоступно.'}</text></Show>
        </>}</Show>
        <Show when={local()?.busy}><text fg={warning}>{local().busy === 'write' ? '◌ Решение отправлено; дождитесь результата. Уход не отменяет запись.' : local().busy === 'inspect' ? '◌ Проверка исходной операции' : 'Ожидается явное решение; запись ещё не отправлена.'}</text></Show>
        <Show when={local()?.decision === 'unconfirmed'}><text fg={warning}>! Ответ решения не подтверждён. Только «Проверить результат» по этому ID; повтор записи запрещён, даже если решение пока не найдено.</text></Show>
        <Show when={local()?.error}><text fg={errorColor}>{local().error}</text></Show>
        <text fg={info} onMouseDown={() => void controller.inspectOperation(props.item.requestId)}>i {local()?.decision === 'unconfirmed' ? 'Проверить результат' : 'Проверить исходную операцию'}</text>
        <Show when={local()?.reason}><text fg={muted}>Сохранённая причина: {local().reason}</text></Show>
        <Show when={canResolve()}>
          <text fg={warning}>Историческая полнота scope не доказана. Закрытие сохранит Unknown; это не повтор команды.</text>
          <text fg={info} onMouseDown={() => void controller.editReason(props.item.requestId, ctx.ui.dialog)}>e {local()?.reason ? 'Изменить причину' : 'Указать причину'}</text>
          <text fg={warning} onMouseDown={() => void controller.resolveInterrupted(props.item.requestId, ctx.ui.dialog)}>c Закрыть как прерванную</text>
        </Show>
      </box>;
    }
    return <Show when={visible()}><box flexDirection="column" height="100%" padding={1} gap={1} border={['left']} borderColor={ctx.theme.border.base} onMouseDown={() => props.panel.focus()}>
      <box flexDirection="column" flexShrink={0}>
       <text fg={info}><b>Подробности задачи</b></text>
      <Show when={state().error}><text fg={errorColor}>Ошибка: {state().error} · r — повторить</text></Show>
      <Show when={state().data} fallback={<text>◌ Чтение очереди</text>}>
        <box flexDirection="row" flexShrink={0}>
          <text fg={state().data.processor.state === 'Running' ? success : warning}>{state().data.processor.state === 'Running' ? '✓ Обработчик работает' : `! Обработчик: ${state().data.processor.state}`}</text>
          <text fg={muted}>{` · ${new Date(state().data.observedAt).toLocaleTimeString()}`}</text>
        </box>
        <Show when={state().data.processor.error}><text>{state().data.processor.error}</text></Show>
        <For each={state().data.processor.issues}>{issue => <text>{String(issue)}</text>}</For>
        <text fg={state().data.supervisionError || state().data.supervision?.paused ? warning : muted}>{state().data.supervisionError ? `Планировщик: ${state().data.supervisionError}` :
          state().data.supervision?.paused ? 'Автовосстановление на паузе' :
          state().data.supervision?.periodicRecovery ? 'Автовосстановление включено' : 'Автовосстановление не включено'}</text>
      </Show>
      </box>
      <box flexDirection="column" flexGrow={1} minHeight={6} border={['top']} borderColor={ctx.theme.border.base}>
      <text fg={info} flexShrink={0}><b>Подробности</b></text>
      <scrollbox flexGrow={1} focusable={true}>
        <Show when={selected()} fallback={<text fg={warning}>Выбранная задача больше не входит в список или фильтр. Выберите её заново в правой очереди.</text>}>{task => <box flexDirection="column" gap={1}>
          <text fg={statusColor(task().status)}>№{task().id} · {taskStatus[task().status] ?? task().status}</text>
          <text fg={text}><b>{task().title}</b></text>
          <text fg={muted}>{task().agent || 'Агент не назначен'}</text>
          <Show when={task().branch}><text fg={muted}>Ветка: {task().branch}</text></Show>
          <Show when={task().commit}><text fg={muted}>Коммит: {task().commit}</text></Show>
          <Show when={task().session}>
            <text fg={muted}>Время ответа проверяется по последним 10 сообщениям ассистента. Служебные шаги не учитываются; неизвестное время идёт после подтверждённого внутри группы. Зависимости важнее времени. r — повторить чтение.</text>
            <Show when={state().answers[task().id]?.error}><text fg={warning}>{state().answers[task().id].error}</text></Show>
            <Show when={state().answers[task().id]?.value?.observedAt}><text fg={muted}>{`Последняя успешная проверка времени: ${new Date(state().answers[task().id].value.observedAt).toLocaleString()}`}</text></Show>
          </Show>
          <Show when={task().status === 'active'}><text fg={muted}>Назначение не доказывает выполнение сессии.</text></Show>
          <Show when={task().status === 'waiting'}><text fg={warning}>! Ожидает ответа или решения человека.</text></Show>
          <Show when={['deferred', 'cancelled'].includes(task().status) || (task().status === 'waiting' && task().stateReason)}><text fg={muted}>{task().stateReason || 'Автоматическое продолжение отключено. Откройте исходную сессию для проверки.'}</text></Show>
           <Show when={task().block}>
             <Show when={chain(task())}>
               <Show when={!queueConfirmed()}><text fg={warning}>Цепочка по последним данным, не текущий допуск.</text></Show>
               <text fg={statusColor(task().status)}>{chain(task())}</text>
               <text fg={muted}>Стрелка — ожидание задачи; [ветви; ветви] — несколько зависимостей. ? — продолжение не подтверждено, ↻ — цикл. r Повторить чтение.</text>
             </Show>
              <text fg={statusColor(task().status)}>{blockSummary(task())}</text>
             <text fg={muted}>Полная причина:</text>
             <text fg={text}>{task().block?.reason || 'Причина блокировки не опубликована.'}</text>
             <Show when={task().block?.kind === 'wish-dependency'}>
               <text fg={muted}>{`Исходные зависимости: ${task().block.dependsOn?.map(id => `№${id}`).join(', ') || 'не опубликованы'}`}</text>
               <Show when={state().dependencyChecks[task().id]}>{check => <>
                 <Show when={state().error || state().data?.capabilities?.dependencyObservation !== 'wish-dependencies-v1' || !dependencyObservation(task())}><text fg={warning}>Последняя успешная проверка, не текущий допуск:</text></Show>
                 <text fg={muted}>{`Интеграция подтверждена: ${check().observation.integratedIds.map(id => `№${id}`).join(', ') || 'нет'}`}</text>
                 <text fg={muted}>{`Успешная проверка зависимостей: ${new Date(check().observation.checkedAt).toLocaleTimeString()}`}</text>
               </>}</Show>
             </Show>
            <Show when={task().block?.observation}>{observation => <>
               <Show when={['Unknown', 'Ready', 'Pending'].includes(observation().state)}><text fg={observation().state === 'Unknown' ? errorColor : text}>{observation().message}</text></Show>
              <text fg={info}>{observation().nextAction}</text>
              <Show when={observation().owner}>{owner => <text fg={owner().state === 'Unconfirmed' ? warning : muted}>
                {owner().state === 'Confirmed' ? `Владелец: ${owner().sessionId} · PID ${owner().processId}` :
                  owner().state === 'LastSharedEntrant' ? `Совместное владение: последний подтверждённый участник ${owner().sessionId} · PID ${owner().processId}` :
                  `Владелец не подтверждён. ${owner().message}`}
              </text>}</Show>
              <Show when={observation().position && observation().queueObservedAt}><text fg={muted}>{`Позиция FIFO на ${new Date(observation().queueObservedAt).toLocaleTimeString()}`}</text></Show>
              <Show when={observation().checkedAt}><text fg={muted}>{`Проверка блокировки: ${new Date(observation().checkedAt).toLocaleTimeString()}`}</text></Show>
            </>}</Show>
            <Show when={task().block?.resource}>{resource => <>
              <text fg={muted}>Исходная заявка: {resource().requestId}</text>
              <Show when={resource().parentRequestId}><text fg={muted}>Обновление-родитель: {resource().parentRequestId}</text></Show>
              <text fg={muted}>Исходная команда:</text><text fg={text}>{resource().command}</text>
            </>}</Show>
          </Show>
          <Show when={['Prepared', 'Sending', 'Unknown'].includes(task().resumeDelivery?.state)}>
            <text fg={warning}>Доставка продолжения не подтверждена; слот сохранён.</text>
            <text fg={info}>Сверьте исходное сообщение {task().resumeDelivery.id}; не повторяйте отправку.</text>
          </Show>
          <Show when={task().status === 'review'}><text fg={muted}>Историческая запись, диспетчер её не запускает.</text></Show>
          <For each={task().operationsRequiringInspection ?? []}>{item => <OperationDetails item={item} />}</For>
          <Show when={state().operationError}><text fg={errorColor}>{state().operationError}</text></Show>
          <Show when={!task().session}><text>Сессия ещё не назначена.</text></Show>
          <Show when={detail()?.loading && !detail()?.value}><text>◌ Чтение выбранной сессии</text></Show>
          <Show when={detail()?.error}><text fg={errorColor}>Сессия: {detail().error} · s — повторить</text></Show>
          <Show when={detail()?.value}>{value => <>
            <text fg={value().state === 'running' ? info : muted}>{`${!queueConfirmed() || !nativeConfirmed(detail(), state().now) ? 'Последнее подтверждение сессии' : 'Сессия'}: ${nativeStateText(value().state)} · ${new Date(value().observedAt).toLocaleTimeString()}`}</text>
            <For each={value().permissions}>{(item: any) => <text fg={warning}>! Требуется разрешение: {item.text}</text>}</For>
            <For each={value().forms}>{(item: any) => <text fg={warning}>? Вопрос: {item.text}</text>}</For>
            <Show when={value().lastMessage}><text fg={muted}>Последнее сообщение агента:</text><text fg={text}>{value().lastMessage}</text></Show>
            <Show when={task().status === 'waiting' && !task().block && !task().stateReason && !value().lastMessage && !value().forms.length && !value().permissions.length}><text>Причина не опубликована отдельным вопросом. Откройте сессию для проверки.</text></Show>
          </>}</Show>
        </box>}</Show>
      </scrollbox>
      </box>
      <box flexDirection="column" flexShrink={0}>
      <Show when={selected()?.session}><text fg={info} onMouseDown={() => void controller.open()}>Enter Открыть исходную сессию</text></Show>
      <text fg={muted}>r Обновить · s Повторить сессию · f На весь экран</text>
      <text fg={info} onMouseDown={open}>Esc Закрыть · Выбрать другую задачу /wishes</text>
      </box>
    </box></Show>;
  }
  const cleanup = [
    ctx.ui.slot({ append: 'app', render: () => <Lifecycle /> }),
    ctx.ui.slot({ append: 'sidebar.content', render: props => <Sidebar sessionID={props.sessionID} /> }),
    ctx.ui.slot({ append: 'session.panel', render: panel => <QueuePanel panel={panel} /> }),
  ];
  return () => { for (const stop of cleanup) stop(); controller.dispose(); };
}
export default Plugin.define({ id: 'boy-scout-wishes.tui', setup: setupQueueUi });
