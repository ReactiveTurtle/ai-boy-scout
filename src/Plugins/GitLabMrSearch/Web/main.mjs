import { css, unsafeCSS } from 'lit';
import { PluginWidget, html, nothing, icon, registerTooltip } from 'todograph:ui/sdk.mjs';
import styles from './tag.scss';

registerTooltip();
const feeds = new Map(), readyReads = new Set();
const POST_LIMIT = 2, CHECK_LIMIT = 32;
let reading = false, sending = 0, checking = 0;
const rowKey = (path, branch) => JSON.stringify([path, branch]);
const active = state => state === 'Queued' || state === 'Running';

// Across mounted projects, one GET at a time and at most one scheduled read per feed.
async function pumpReads() {
  if (reading) return;
  reading = true;
  try {
    for (const feed of readyReads) {
      readyReads.delete(feed);
      await feed.read();
    }
  } finally { reading = false; }
}

async function request(consumer, url, method, controller = new AbortController()) {
  const timeout = setTimeout(() => controller.abort(), 15000);
  try {
    const result = await consumer.request(url, { method, signal: controller.signal, cache: 'no-store' });
    controller.signal.throwIfAborted();
    return result;
  } finally { clearTimeout(timeout); }
}

class ProjectFeed {
  consumers = new Set();
  pending = new Map();
  rows = null;
  sends = 0;

  constructor(id) {
    this.id = id;
    this.url = `/api/plugins/gitlab-mr-search/projects/${encodeURIComponent(id)}/tags`;
  }
  attach(consumer) {
    this.consumers.add(consumer);
    if (this.consumers.size === 1) this.schedule(0);
  }
  detach(consumer) {
    this.consumers.delete(consumer);
    if (!this.consumers.size) {
      clearTimeout(this.timer);
      readyReads.delete(this);
      this.controller?.abort();
      this.prune();
    }
  }
  prune() {
    // Let an already dispatched POST settle even if the row is unmounted.
    if (this.consumers.size || this.sends) return;
    checking -= this.pending.size;
    this.pending.clear();
    if (feeds.get(this.id) === this) feeds.delete(this.id);
  }
  schedule(delay) {
    if (!this.consumers.size) return;
    clearTimeout(this.timer);
    if (delay) {
      if (!readyReads.has(this)) this.timer = setTimeout(() => this.schedule(0), delay);
    } else {
      readyReads.add(this);
      void pumpReads();
    }
  }
  publish() {
    for (const consumer of this.consumers) consumer.requestUpdate();
  }
  feedback(key, text) {
    for (const consumer of this.consumers) if (consumer.projectId === this.id && consumer.address?.key === key) {
      consumer.feedback = text;
      consumer.requestUpdate();
    }
  }
  async read() {
    const consumer = [...this.consumers].find(item => item.isConnected && item.projectId === this.id);
    if (!consumer) return;
    const controller = this.controller = new AbortController();
    const pendingAtStart = new Map(this.pending);
    try {
      const view = await request(consumer, this.url, 'GET', controller);
      if (typeof view?.updating !== 'boolean' || !Array.isArray(view.snapshot?.rows))
        throw new Error('Некорректный ответ о статусах MR.');
      const rows = new Map(view.snapshot.rows.map(row => [rowKey(row.path, row.branch), row]));
      if (view.storageError && this.rows) {
        // The live queue is still authoritative. Retain cached tags, not stale job states.
        for (const [key, previous] of this.rows) if (previous.observedAt) {
          const current = rows.get(key);
          if (!current?.observedAt) rows.set(key, {
            state: 'Unknown', ...current, items: previous.items, observedAt: previous.observedAt
          });
        }
      }
      this.rows = rows;
      this.readError = '';
      this.storageError = view.storageError;
      this.updating = view.updating;
      for (const [key, pending] of pendingAtStart) {
        // A GET started before the POST settled cannot clear its local guard.
        if (pending.phase === 'sending' || this.pending.get(key) !== pending) continue;
        const row = rows.get(key);
        this.pending.delete(key);
        checking--;
        if (!active(row?.state) && (pending.phase === 'unknown' || row?.attemptId !== pending.attemptId) && !row?.error)
          this.feedback(key, 'Поиск не в очереди; при необходимости повторите.');
      }
    } catch (error) {
      if (this.consumers.size) this.readError = controller.signal.aborted ? 'Не удалось прочитать статусы MR.' : error.message;
    } finally {
      this.controller = null;
      this.publish();
      this.schedule(!this.readError && (this.updating || this.pending.size) ? 2500 : 15000);
    }
  }
  async refresh(consumer, path, branch) {
    const key = rowKey(path, branch);
    if (!this.consumers.has(consumer) || !consumer.isConnected || consumer.feed !== this || consumer.projectId !== this.id ||
        consumer.address?.key !== key) return;
    const state = this.state(key);
    if (state.disabled) return;
    if (state.checkOnly) { this.schedule(0); return; }
    if (sending >= POST_LIMIT || checking >= CHECK_LIMIT) {
      this.feedback(key, 'Другие запросы MR ещё обрабатываются. Повторите вручную.');
      return;
    }
    const query = new URLSearchParams({ directory: path, branch });
    this.feedback(key, '');
    sending++; checking++; this.sends++;
    this.pending.set(key, { phase: 'sending' });
    this.publish();
    try {
      const ack = await request(consumer, `${this.url}/refresh?${query}`, 'POST');
      if (ack?.path !== path || ack?.branch !== branch || !active(ack?.state) || typeof ack.attemptId !== 'string')
        throw new Error('Запрос MR не подтверждён.');
      this.pending.set(key, { phase: 'accepted', state: ack.state, attemptId: ack.attemptId });
    } catch (error) {
      if ([400, 401, 403, 404, 409, 429].includes(error.status)) {
        this.pending.delete(key);
        checking--;
        this.feedback(key, error.receipt?.error || error.message);
      } else this.pending.set(key, { phase: 'unknown' });
    } finally {
      sending--; this.sends--;
      this.publish();
      this.schedule(0);
      this.prune();
    }
  }
  state(key) {
    const row = this.rows?.get(key), pending = this.pending.get(key);
    const state = pending?.state ?? row?.state;
    const sending = pending?.phase === 'sending';
    const blocked = !this.rows || !!pending || active(state);
    const checkOnly = !sending && blocked && !!this.readError;
    return { row, state, pending, sending, checkOnly, disabled: blocked && !checkOnly };
  }
}

