import { Command, MenuItem, Panel, Plugin, Slot, Style, usePlugin } from '@opencode/plugin/gui';
import { createEffect, createSignal, For, onCleanup, Show, untrack } from 'solid-js';
import { Wishes } from './rpc.mjs';
import css from './panel.css?inline';

const normalized = (value: string = '') => value.replaceAll('\\', '/').replace(/\/$/, '').toLowerCase();
const labels = { new: 'В очереди', active: 'Назначено', waiting: 'Ожидает человека', done: 'В main', review: 'Историческая проверка' };
const reason = (error: any) => error?.data?.reason ?? error?.message ?? 'Источник недоступен. Повторите чтение.';

export default Plugin.define({
  setup(ctx) {
    const root = String(ctx.options.repositoryRoot ?? '');
    const owns = (session: any) => !!root && !!session?.server.local &&
      normalized(session.project?.worktree) === normalized(root);
    const tab = { id: 'queue', title: 'Очередь задач', closable: 'compact' as const, fallback: true };
    const open = (session: any) => { if (owns(session)) ctx.layout.open(`${ctx.id}:queue`, session); };
    ctx.add(Style, css);
    ctx.add(Command, () => ({ id: 'open', title: 'Очередь задач boy-scout', group: 'Проект',
      enabled: owns(ctx.sessions.current()), slash: { name: 'wishes' },
      run: () => open(ctx.sessions.current()) }));
    ctx.add(MenuItem, () => owns(ctx.sessions.current()) ? {
      menu: 'session.panel' as const, id: 'open', title: 'Очередь задач', icon: 'checklist' as const,
      opened: ctx.layout.state(`${ctx.id}:queue`, ctx.sessions.current()!) !== 'closed',
      run: () => open(ctx.sessions.current()),
    } : undefined);
    ctx.add(Slot, { at: 'session.location.menu', render: input => <Show when={owns(input.session)}>
      <ctx.ui.MenuItem label="Очередь задач" onSelect={() => open(input.session)} />
    </Show> });
    ctx.add(Panel, { id: 'queue', region: 'side', width: 'narrow',
      list: input => owns(input.session) && input.open.includes('queue') ? [tab] : [],
      render: props => <Show when={owns(props.session)}>
        <Queue session={() => props.session} visible={() => ctx.layout.state(`${ctx.id}:queue`, props.session) === 'visible'} />
      </Show>,
    });
  },
});

