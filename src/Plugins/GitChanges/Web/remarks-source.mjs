import { LitElement, css, unsafeCSS } from 'lit';
import { PluginWidget, html, nothing, icon } from '../../UI/sdk.mjs';
import { remarkSourceChanged } from '../../UI/remark-source.mjs';
import { markdown } from '../../UI/markdown.mjs';
import '../../UI/ai-profile.mjs';
import { checkCommentLines, unknownLineRelevance } from './comment-line-relevance.mjs';
import styles from './remarks-source.scss';

const active = state => ['Queued', 'CreatingChat', 'Running', 'Uncertain'].includes(state);
const labels = { Pending: 'В очереди', Queued: 'В очереди', CreatingChat: 'Подготовка чата', Awaiting: 'ИИ отвечает', Running: 'Выполняется',
  Answered: 'Ответ ИИ', NeedsClarification: 'Нужно уточнение', Blocked: 'Недостаточно данных', Failed: 'Ошибка', Completed: 'Завершено',
  CompletedWithIssues: 'Завершено с замечаниями', Cancelled: 'Остановлено', Interrupted: 'Прервано', Uncertain: 'Исход не подтверждён' };
const label = state => labels[state] ?? state;
const uuid = value => typeof value === 'string' && /^[0-9a-f-]{36}$/i.test(value);
const at = value => value ? new Date(value).toLocaleString('ru-RU') : '';
const post = body => ({ method: 'POST', body: JSON.stringify(body) });
const profileOf = source => ({ model: source.profile?.model ?? '', variant: source.profile?.variant || null });

