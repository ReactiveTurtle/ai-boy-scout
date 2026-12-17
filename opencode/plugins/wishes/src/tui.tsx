import { Plugin } from '@opencode/plugin/tui';
import { createEffect, createSignal, For, onCleanup, Show } from 'solid-js';
import deployment from '../deployment.json';
import { Wishes } from './rpc.mjs';
import { createQueueController, taskStatus, blockSummary } from './tui-controller.mjs';

const normalize = (value: string = '') => value.replaceAll('\\', '/').replace(/\/$/, '').toLowerCase();
const panelName = 'boy-scout-wishes.queue';
// The same registration is used by the real plugin and the explicit, read-only
// owned-client fixture. No production fixture option or RPC write is introduced.
export function setupQueueUi(ctx) {
  // 2.2.7 may omit server options in the TUI; deployment is explicit installer data,
  // not a guessed directory or another registry of tasks/sessions.
  const root = String(ctx.options.repositoryRoot ?? deployment.repositoryRoot);
  const [state, setState] = createSignal<any>();
  const controller = createQueueController({
    call: (method, input, options) => ctx.client.rpc(Wishes)[method](input, options),
    changed: value => setState(value),
    openSession: sessionID => {
      if (!ctx.ui.tabs.focus(sessionID)) ctx.ui.router.navigate({ type: 'session', sessionID });
    },
  });
  setState(controller.snapshot());
  const rows = () => { state(); return controller.rows(); };
  const scope = () => {
    const route = ctx.ui.router.current();
    if (route.type !== 'session') return null;
    const session = ctx.data.session.get(route.sessionID);
    const project = session && ctx.data.project.get(session.projectID);
    if (!root || normalize(project?.canonical) !== normalize(root) || !session?.location?.directory) return null;
    return { sessionID: session.id, location: session.location };
  };
  const open = () => { if (scope()) ctx.ui.panel.open(panelName); };
  const text = ctx.theme.text.base;
  const muted = ctx.theme.text.muted;
  const info = ctx.theme.text.feedback.info.base;
  const warning = ctx.theme.text.feedback.warning.base;
  const success = ctx.theme.text.feedback.success.base;
  const errorColor = ctx.theme.text.feedback.error.base;
  const statusColor = (status: string) => ({ active: info, waiting: warning, blocked: warning, deferred: muted, cancelled: muted, done: success, review: muted, new: text }[status] ?? text);
  const marker = (status: string) => ({ active: '→', waiting: '!', blocked: '!', deferred: '–', cancelled: '×', done: '✓', review: '–', new: '○' }[status] ?? '');
  function Lifecycle() {
    createEffect(() => controller.select(scope()));
    ctx.keymap.layer(() => ({ mode: 'global', commands: [{
      id: 'boy-scout-wishes.open', title: 'Очередь задач boy-scout (wishes)', group: 'Проект',
      palette: true, slash: { name: 'wishes' }, enabled: () => !!scope(), run: open,
    }] }));
    return null;
  }
  function Sidebar(props: { sessionID: string }) {
    const [hovered, setHovered] = createSignal(false);
    let actionRow: any;
    const outside = (row: any, event: any) => !row || event.x < row.screenX || event.x >= row.screenX + row.width || event.y < row.screenY || event.y >= row.screenY + row.height;
    const visible = () => scope()?.sessionID === props.sessionID;
    createEffect(() => {
      if (!visible()) return;
      const detach = controller.attach('summary'); onCleanup(detach);
    });
    const short = (title: string) => title.length > 26 ? title.slice(0, 25) + '…' : title;
    function TaskLink(props: { task: any }) {
      const [over, setOver] = createSignal(false);
      const [opening, setOpening] = createSignal(false);
      let row: any;
      onCleanup(() => { if (over()) ctx.renderer.setMousePointer('auto'); });
      const taskDetail = () => state().details[props.task.id];
      const running = () => taskDetail()?.value?.state === 'running';
      const label = () => props.task.status === 'waiting' ? `! №${props.task.id} · Ожидает ответа` :
        props.task.status === 'blocked' ? `! №${props.task.id} · Заблокировано` :
        ['Prepared', 'Sending', 'Unknown'].includes(props.task.resumeDelivery?.state) ? `! №${props.task.id} · Проверка доставки` :
        taskDetail()?.error ? `? №${props.task.id} · Статус недоступен` :
        running() ? `▶ №${props.task.id} · Выполняется` :
        taskDetail()?.value ? `→ №${props.task.id} · Не выполняется` : `→ №${props.task.id} · Назначено`;
      return <box ref={node => { row = node; }} flexDirection="column" marginTop={1} backgroundColor={over() ? ctx.theme.background.raised.high : undefined}
        onMouseOver={() => { setOver(true); ctx.renderer.setMousePointer('pointer'); }}
        onMouseMove={() => { setOver(true); ctx.renderer.setMousePointer('pointer'); }}
        onMouseOut={event => { if (outside(row, event)) { setOver(false); ctx.renderer.setMousePointer('auto'); } }}
        onMouseDown={async event => {
          if (event.button !== 0 || !props.task.session || opening()) return;
          event.preventDefault(); event.stopPropagation(); setOpening(true);
          try { await controller.openTask(props.task); } finally { setOpening(false); }
        }}>
        <text fg={['waiting', 'blocked'].includes(props.task.status) || ['Prepared', 'Sending', 'Unknown'].includes(props.task.resumeDelivery?.state) ? warning : running() ? info : muted}>{label()}</text>
        <text fg={over() ? text : muted}>{short(props.task.title)}</text>
        <Show when={props.task.status === 'blocked'}><text fg={warning}>{blockSummary(props.task)}</text></Show>
        <Show when={opening()}><text fg={muted}>Открываем сессию…</text></Show>
        <Show when={taskDetail()?.error}><text fg={errorColor}>Сессия недоступна · повторите</text></Show>
      </box>;
    }
    const assigned = () => state().data?.tasks.filter((task: any) => task.status === 'active').slice(0, 3) ?? [];
    const waiting = () => state().data?.tasks.filter((task: any) => ['waiting', 'blocked'].includes(task.status)).slice(0, 2) ?? [];
    onCleanup(() => { if (hovered()) ctx.renderer.setMousePointer('auto'); });
    return <Show when={visible()}><box flexDirection="column" marginTop={1}>
      <text fg={text}><b>Очередь задач</b></text>
      <Show when={state().data} fallback={<text fg={state().error ? errorColor : muted}>{state().error || '◌ Чтение очереди'}</text>}>
        <box flexDirection="row" flexShrink={0}>
          <text fg={info}>{`→ Назначено ${state().data.counts.active}`}</text><text fg={muted}> · </text>
          <text fg={state().data.counts.waiting ? warning : muted}>{`! Ожидают ${state().data.counts.waiting}`}</text>
        </box>
        <Show when={state().data.counts.blocked}><text fg={warning}>{`! Заблокировано ${state().data.counts.blocked}`}</text></Show>
        <Show when={state().data.counts.deferred}><text fg={muted}>{`– Отложено ${state().data.counts.deferred}`}</text></Show>
        <Show when={state().data.counts.new}><text fg={muted}>{`○ В очереди ${state().data.counts.new}`}</text></Show>
        <For each={assigned()}>{task => <TaskLink task={task} />}</For>
        <For each={waiting()}>{task => <TaskLink task={task} />}</For>
        <box flexDirection="column" marginTop={1} paddingLeft={2} flexShrink={0}>
          <Show when={state().data.counts.waiting + (state().data.counts.blocked ?? 0) > waiting().length}><text fg={muted}>{`Ещё ожидают: ${state().data.counts.waiting + (state().data.counts.blocked ?? 0) - waiting().length}`}</text></Show>
          <text fg={muted}>{`Проверено ${new Date(state().data.observedAt).toLocaleTimeString()}`}</text>
        </box>
      </Show>
      <box ref={node => { actionRow = node; }} flexDirection="row" marginTop={1} backgroundColor={hovered() ? info : undefined}
        onMouseOver={() => { setHovered(true); ctx.renderer.setMousePointer('pointer'); }}
        onMouseMove={() => { setHovered(true); ctx.renderer.setMousePointer('pointer'); }}
        onMouseOut={event => { if (outside(actionRow, event)) { setHovered(false); ctx.renderer.setMousePointer('auto'); } }}
        onMouseDown={event => { if (event.button === 0) { event.preventDefault(); event.stopPropagation(); open(); } }}>
        <text selectable={false} fg={hovered() ? ctx.theme.background.base : info}
          bg={hovered() ? info : undefined}>
          {hovered() ? '→ Открыть очередь /wishes' : '  Открыть очередь /wishes'}
        </text>
      </box>
      <Show when={state().error && state().data}><text fg={errorColor}>Ошибка чтения · /wishes → r</text></Show>
    </box></Show>;
  }
  function QueuePanel(props: { panel: any }) {
    const visible = () => props.panel.name === panelName && scope()?.sessionID === props.panel.sessionID;
    createEffect(() => { if (visible()) { const detach = controller.attach(true); onCleanup(detach); } });
    const filter = async () => {
      const value = await ctx.ui.dialog.select({ title: 'Показать задачи', current: state().filter,
        options: [{ title: 'Текущие', value: 'current' }, { title: 'Все на странице', value: 'all' },
          { title: 'Ожидают человека', value: 'waiting' }, { title: 'Заблокированы', value: 'blocked' },
          { title: 'Отложены', value: 'deferred' }, { title: 'Отменены', value: 'cancelled' },
          { title: 'В main', value: 'done' }, { title: 'Исторические', value: 'review' }] });
      if (value) controller.filter(value);
    };
    ctx.keymap.layer(() => ({ enabled: () => visible() && props.panel.focused,
      commands: [
        { id: 'boy-scout-wishes.refresh', bind: 'r', run: () => void controller.refresh() },
        { id: 'boy-scout-wishes.down', bind: 'down', run: () => controller.move(1) },
        { id: 'boy-scout-wishes.up', bind: 'up', run: () => controller.move(-1) },
        { id: 'boy-scout-wishes.enter', bind: 'enter', run: () => controller.open() },
        { id: 'boy-scout-wishes.filter', bind: 'a', run: filter },
        { id: 'boy-scout-wishes.next', bind: 'n', run: () => controller.page(1) },
        { id: 'boy-scout-wishes.previous', bind: 'p', run: () => controller.page(-1) },
        { id: 'boy-scout-wishes.retry-session', bind: 's', run: () => controller.retryDetail() },
        { id: 'boy-scout-wishes.fullscreen', bind: 'f', run: props.panel.toggleFullscreen },
        { id: 'boy-scout-wishes.close', bind: 'escape', run: props.panel.close },
      ],
    }));
    const selected = () => { state(); return controller.selected(); };
    const detail = () => state().details[selected()?.id];
    return <Show when={visible()}><box flexDirection="column" height="100%" padding={1} gap={1} border={['left']} borderColor={ctx.theme.border.base} onMouseDown={() => props.panel.focus()}>
      <box flexDirection="column" flexShrink={0}>
       <text fg={info}><b>Очередь задач boy-scout</b></text>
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
        <box flexDirection="row" flexShrink={0}>
          <text fg={muted}>{`В очереди: ${state().data.counts.new} · `}</text>
          <text fg={info}>{`Назначено: ${state().data.counts.active}`}</text><text fg={muted}> · </text>
          <text fg={state().data.counts.waiting ? warning : muted}>{`Ожидают: ${state().data.counts.waiting}`}</text>
        </box>
        <Show when={state().data.counts.blocked || state().data.counts.deferred}><text fg={warning}>{`Заблокировано: ${state().data.counts.blocked ?? 0} · Отложено: ${state().data.counts.deferred ?? 0}`}</text></Show>
        <text fg={muted}>Фильтр: {state().filter === 'current' ? 'Текущие' : state().filter === 'all' ? 'Все' : taskStatus[state().filter]}</text>
      </Show>
      </box>
      <box flexDirection="column" height="35%" minHeight={6}>
      <text fg={info} flexShrink={0}><b>Задачи</b></text>
      <scrollbox flexGrow={1} focusable={false}>
        <Show when={state().data && !rows().length}><text>Задач с выбранным статусом на этой странице нет.</text></Show>
        <For each={rows()}>{(task, index) => <box flexDirection="column" marginBottom={1} paddingLeft={1}
          backgroundColor={state().selected === index() ? ctx.theme.background.raised.high : undefined}>
          <text fg={statusColor(task.status)}>{`${state().selected === index() ? '▶ ' : '  '}№${task.id} · ${marker(task.status)} ${taskStatus[task.status] ?? task.status}`}</text>
          <text fg={state().selected === index() ? text : muted}>{task.title}</text>
        </box>}</For>
      </scrollbox>
      </box>
      <box flexDirection="column" flexGrow={1} minHeight={6} border={['top']} borderColor={ctx.theme.border.base}>
      <text fg={info} flexShrink={0}><b>Подробности</b></text>
      <scrollbox flexGrow={1} focusable={true}>
        <Show when={selected()}>{task => <box flexDirection="column" gap={1}>
          <text fg={muted}>№{task().id} · {task().agent || 'Агент не назначен'}</text>
          <Show when={task().status === 'active'}><text fg={muted}>Назначение не доказывает выполнение сессии.</text></Show>
          <Show when={task().status === 'waiting'}><text fg={warning}>! Ожидает ответа или решения человека.</text></Show>
          <Show when={['deferred', 'cancelled'].includes(task().status) || (task().status === 'waiting' && task().stateReason)}><text fg={muted}>{task().stateReason || 'Автоматическое продолжение отключено. Откройте исходную сессию для проверки.'}</text></Show>
          <Show when={task().status === 'blocked' || (task().status === 'deferred' && task().block)}>
            <text fg={warning}>{task().block?.reason || 'Причина блокировки не опубликована.'}</text>
            <text fg={warning}>{blockSummary(task())}</text>
            <Show when={task().block?.observation}>{observation => <>
              <Show when={['Unknown', 'Ready'].includes(observation().state)}><text fg={observation().state === 'Unknown' ? errorColor : text}>{observation().message}</text></Show>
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
          <Show when={!task().session}><text>Сессия ещё не назначена.</text></Show>
          <Show when={detail()?.loading && !detail()?.value}><text>◌ Чтение выбранной сессии</text></Show>
          <Show when={detail()?.error}><text fg={errorColor}>Сессия: {detail().error} · s — повторить</text></Show>
          <Show when={detail()?.value}>{value => <>
            <text fg={value().state === 'running' ? info : muted}>Сессия {value().state === 'running' ? 'выполняется' : 'сейчас не выполняется'} · {new Date(value().observedAt).toLocaleTimeString()}</text>
            <For each={value().permissions}>{(item: any) => <text fg={warning}>! Требуется разрешение: {item.text}</text>}</For>
            <For each={value().forms}>{(item: any) => <text fg={warning}>? Вопрос: {item.text}</text>}</For>
            <Show when={value().lastMessage}><text fg={muted}>Последнее сообщение агента:</text><text fg={text}>{value().lastMessage}</text></Show>
            <Show when={task().status === 'waiting' && !task().block && !task().stateReason && !value().lastMessage && !value().forms.length && !value().permissions.length}><text>Причина не опубликована отдельным вопросом. Откройте сессию для проверки.</text></Show>
          </>}</Show>
        </box>}</Show>
      </scrollbox>
      </box>
      <box flexDirection="column" flexShrink={0}>
      <text fg={muted}>↑↓ Выбрать · Enter Открыть сессию · r Обновить</text>
      <text fg={muted}>a Фильтр · s Повторить сессию · f На весь экран</text>
      <text fg={muted}>p/n Страницы · Esc Закрыть · Отвечайте в исходной сессии</text>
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