function Queue(props: { session: () => any; visible: () => boolean }) {
  const ctx = usePlugin();
  const [data, setData] = createSignal<any>();
  const [error, setError] = createSignal('');
  const [loading, setLoading] = createSignal(false);
  const [offset, setOffset] = createSignal(0);
  const [filter, setFilter] = createSignal('current');
  const [details, setDetails] = createSignal<Record<number, any>>({});
  const [shown, setShown] = createSignal<Record<number, boolean>>({});
  const [documentVisible, setDocumentVisible] = createSignal(!document.hidden);
  let generation = 0;
  let requests = new AbortController();
  const active = () => props.visible() && documentVisible();
  const rpc = () => ctx.client.rpc(Wishes);
  const rows = () => data()?.tasks.filter((task: any) => filter() === 'all' ||
    (filter() === 'current' ? ['active', 'waiting', 'new'].includes(task.status) : task.status === filter())) ?? [];

  async function detail(task: any, open = false) {
    if (!task.session || details()[task.id]?.busy) return;
    const ownGeneration = generation;
    setDetails(old => ({ ...old, [task.id]: { ...old[task.id], busy: true, error: '' } }));
    try {
      const directory = props.session().directory;
      const value = await rpc().detail({ directory, taskId: task.id, offset: offset() }, { signal: requests.signal, location: { directory } });
      if (ownGeneration !== generation) return;
      setDetails(old => ({ ...old, [task.id]: { value, busy: false } }));
      if (open) ctx.tabs.open({ server: props.session().server.id, id: value.sessionID }, { focus: true });
    } catch (error) {
      if (ownGeneration === generation) setDetails(old => ({ ...old, [task.id]: { ...old[task.id], busy: false, error: reason(error) } }));
    }
  }
  async function refresh() {
    if (loading() || !active()) return;
    const ownGeneration = generation;
    setLoading(true);
    try {
      const directory = props.session().directory;
      const view = await rpc().status({ directory, offset: offset() }, { signal: requests.signal, location: { directory } });
      if (ownGeneration !== generation) return;
      setData(view); setError('');
      // Only current work is previewed automatically; queue appears before native reads.
      void preview(view.tasks.filter((item: any) => ['active', 'waiting'].includes(item.status)), ownGeneration);
    } catch (error) { if (ownGeneration === generation) setError(reason(error)); }
    finally { if (ownGeneration === generation) setLoading(false); }
  }
  async function preview(tasks: any[], ownGeneration: number) {
    let cursor = 0;
    const worker = async () => {
      while (ownGeneration === generation && active() && cursor < tasks.length) {
        const task = tasks[cursor++]; await detail(task);
      }
    };
    await Promise.all(Array.from({ length: Math.min(2, tasks.length) }, worker));
  }
  createEffect(() => {
    const directory = props.session().directory;
    const page = offset();
    generation++; requests.abort(); requests = new AbortController();
    setData(undefined); setDetails({}); setShown({}); setLoading(false); setError('');
    // Track directory/page here, not response state.
    void directory; void page;
  });
  createEffect(() => {
    if (!active()) return;
    offset(); props.session().directory;
    void untrack(refresh);
    const timer = setInterval(() => void refresh(), 15000);
    onCleanup(() => clearInterval(timer));
  });
  const visibility = () => setDocumentVisible(!document.hidden);
  document.addEventListener('visibilitychange', visibility);
  onCleanup(() => { generation++; requests.abort(); document.removeEventListener('visibilitychange', visibility); });

  return <section class="wishes-queue" aria-label="Очередь задач boy-scout" aria-busy={!data() && loading()}>
    <header><h2>Очередь задач</h2><ctx.ui.Button onClick={() => void refresh()} disabled={loading()}>Обновить</ctx.ui.Button></header>
    <Show when={!data() && loading()}><div role="status" class="wishes-loading"><span />Чтение очереди</div></Show>
    <Show when={error()}><div role="alert" class="wishes-error"><p>{error()}</p>
      <ctx.ui.Button onClick={() => void refresh()} disabled={loading()}>Повторить чтение очереди</ctx.ui.Button>
    </div></Show>
    <Show when={data()}>{view => <>
      <div class="wishes-processor"><strong>{view().processor.state === 'Running' ? 'Обработчик работает' : `Обработчик: ${view().processor.state}`}</strong>
        <Show when={view().processor.error}><p>{view().processor.error}</p></Show>
        <For each={view().processor.issues}>{issue => <p>{String(issue)}</p>}</For>
        <p>{view().supervisionError ? `Планировщик: ${view().supervisionError}` :
          view().supervision?.installed ? `Автовосстановление: ${view().supervision.paused ? 'на паузе' : view().supervision.periodicRecovery ? 'включено' : 'не включено'}` : 'Автозапуск не установлен'}</p>
        <p class="wishes-muted">Проверено: <time dateTime={view().observedAt}>{new Date(view().observedAt).toLocaleTimeString()}</time></p>
      </div>
      <p>В очереди: {view().counts.new} · Назначено: {view().counts.active} · Ожидают: {view().counts.waiting}</p>
      <label class="wishes-filter">Показать <select value={filter()} onChange={event => setFilter(event.currentTarget.value)}>
        <option value="current">Текущие</option><option value="all">Все на странице</option><option value="waiting">Ожидают человека</option>
        <option value="done">В main</option><option value="review">Исторические</option>
      </select></label>
      <Show when={rows().length === 0}><p>На этой странице задач с выбранным статусом нет.</p></Show>
      <For each={rows()}>{task => <article data-wish-id={task.id}>
        <div class="wishes-task-heading"><span class={`wishes-state wishes-${task.status}`}>{labels[task.status] ?? task.status}</span><span class="wishes-muted">№{task.id}</span></div>
        <h3>{task.title}</h3>
        <Show when={task.agent}><p class="wishes-muted">{task.agent}</p></Show>
        <Show when={task.status === 'active'}><p class="wishes-muted">Назначение не доказывает выполнение сессии.</p></Show>
        <Show when={task.status === 'waiting'}><p>Задача ожидает ответа или решения человека.</p></Show>
        <Show when={task.status === 'review'}><p class="wishes-muted">Историческая запись; диспетчер её не запускает.</p></Show>
        <Show when={details()[task.id]?.busy && !details()[task.id]?.value}><div role="status" class="wishes-loading"><span />Чтение сессии</div></Show>
        <Show when={details()[task.id]?.error}><p role="alert" class="wishes-error">Сессия: {details()[task.id].error}</p>
          <ctx.ui.Button onClick={() => void detail(task)}>Повторить чтение сессии</ctx.ui.Button>
        </Show>
        <Show when={details()[task.id]?.value}>{value => <>
          <p>Сессия: {value().state === 'running' ? 'выполняется' : 'сейчас не выполняется'}</p>
          <For each={value().permissions}>{(item: any) => <p class="wishes-attention">Требуется разрешение: {item.text}</p>}</For>
          <For each={value().forms}>{(item: any) => <p class="wishes-attention">Вопрос: {item.text}</p>}</For>
          <p class="wishes-muted">Сессия проверена: {new Date(value().observedAt).toLocaleTimeString()}</p>
          <Show when={task.status === 'waiting' && !value().forms.length && !value().permissions.length && !value().lastMessage}>
            <p>Причина не опубликована отдельным вопросом. Откройте сессию для проверки.</p>
          </Show>
          <Show when={value().lastMessage}><ctx.ui.Button onClick={() => setShown(old => ({ ...old, [task.id]: !old[task.id] }))}>
            {shown()[task.id] ? 'Скрыть последнее сообщение' : 'Последнее сообщение агента'}
          </ctx.ui.Button><Show when={shown()[task.id]}><p class="wishes-message">{value().lastMessage}</p></Show></Show>
        </>}</Show>
        <Show when={task.session} fallback={<p class="wishes-muted">Сессия не назначена</p>}>
          <ctx.ui.Button onClick={() => void detail(task, true)} disabled={details()[task.id]?.busy}>Открыть сессию</ctx.ui.Button>
        </Show>
      </article>}</For>
      <footer><ctx.ui.Button disabled={offset() === 0 || loading()} onClick={() => setOffset(Math.max(0, offset() - 20))}>Назад</ctx.ui.Button>
        <span>{offset() + 1}–{Math.min(offset() + 20, view().total)} из {view().total}</span>
        <ctx.ui.Button disabled={view().nextOffset === null || loading()} onClick={() => setOffset(view().nextOffset)}>Далее</ctx.ui.Button>
      </footer>
    </>}</Show>
  </section>;
}