// This is the same owner workflow/durable browser address used before extraction.
// The server remains the only authority for receipts/decisions/assignments. No second store.
class Discussion {
  constructor(source, id) {
    this.source = source; this.id = id; this.project = source.projectId; this.directory = source.directory;
    this.address = `/api/plugins/git-changes/projects/${encodeURIComponent(this.project)}/`;
    this.key = `todograph:comment-discussion:v1:${this.project}:${this.directory}:${id}`;
    this.state = { items: [], runId: null }; this.loaded = false; this.loading = false; this.busy = false; this.error = ''; this.text = '';
    this.history = { items: [], nextBefore: null }; this.historyOpen = false; this.historyLoading = false; this.contextOpen = false; this.updatedAt = null;
    this.previousLimit = 6; this.receipts = new Set();
    try {
      this.text = sessionStorage.getItem(this.key + ':draft') ?? '';
      this.pending = JSON.parse(sessionStorage.getItem(this.key + ':pending') ?? 'null');
      if (this.pending && (!['action', 'control'].includes(this.pending.kind) || !uuid(this.pending.request?.requestId) ||
        this.pending.kind === 'action' && !['Reply', 'Reject', 'Accept'].includes(this.pending.request.action))) throw new Error('Invalid pending');
    } catch { this.storageBlocked = true; this.error = 'Сохранённый запрос повреждён. Проверьте историю; новые действия заблокированы.'; }
  }
  get item() { return this.source.items.find(item => item.id === this.id); }
  get execution() { return [...this.state.items].reverse().find(item => item.execution)?.execution; }
  get executionActive() { return this.state.items.some(item => item.execution && active(item.execution.status)); }
  get blocked() { return this.disposed || this.busy || this.pending || this.storageBlocked || !this.loaded || this.error || this.executionActive || this.source.blocked; }
  read(path, init) { return this.source.request(this.address + path, init); }
  notify() { if (!this.disposed) this.source.notify(); }
  edit(text) {
    this.text = text;
    try { sessionStorage.setItem(this.key + ':draft', text); } catch { this.error = 'Черновик остаётся на экране, но хранилище вкладки недоступно.'; }
    this.notify();
  }
  async load() {
    if (this.loading || this.disposed) return;
    this.loading = true; this.notify();
    try {
      const value = await this.read(`comments/${this.id}/discussion?` + new URLSearchParams({ directory: this.directory }));
      if (!Array.isArray(value.items)) throw new Error('История обсуждения не подтверждена.');
      if (!this.disposed) { this.state = value; this.loaded = true; this.updatedAt = new Date().toISOString(); if (!this.storageBlocked) this.error = ''; }
    } catch (error) { if (!this.disposed) this.error = error.message; }
    finally {
      this.loading = false; this.notify(); clearTimeout(this.timer);
      if (!this.disposed && this.executionActive) this.timer = setTimeout(() => void this.load(), 1800);
    }
  }
  can(action) {
    const item = this.item;
    if (this.blocked || !item?.latestReply?.reply || item.resolved) return false;
    if (action !== 'Reject' && !this.source.profile?.ready) return false;
    if (action === 'Reply' && !this.text.trim()) return false;
    return action !== 'Accept' || !this.state.items.some(entry => entry.request.action === 'Accept' && entry.request.replySequence === item.latestReply.sequence && !entry.error);
  }
  async act(action) {
    if (!this.can(action)) return;
    const item = this.item;
    return this.send({ kind: 'action', request: { requestId: crypto.randomUUID(), action, expectedRevision: item.revision,
      replySequence: item.latestReply.sequence, text: this.text.trim(), ...profileOf(this.source), expectedRunId: this.state.runId } });
  }
  control(execution, action) {
    if (this.busy || this.pending || this.storageBlocked || this.source.blocked) return;
    return this.send({ kind: 'control', id: execution.id, request: { requestId: crypto.randomUUID(), action, expectedRevision: execution.revision } });
  }
  async send(pending) {
    if (this.busy || this.disposed) return;
    try { sessionStorage.setItem(this.key + ':pending', JSON.stringify(pending)); }
    catch { this.error = 'RequestId не сохранён. Действие не отправлено.'; this.notify(); return; }
    this.pending = pending; this.busy = true; this.error = ''; this.notice = ''; this.notify();
    try {
      const receipt = await this.read(pending.kind === 'action' ? `comments/${this.id}/actions` : `comment-executions/${pending.id}/control`, post(pending.request));
      if (pending.kind === 'action' && pending.request.action === 'Reply' && (receipt.requestId !== pending.request.requestId || receipt.commentIds?.length !== 1 || receipt.commentIds[0] !== this.id) ||
          pending.kind === 'action' && pending.request.action === 'Reject' && (receipt.requestId !== pending.request.requestId || receipt.action !== 'Reject') ||
          pending.kind === 'action' && pending.request.action === 'Accept' && (receipt.requestId !== pending.request.requestId || !receipt.id) ||
          pending.kind === 'control' && receipt.id !== pending.id) throw new Error('Квитанция действия не подтверждена.');
      sessionStorage.removeItem(this.key + ':pending'); this.pending = null;
      if (pending.kind === 'action' && this.text.trim() === pending.request.text) { sessionStorage.removeItem(this.key + ':draft'); this.text = ''; }
      this.notice = pending.kind === 'control' ? 'Состояние исполнения проверено.' : pending.request.action === 'Accept' ? 'Предложение передано исполнителю. Без коммита, push и закрытия замечания.' : pending.request.action === 'Reject' ? 'Предложение отклонено. Код не менялся.' : 'Ответ сохранён и передан ИИ только по этому замечанию.';
      if (!this.disposed) { await this.load(); await this.source.refreshRemarks(); }
    } catch (error) {
      if (this.disposed) return;
      if ([400, 403, 404, 409].includes(error.status) && pending.kind === 'action') {
        await this.load(); const recorded = this.state.items.find(item => item.request.requestId === pending.request.requestId);
        if (this.loaded && !this.error && (!recorded || recorded.error)) { sessionStorage.removeItem(this.key + ':pending'); this.pending = null; }
      }
      this.error = error.message + (this.pending ? ' Проверяйте только исходный RequestId; новый запрос не создаётся.' : '');
    } finally { this.busy = false; this.notify(); }
  }
  resetStorage() {
    if (this.busy || !confirm('История и исходный запрос проверены? Сбросить только повреждённую запись вкладки, не выполняя действий?')) return;
    try { sessionStorage.removeItem(this.key + ':pending'); this.pending = null; this.storageBlocked = false; this.error = ''; void this.load(); }
    catch { this.error = 'Хранилище вкладки недоступно; действия заблокированы.'; } this.notify();
  }
  async loadHistory(more = false) {
    if (this.historyLoading || this.disposed) return;
    this.historyOpen = true; this.historyLoading = true; this.historyError = ''; this.notify();
    try {
      const query = more && this.history.nextBefore ? '?before=' + this.history.nextBefore : '';
      const [detail, page] = await Promise.all([this.detail ? Promise.resolve(this.detail) : this.read(`review/comments/${this.id}`), this.read(`review/comments/${this.id}/replies` + query)]);
      if (detail.comment?.id !== this.id || !Array.isArray(page.items) || more && page.nextBefore != null && page.nextBefore >= this.history.nextBefore) throw new Error('Адрес/история ответа не подтверждены.');
      if (!this.disposed) { this.detail = detail; this.history = { ...page, items: more ? [...this.history.items, ...page.items] : page.items }; }
    } catch (error) { if (!this.disposed) this.historyError = error.message; }
    finally { this.historyLoading = false; this.notify(); }
  }
  dispose() { this.disposed = true; clearTimeout(this.timer); }
}