function projectFeed(id) {
  if (!feeds.has(id)) feeds.set(id, new ProjectFeed(id));
  return feeds.get(id);
}

function status(mr) {
  if (mr.state === 'merged') return ['Merged', 'merged', 'merge'];
  if (mr.state === 'closed') return ['Closed', 'closed', 'cancel'];
  if (mr.state === 'locked') return ['Locked', 'locked', 'lock'];
  if (mr.state === 'opened' && mr.draft === true) return ['Draft', 'draft', 'edit_note'];
  if (mr.state === 'opened' && mr.draft === false) return ['Code Review', 'review', 'rate_review'];
  return ['Открыт', 'open', 'merge'];
}

class MrTag extends PluginWidget {
  static styles = [PluginWidget.styles, css`${unsafeCSS(styles)}`];
  pluginId = 'gitlab-mr-search';
  connectedCallback() { super.connectedCallback(); this.requestUpdate(); }
  disconnectedCallback() { this.feed?.detach(this); this.feed = null; this.keyForRow = null; super.disconnectedCallback(); }
  get address() {
    const tree = this.context?.tree;
    // The catalog's branch field is already the local name, not a fully qualified ref.
    if (!this.projectId || !tree?.available || tree.missingConfirmed || !tree.path || !tree.branch) return null;
    return { path: tree.path, branch: tree.branch, key: rowKey(tree.path, tree.branch) };
  }
  willUpdate() {
    const key = this.address?.key;
    const next = key && this.isConnected ? projectFeed(this.projectId) : null;
    if (this.feed !== next) {
      this.feed?.detach(this);
      this.feed = next;
      this.feed?.attach(this);
    }
    if (key !== this.keyForRow || this.projectId !== this.rowProject) this.feedback = '';
    this.keyForRow = key;
    this.rowProject = this.projectId;
  }
  updated() {} // A cache refresh has no persisted mutation intent or replay.

  render() {
    const address = this.address, feed = this.feed;
    if (!address || !feed) return nothing;
    const { path, branch, key } = address;
    const { row, state, pending, sending, checkOnly, disabled } = feed.state(key);
    const time = row?.observedAt ? new Date(row.observedAt).toLocaleString('ru-RU') : '';
    const items = row?.items ?? [];
    const showActivity = !sending && !checkOnly && pending?.phase !== 'unknown';
    const queued = showActivity && state === 'Queued';
    const running = showActivity && state === 'Running';
    const activity = queued ? 'Поиск MR в очереди' : running ? 'Ищем MR' : '';
    const error = row?.error || feed.readError || feed.storageError;
    const message = sending ? 'Отправляем запрос…' : checkOnly ? 'Статус MR недоступен. Нажмите для проверки.'
      : pending?.phase === 'unknown' ? 'Ответ потерян. Проверяем статус MR…'
      : activity || this.feedback
      || (error ? 'Не удалось обновить статусы MR' : time && !items.length ? 'MR не найдены' : !feed.rows ? 'Читаем статусы MR…' : '');
    const detail = [error, time && `Последняя проверка: ${time}`].filter(Boolean).join(' ');
    const refreshDisabled = disabled || !!activity;
    const refresh = html`<button type="button" class="mr-refresh" ?disabled=${refreshDisabled} aria-busy=${running}
      aria-label=${activity ? `${activity} · ${branch}` : `Обновить MR: ${branch}, ${path}${checkOnly ? ' — проверить статус' : ''}`}
      title=${activity ? nothing : checkOnly ? 'Проверить статус MR' : 'Обновить статус MR'}
      @click=${event => { if (!refreshDisabled) { event.stopPropagation(); void feed.refresh(this, path, branch); } }}>${icon(queued ? 'schedule' : 'refresh')}</button>`;
    return html`${items.map(mr => {
      const [label, tone, symbol] = status(mr);
      return html`<tg-tooltip .message=${`${mr.project} · ${mr.title} → ${mr.targetBranch} · ${time}`}><a class=${tone} href=${mr.url} target="_blank" rel="noopener noreferrer" @click=${event => event.stopPropagation()}>${icon(symbol)}MR !${mr.iid} · ${label}</a></tg-tooltip>`;
    })}${activity ? html`<tg-tooltip .message=${[activity, detail].filter(Boolean).join('\n')} @click=${event => event.stopPropagation()}>${refresh}</tg-tooltip>` : refresh}
      <span class=${activity ? 'hint sr-only' : 'hint'} role="status">${!activity && message && detail ? html`<tg-tooltip .message=${detail}>${message}</tg-tooltip>` : message}</span>`;
  }
}
customElements.define('tg-gitlab-mr-tag', MrTag);