export class LocalRemarksSource extends PluginWidget {
  static properties = { ...PluginWidget.properties, items: { state: true }, loading: { state: true }, loaded: { state: true }, readError: { state: true }, updatedAt: { state: true }, profile: { state: true } };
  static styles = [PluginWidget.styles, css`${unsafeCSS(styles)}`];
  constructor() {
    super(); this.pluginId = 'git-changes'; this.items = []; this.controllers = new Map(); this.panels = new Set(); this.loading = false; this.loaded = false;
    this.readError = ''; this.updatedAt = null; this.profile = null; this.nextBefore = null; this.relevance = {}; this.scopeRevision = 0; this.evidenceRevision = 0;
    this.lifetime = new AbortController();
  }
  get storageKey() { return `todograph:worktree-review-pending:v1:${this.projectId}`; }
  get blocked() { return this.busy || !!this.reviewPending || this.storageBlocked || !this.loaded || !!this.readError; }
  get profileAddress() { return { projectId: this.projectId, pluginId: this.pluginId, purpose: 'remarks', directory: this.directory, legacyPurpose: 'remarks' }; }
  updated(changed) {
    if (!changed.has('context')) return;
    const key = JSON.stringify([this.projectId, this.directory, this.context?.epoch ?? 0]);
    if (this.scopeKey !== key) {
      this.lifetime.abort(); this.lifetime = new AbortController();
      this.scopeKey = key; this.scopeRevision++; clearTimeout(this.poll);
      for (const controller of this.controllers.values()) controller.dispose(); this.controllers.clear();
      for (const panel of [...this.panels]) panel.remove(); this.panels.clear();
      this.items = []; this.loaded = false; this.loading = false; this.readError = ''; this.updatedAt = null; this.nextBefore = null;
      this.profile = null; this.relevance = {}; this.busy = false; this.notice = ''; this.error = ''; this.reviewPending = null; this.storageBlocked = false;
      try {
        this.reviewPending = JSON.parse(sessionStorage.getItem(this.storageKey) ?? 'null');
        if (this.reviewPending && (!['comment', 'job', 'comment-job', 'decision'].includes(this.reviewPending.kind) || !uuid(this.reviewPending.request?.requestId))) throw new Error('Invalid pending');
      } catch { this.storageBlocked = true; this.error = 'Сохранённая отправка повреждена. Проверьте историю; новые запросы заблокированы.'; }
      if (this.projectId && this.directory) void this.refreshRemarks();
    } else if (this.context?.active && !changed.get('context')?.active) void this.refreshRemarks();
  }
  connectedCallback() { super.connectedCallback(); this.disposed = false; this.requestUpdate('context'); }
  disconnectedCallback() {
    super.disconnectedCallback();
    queueMicrotask(() => { if (!this.isConnected) { this.disposed = true; this.scopeRevision++; this.lifetime.abort(); clearTimeout(this.poll); for (const controller of this.controllers.values()) controller.dispose(); for (const panel of [...this.panels]) panel.remove(); this.panels.clear(); this.scopeKey = null; } });
  }
  request(path, init = {}) { return super.request(path, { ...init, signal: this.lifetime.signal }); }
  notify() { if (this.disposed) return; this.requestUpdate(); for (const panel of this.panels) panel.requestUpdate(); this.dispatchEvent(new Event(remarkSourceChanged)); }
  controller(id) {
    if (!this.items.some(item => item.id === id)) throw new Error('Remark is not current');
    if (!this.controllers.has(id)) { const controller = new Discussion(this, id); this.controllers.set(id, controller); void controller.load(); }
    return this.controllers.get(id);
  }
  async refreshRemarks(more = false) {
    if (this.disposed || !this.projectId || !this.directory || more && this.nextBefore == null) return;
    if (this.loading) { if (!more) this.refreshAgain = true; return; }
    const revision = this.scopeRevision, directory = this.directory, base = this.url('review/comments'), wanted = more ? 0 : this.items.length;
    this.loading = true; this.notify();
    try {
      const query = new URLSearchParams({ directory }); if (more) query.set('before', String(this.nextBefore));
      let page = await this.request(base + '?' + query);
      const apply = value => {
        if (!Array.isArray(value.items) || !Number.isInteger(value.totalCount) || !Number.isInteger(value.openCount) || value.items.some(item => !uuid(item.id) || typeof item.text !== 'string' || !item.target)) throw new Error('Снимок локальных замечаний не подтверждён.');
      };
      apply(page); if (revision !== this.scopeRevision || this.disposed) return;
      const previous = this.items;
      this.items = more ? [...this.items, ...page.items.filter(item => !this.items.some(old => old.id === item.id))] : [...page.items, ...previous.filter(item => !page.items.some(next => next.id === item.id))];
      this.summary = page; this.nextBefore = page.nextBefore;
      if (!this.loaded) this.updatedAt = new Date().toISOString();
      this.loaded = true; this.notify();
      while (!more && page.nextBefore != null && page.items.length < wanted) {
        const before = page.nextBefore, older = await this.request(base + '?' + new URLSearchParams({ directory, before: String(before) })); apply(older);
        if (older.nextBefore != null && older.nextBefore >= before) throw new Error('Курсор локальных замечаний повторился.');
        if (revision !== this.scopeRevision || this.disposed) return;
        page = { ...page, nextBefore: older.nextBefore, items: [...page.items, ...older.items.filter(item => !page.items.some(old => old.id === item.id))] };
      }
      if (revision !== this.scopeRevision || this.disposed) return;
      if (!more) this.items = page.items;
      this.nextBefore = page.nextBefore; this.summary = page; this.readError = ''; this.updatedAt = new Date().toISOString();
      // Independent per-discussion reads; none is a barrier for the ready source/list.
      for (const controller of this.controllers.values()) if (this.items.some(item => item.id === controller.id)) void controller.load();
      void this.checkRelevance(revision, [...this.items]);
    } catch (error) { if (revision === this.scopeRevision && !this.disposed) this.readError = error.message; }
    finally {
      if (revision === this.scopeRevision && !this.disposed) {
        this.loading = false; this.notify(); clearTimeout(this.poll);
        if (this.refreshAgain) { this.refreshAgain = false; void this.refreshRemarks(); }
        else if (this.summary?.activeJob || [...this.controllers.values()].some(controller => controller.executionActive)) this.poll = setTimeout(() => void this.refreshRemarks(), 1800);
      }
    }
  }
  loadMoreRemarks() { return this.refreshRemarks(true); }
  async checkRelevance(revision, items) {
    const directory = this.directory, base = this.url(''), evidence = ++this.evidenceRevision;
    const result = await checkCommentLines(items, directory, id => this.request(base + `review/comments/${id}`), request => this.request(base + 'line-sources', post(request)));
    if (!this.disposed && revision === this.scopeRevision && evidence === this.evidenceRevision) { this.relevance = result; this.notify(); }
  }
  readRemarks() {
    return { scope: { projectId: this.projectId, directory: this.directory, epoch: this.context?.epoch ?? 0 }, loaded: this.loaded, loading: this.loading,
      presentation: { kind: 'local', label: 'Локальное', icon: 'sticky_note_2', tone: 'blue' },
      error: this.readError || null, updatedAt: this.updatedAt, hasMore: this.nextBefore != null,
      items: this.loaded ? this.items.map(item => {
        const reply = item.latestReply, controller = this.controllers.get(item.id), execution = controller?.execution, line = item.target.line;
        const state = item.resolved ? 'Resolved' : execution && controller.state.items.some(turn => turn.execution?.id === execution.id && turn.request.replySequence === reply?.sequence) ? execution.status : reply?.status;
        return { key: item.id, createdAt: item.createdAt, text: item.text, format: 'plain', author: null, path: item.target.path,
          lineLabel: line ? `${line.side === 'Old' ? 'Было' : 'Стало'} · L${line.number}${line.endNumber > line.number ? '–' + line.endNumber : ''}` : 'Весь файл',
          closedLocally: item.resolved, status: { label: item.resolved ? 'Закрыто' : state ? label(state) : 'Не обработано', tone: item.resolved ? 'success' : ['Failed', 'Blocked', 'Uncertain'].includes(state) || state && !labels[state] ? 'error' : ['Pending', 'CreatingChat', 'Awaiting', 'Running', 'Queued', 'NeedsClarification'].includes(state) ? 'pending' : 'neutral' },
          externalStatus: null, hasAnalysis: !!reply, code: line ? { state: 'ready', path: line.side === 'Old' ? item.target.oldPath ?? item.target.path : item.target.path, firstLine: line.number, text: line.text } : null };
      }) : [] };
  }
  createRemarkPanel(key, kind) { if (!['discussion', 'context'].includes(kind)) throw new Error('Unsupported remark panel'); return this.panel(key, kind); }
  createRemarkCardPanel(key, kind) { if (!['answer', 'actions'].includes(kind)) throw new Error('Unsupported card panel'); return this.panel(key, kind); }
  panel(key, kind) { this.controller(key); const panel = document.createElement('tg-local-remark-panel'); panel.source = this; panel.remarkKey = key; panel.kind = kind; return panel; }
  async command(kind, item = null, replay = false) {
    if (this.busy || !replay && (this.blocked || kind !== 'decision' && (!this.profile?.ready || this.summary?.activeJob || item?.resolved))) return;
    const pending = replay ? this.reviewPending : { kind, ...(item ? { id: item.id } : {}), request: { requestId: crypto.randomUUID(),
      ...(kind === 'decision' ? { expectedRevision: item.revision, resolved: !item.resolved } : kind === 'comment-job' ? { expectedRevision: item.revision, ...profileOf(this) } : { directory: this.directory, ...profileOf(this) }) } };
    if (!pending || this.storageBlocked) return;
    const storageKey = this.storageKey, scope = this.scopeRevision, address = this.url('');
    try { sessionStorage.setItem(storageKey, JSON.stringify(pending)); } catch { this.error = 'RequestId не сохранён. Действие не отправлено.'; this.notify(); return; }
    this.reviewPending = pending; this.busy = true; this.error = ''; this.notify();
    try {
      const path = pending.kind === 'comment' ? 'review/comments' : pending.kind === 'job' ? 'review/jobs' : pending.kind === 'comment-job' ? `comments/${pending.id}/review` : `review/comments/${pending.id}/decision`;
      const receipt = await this.request(address + path, post(pending.request));
      if (pending.kind === 'decision' ? receipt.requestId !== pending.request.requestId || receipt.commentId !== pending.id || receipt.revision !== pending.request.expectedRevision + 1 || receipt.resolved !== pending.request.resolved
        : pending.kind === 'comment' ? !receipt.comment?.id || receipt.comment.text !== pending.request.text || receipt.comment.target.fileId !== pending.request.fileId || receipt.comment.target.comparison !== pending.request.comparison ||
            receipt.comment.target.fileVersion.id !== pending.request.expectedVersion?.id || receipt.comment.target.fileVersion.kind !== pending.request.expectedVersion?.kind ||
            receipt.comment.target.line?.side !== pending.request.line?.side || receipt.comment.target.line?.number !== pending.request.line?.number ||
            (receipt.comment.target.line?.endNumber ?? receipt.comment.target.line?.number) !== (pending.request.line?.endNumber ?? pending.request.line?.number)
          : receipt.requestId !== pending.request.requestId || !receipt.jobId || !receipt.commentIds?.length || pending.kind === 'comment-job' && (receipt.commentIds.length !== 1 || receipt.commentIds[0] !== pending.id)) throw new Error('Квитанция исходного запроса не подтверждена.');
      sessionStorage.removeItem(storageKey);
      if (scope === this.scopeRevision && !this.disposed) { this.reviewPending = null; this.notice = pending.kind === 'decision' ? 'Решение сохранено.' : 'Исходный запрос подтверждён; код автоматически не менялся.'; await this.refreshRemarks(); }
    } catch (error) {
      if (scope !== this.scopeRevision || this.disposed) return;
      if (!replay && [400, 403, 404, 409].includes(error.status)) { sessionStorage.removeItem(storageKey); this.reviewPending = null; }
      this.error = error.message + (this.reviewPending ? ' Исход неизвестен; проверяйте только этот RequestId.' : '');
    } finally { if (scope === this.scopeRevision && !this.disposed) { this.busy = false; this.notify(); } }
  }
  resetStorage() {
    if (!confirm('Исходная история/запрос проверены? Сбросить только повреждённую запись вкладки?')) return;
    try { sessionStorage.removeItem(this.storageKey); this.storageBlocked = false; this.reviewPending = null; this.error = ''; } catch { this.error = 'Хранилище недоступно.'; } this.notify();
  }
  render() {
    const job = this.summary?.activeJob ?? this.summary?.latestJob;
    return html`<section class="source-controls" aria-label="Локальные замечания Diff" aria-busy=${this.loading && !this.loaded}>
      <div class="source-command-bar"><tg-ai-profile .address=${this.profileAddress} .disabled=${!!this.busy || !!this.reviewPending} modelLabel="Модель ревью" variantLabel="Режим модели ревью" @profilechange=${event => { this.profile = event.detail; this.notify(); }}></tg-ai-profile>
      <div class="source-actions"><button class="start-review" type="button" ?disabled=${this.blocked || !this.profile?.ready || !!this.summary?.activeJob || !this.summary?.openCount} @click=${() => this.command('job')}>${icon('auto_awesome')}Разобрать все открытые локальные</button></div></div>
      <p class="hint safety-hint">${icon('info')}Разбор ИИ не меняет код. Правки — только после отдельного «Принять и выполнить». Закрытие замечания — отдельное решение человека.</p>
      ${this.loading && !this.loaded ? html`<p role="status"><span class="preloader"></span>Читаем локальные замечания…</p>` : nothing}
      ${job ? html`<p class="job" role="status">${label(job.status)} · ${job.completed} из ${job.total} · ошибок ${job.failed} · требуют решения ${job.needsAttention}</p>` : nothing}
      ${this.error ? html`<p class="error" role="alert">${this.error}</p>` : nothing}${this.notice ? html`<p class="notice" role="status">${this.notice}</p>` : nothing}
      ${this.reviewPending ? html`<p class="hint">Исходный RequestId: <code>${this.reviewPending.request.requestId}</code></p><button type="button" ?disabled=${this.busy} @click=${() => this.command('', null, true)}>Проверить исходный запрос</button>` : nothing}
      ${this.storageBlocked ? html`<button type="button" ?disabled=${this.busy} @click=${this.resetStorage}>История проверена — сбросить повреждённую запись вкладки</button>` : nothing}
    </section>`;
  }
}

export class LocalRemarkPanel extends LitElement {
  static properties = { source: { attribute: false }, remarkKey: { attribute: false }, kind: { attribute: false }, followingLatest: { state: true } };
  static styles = [PluginWidget.styles, css`${unsafeCSS(styles)}`];
  constructor() { super(); this.followingLatest = true; }
  connectedCallback() { super.connectedCallback(); this.source?.panels.add(this); }
  disconnectedCallback() { const source = this.source; source?.panels.delete(this); super.disconnectedCallback(); queueMicrotask(() => { if (!this.isConnected && this.source === source) { this.source = null; this.scrollObserver?.disconnect(); this.transcript = null; } }); }
  updated() {
    const transcript = this.renderRoot.querySelector('.chat-transcript');
    if (transcript === this.transcript) return;
    this.scrollObserver?.disconnect(); this.transcript = transcript;
    if (!transcript) return;
    this.followingLatest = true;
    this.scrollObserver = new ResizeObserver(() => { if (this.followingLatest) transcript.scrollTop = transcript.scrollHeight; });
    this.scrollObserver.observe(transcript.querySelector('.chat-messages'));
    transcript.scrollTop = transcript.scrollHeight;
  }
  trackScroll(event) {
    const viewport = event.currentTarget;
    this.followingLatest = viewport.scrollHeight - viewport.clientHeight - viewport.scrollTop <= 24;
  }
  showLatest() { this.followingLatest = true; if (this.transcript) this.transcript.scrollTop = this.transcript.scrollHeight; }
  render() {
    const source = this.source, controller = source?.controllers.get(this.remarkKey), item = controller?.item;
    if (!source?.isConnected || !item) return nothing;
    if (this.kind === 'answer') return this.answer(controller, item);
    if (this.kind === 'actions') return this.actions(controller, item);
    if (this.kind === 'context') return this.history(controller);
    return html`${this.answer(controller, item)}${this.actions(controller, item)}`;
  }
  turn(entry) {
    const controller = this.source.controllers.get(this.remarkKey), requestId = entry.request.requestId;
    return html`<article class="human-turn" data-author="human" data-request-id=${requestId}><header><span class="role-avatar human-avatar">${icon('person')}</span><strong>Вы</strong><span>${entry.request.action === 'Accept' ? 'Приняли предложение' : entry.request.action === 'Reject' ? 'Отклонили предложение' : 'Сообщение'}</span><time>${at(entry.createdAt)}</time></header>
      ${entry.request.text ? html`<p class="plain">${entry.request.text}</p>` : nothing}
      ${entry.error ? html`<p class="error" role="alert">Не запущено: ${entry.error}</p>` : !entry.receipt ? html`<p class="error">Квитанция не подтверждена; новый запрос не создавайте.</p>` : nothing}
      <button class="receipt-action" type="button" @click=${() => { if (controller.receipts.has(requestId)) controller.receipts.delete(requestId); else controller.receipts.add(requestId); controller.notify(); }}>Квитанция действия</button>
      ${controller.receipts.has(requestId) ? html`<pre>${JSON.stringify({ request: entry.request, receipt: entry.receipt, error: entry.error }, null, 2)}</pre>` : nothing}
    </article>${entry.execution ? html`<section class="execution" data-author="executor" data-execution-id=${entry.execution.id} data-state=${entry.execution.status} aria-label="Исполнение принятого предложения"><header><span class="role-avatar executor-avatar">${icon('build')}</span><strong>Исполнитель</strong><span>${label(entry.execution.status)}</span></header>${entry.execution.result?.summary ? markdown(entry.execution.result.summary) : nothing}${entry.execution.result?.evidence ? html`<section class="execution-evidence" aria-label="Проверки и ограничения исправления"><strong>Проверки и ограничения</strong>${markdown(entry.execution.result.evidence)}</section>` : nothing}${entry.execution.error ? html`<p class="error" role="alert">${entry.execution.error}</p>` : nothing}
      ${entry.execution.chatId ? html`<a href=${'/api/opencode/chats/' + encodeURIComponent(entry.execution.chatId)} target="_blank" rel="noopener noreferrer">Чат исполнителя</a>` : nothing}<p class="hint">Результат исполнителя не закрывает замечание автоматически.</p></section>` : nothing}`;
  }
  answer(controller, item) {
    const reply = item.latestReply, groups = new Map();
    for (const entry of controller.state.items) { if (!groups.has(entry.request.replySequence)) groups.set(entry.request.replySequence, []); groups.get(entry.request.replySequence).push(entry); }
    const previous = [...groups].filter(([sequence]) => sequence !== reply?.sequence).sort(([left], [right]) => left - right);
    const visible = previous.filter(([, entries], index) => index === 0 || index >= previous.length - controller.previousLimit ||
      entries.some(entry => !entry.receipt && !entry.error || entry.execution && (active(entry.execution.status) || entry.execution.id === controller.execution?.id)));
    return html`<section class="discussion" aria-label="Чат по замечанию" aria-busy=${controller.loading && !controller.loaded || controller.busy}><header class="chat-heading"><strong>Чат по замечанию</strong><span>Координатор — разбор · Исполнитель — правки</span></header>
      <div class="chat-transcript" role="region" aria-label="Сообщения чата" tabindex="0" @scroll=${this.trackScroll}><div class="chat-messages">
      ${visible.map(([sequence, entries], index) => html`<div class="dialogue-turn" data-reply-sequence=${sequence}><section class="answer" data-author="coordinator"><header><span class="role-avatar coordinator-avatar">${icon('forum')}</span><strong>Координатор</strong><span>Разбор · #${sequence}</span></header>${markdown(entries[0].replyText)}</section>${entries.map(entry => this.turn(entry))}</div>${index === 0 && previous.length > visible.length ? html`<button type="button" @click=${() => { controller.previousLimit += 6; controller.notify(); }}>Предыдущие сообщения · ещё ${previous.length - visible.length}</button>` : nothing}`)}
      <div class="dialogue-turn current-turn" data-reply-sequence=${reply?.sequence ?? ''}><section class="answer" data-author="coordinator" aria-label="Последний ответ ИИ"><header><span class="role-avatar coordinator-avatar">${icon('forum')}</span><strong>Координатор</strong><span>${reply ? label(reply.status) + ' · #' + reply.sequence : 'Ещё не передано ИИ'}</span>${reply?.chatId ? html`<a href=${'/api/opencode/chats/' + encodeURIComponent(reply.chatId)} target="_blank" rel="noopener noreferrer">Чат ИИ</a>` : nothing}</header>
        ${reply?.reply ? markdown(reply.reply) : nothing}${reply?.error ? html`<p class="error" role="alert">${reply.error}</p>` : nothing}
      </section>${(groups.get(reply?.sequence) ?? []).map(entry => this.turn(entry))}</div></div></div>
      ${!this.followingLatest ? html`<button type="button" @click=${this.showLatest}>${icon('arrow_downward')}К последним сообщениям</button>` : nothing}
      ${controller.state.items.filter(entry => entry.execution && active(entry.execution.status)).map(entry => html`<section class="live-execution"><p role="status">Исполнитель · ${label(entry.execution.status)}</p><div class="actions"><button type="button" ?disabled=${controller.busy || !!controller.pending || this.source.blocked} @click=${() => controller.control(entry.execution, 'stop')}>Остановить исполнение</button><button type="button" ?disabled=${controller.busy || !!controller.pending || this.source.blocked} @click=${() => controller.control(entry.execution, 'reconcile')}>Проверить исходное исполнение</button></div></section>`)}
      ${controller.loading && !controller.loaded ? html`<p role="status"><span class="preloader"></span>Читаем обсуждение…</p>` : nothing}
      ${controller.error ? html`<p class="error" role="alert">${controller.error}</p><button type="button" ?disabled=${controller.loading} @click=${() => controller.load()}>Повторить чтение обсуждения</button>` : nothing}
      ${controller.updatedAt ? html`<p class="hint">Обсуждение получено: <time datetime=${controller.updatedAt}>${at(controller.updatedAt)}</time></p>` : nothing}
      ${controller.busy ? html`<p role="status"><span class="preloader"></span>Подтверждаем действие…</p>` : nothing}${controller.notice ? html`<p class="notice" role="status">${controller.notice}</p>` : nothing}
      ${controller.pending ? html`<p class="error" role="alert">Исход запроса ${controller.pending.request.requestId} не подтверждён. Другой RequestId не создаётся.</p><button type="button" ?disabled=${controller.busy} @click=${() => controller.send(controller.pending)}>Проверить исходное действие</button>` : nothing}
      ${controller.storageBlocked ? html`<button type="button" @click=${() => controller.resetStorage()}>История проверена — сбросить повреждённую запись</button>` : nothing}
      ${reply ? html`<div class="chat-composer"><textarea rows="1" maxlength="8000" aria-label="Сообщение координатору" aria-description="Отправка сообщения — только обсуждение. Правки и закрытие замечания подтверждаются отдельно." placeholder="Сообщение координатору…" ?disabled=${controller.busy} .value=${controller.text} @input=${event => controller.edit(event.target.value)}></textarea><button type="button" class="primary send-message" aria-label="Отправить" title="Отправить сообщение. Правки запускаются отдельно." ?disabled=${!controller.can('Reply')} @click=${() => { this.showLatest(); return controller.act('Reply'); }}>${icon('send')}</button></div>
        <section class="proposal-decision"><strong>Последнее предложение координатора · #${reply.sequence}</strong>${!this.followingLatest ? html`<p class="hint">Чтобы принять или отклонить предложение, вернитесь к последним сообщениям.</p>` : nothing}<div class="actions" role="group" aria-label="Решение по предложению координатора"><button type="button" ?disabled=${!controller.can('Accept') || !this.followingLatest} @click=${() => controller.act('Accept')}>Принять и выполнить</button><button type="button" ?disabled=${!controller.can('Reject') || !this.followingLatest} @click=${() => controller.act('Reject')}>Отклонить предложение</button></div></section>` : nothing}
    </section>`;
  }
  actions(controller, item) {
    const source = this.source, relevance = source.relevance[item.id] ?? unknownLineRelevance();
    return html`<section class="comment-actions" aria-label="Действия по локальному замечанию">
      <div class="actions"><button type="button" ?disabled=${source.blocked || !source.profile?.ready || !!source.summary?.activeJob || item.resolved} @click=${() => source.command('comment-job', item)}>Разобрать это замечание</button>
        <button type="button" ?disabled=${source.blocked} @click=${() => source.command('decision', item)}>${item.resolved ? 'Открыть заново' : 'Закрыть замечание'}</button>
        <button type="button" @click=${() => { controller.contextOpen = !controller.contextOpen; if (controller.contextOpen) void controller.loadHistory(); controller.notify(); }}>Исходная версия и история ответов</button></div>
      <p class="hint">${item.target.comparison} · ${item.target.path} · ${item.target.line ? html`<span title=${relevance.reason}>${relevance.label}${relevance.currentNumber ? ' · L' + relevance.currentNumber : ''}</span>` : 'Весь файл'} · ${at(item.createdAt)}</p>
      ${controller.contextOpen ? this.history(controller) : nothing}
    </section>`;
  }
  history(controller) {
    return html`<section class="history" aria-label="Сохранённая исходная версия и ответы"><p class="hint">Это сохранённый исходный Diff, не текущий рабочий файл.</p>
      ${controller.historyLoading && !controller.detail ? html`<p role="status"><span class="preloader"></span>Читаем исходную версию…</p>` : nothing}
      ${controller.historyError ? html`<p class="error" role="alert">${controller.historyError}</p>` : nothing}
      ${controller.detail ? html`<pre>${controller.detail.patch ?? 'Исходный patch недоступен.'}</pre>${controller.history.items.map(reply => html`<section><header><strong>${label(reply.status)} · #${reply.sequence}</strong><time>${at(reply.completedAt)}</time>${reply.chatId ? html`<a href=${'/api/opencode/chats/' + encodeURIComponent(reply.chatId)} target="_blank" rel="noopener noreferrer">Исходный чат ИИ</a>` : nothing}</header>${reply.reply ? markdown(reply.reply) : html`<p>${reply.error ?? 'Обработка ещё не завершена.'}</p>`}</section>`)}` : nothing}
      <button type="button" ?disabled=${controller.historyLoading} @click=${() => controller.loadHistory()}>Перечитать исходную версию и историю</button>
      ${controller.history.nextBefore != null ? html`<button type="button" ?disabled=${controller.historyLoading} @click=${() => controller.loadHistory(true)}>Предыдущие ответы</button>` : nothing}
    </section>`;
  }
}
if (!customElements.get('tg-local-remark-panel')) customElements.define('tg-local-remark-panel', LocalRemarkPanel);
if (!customElements.get('tg-local-remarks-source')) customElements.define('tg-local-remarks-source', LocalRemarksSource);
