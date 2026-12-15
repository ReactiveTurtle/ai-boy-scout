import { PluginWidget, html, nothing, icon, uiButton } from 'todograph:ui/sdk.mjs';
import { css, unsafeCSS } from 'lit';
import { repeat } from 'lit/directives/repeat.js';
import '../../UI/ai-profile.mjs';
import { markdown } from './markdown.mjs';
import styles from './styles.scss';
import './coordinator-connection.mjs';
import './coordinator-history.mjs';
import './external-chat.mjs';

const states = { Recorded: 'Записано', Queued: 'В очереди · ждёт свободный Worktree', CreatingChat: 'Подготовка исполнителя', Running: 'Исполнитель работает',
  Completed: 'Исполнитель вернул результат', Blocked: 'Нужны вводные или исправление', Cancelled: 'Остановлено', Interrupted: 'Прервано', Uncertain: 'Исход не подтверждён' };
const messageStates = { Pending: 'Сохранено · ожидает разбора', Reviewing: 'Координатор разбирает сообщение', Applying: 'Передача этапу', Applied: 'Передано штатному исполнителю этапа', Recorded: 'Ответ сохранён', Failed: 'Действие не применено' };
const terminal = state => ['Completed', 'Blocked', 'Cancelled', 'Interrupted'].includes(state);
const processStates = { Running: 'Выполняется', WaitingForUser: 'Нужен ваш ответ', WaitingForFeedback: 'Ожидание исправления', WaitingForGitLabReview: 'Ожидание GitLab', Completed: 'Завершён', Blocked: 'Заблокирован', Stopping: 'Останавливается', Stopped: 'Остановлен', Superseded: 'История' };
class DevelopmentChat extends PluginWidget {
  static properties = { ...PluginWidget.properties, state: { state: true }, loading: { state: true }, stale: { state: true }, draft: { state: true }, files: { state: true },
    models: { state: true }, model: { state: true }, variant: { state: true }, modelsError: { state: true }, unread: { state: true }, latestNotice: { state: true },
    following: { state: true }, controlPending: { state: true }, readError: { state: true }, historyOpen: { state: true }, expanded: { state: true }, profileState: { state: true }, externalOpen: { state: true }, nativeView: { state: true } };
  static styles = [PluginWidget.styles, css`${unsafeCSS(styles)}`];
  constructor() {
    super(); this.pluginId = 'development-chat'; this.state = null; this.loading = false; this.stale = false; this.draft = ''; this.files = [];
    this.models = null; this.model = ''; this.variant = ''; this.modelsError = ''; this.readError = ''; this.unread = 0; this.latestNotice = ''; this.following = true;
    this.ticket = 0; this.address = ''; this.seen = new Set(); this.seenLoaded = false; this.pending = null; this.controlPending = null; this.profileInitialized = false;
    this.historyOpen = false; this.expanded = false;
    this.externalOpen = false;
    this.nativeView = true;
    this.profileState = { model: '', variant: '', ready: false, loading: true, error: '' };
  }
  get identity() { return `${this.projectId}:${this.context.ownerId ?? this.context.directory ?? ''}`; }
  get storage() { return `todograph:development-dialog:v1:${this.identity}`; }
  get directory() { return this.context?.directory ?? this.state?.directory ?? ''; }
  endpoint(before = null, requestId = null) {
    const query = new URLSearchParams();
    if (this.context.ownerId) query.set('ownerId', this.context.ownerId); else if (this.directory) query.set('directory', this.directory);
    if (before) query.set('before', before); if (requestId) query.set('requestId', requestId);
    return this.url('dialog') + '?' + query;
  }
  updated(changed) {
    if (changed.has('context') && this.address !== this.identity) {
      this.ticket++; this.address = this.identity; this.state = null; this.loading = false; this.busy = false; this.stale = false; this.models = null; this.profileInitialized = false; this.error = ''; this.readError = ''; this.modelsError = '';
      this.files = []; this.model = ''; this.variant = ''; this.following = true; this.seenLoaded = false; this.latestNotice = ''; this.unread = 0;
      this.historyOpen = false; this.notice = '';
      this.profileState = { model: '', variant: '', ready: false, loading: true, error: '' };
      try {
        this.draft = sessionStorage.getItem(this.storage + ':draft') ?? '';
        this.pending = JSON.parse(sessionStorage.getItem(this.storage + ':pending') ?? 'null');
        this.controlPending = JSON.parse(sessionStorage.getItem(this.storage + ':control') ?? 'null');
        this.externalOpen = localStorage.getItem(this.storage + ':connect-open') === 'true';
        this.nativeView = localStorage.getItem(this.storage + ':view') !== 'product';
      } catch { this.pending = { invalid: true }; this.error = 'Локальная запись отправки повреждена. Новая отправка заблокирована; проверьте историю.'; }
      try { this.seen = new Set(JSON.parse(localStorage.getItem(this.storage + ':seen') ?? '[]')); this.seenLoaded = localStorage.getItem(this.storage + ':seen') !== null; }
      catch { this.seen = new Set(); this.seenLoaded = false; }
      if (this.projectId && (this.context.ownerId || this.directory) && (!this.nativeView || !this.directory)) { void this.load(); if (!this.nativeView) void this.loadModels(); }
    }
    if (changed.has('state') && this.following) this.followLatest();
  }
  connectedCallback() {
    super.connectedCallback(); this.onFocus = () => { this.renderRoot.querySelector('textarea')?.focus(); this.renderRoot.querySelector('tg-external-chat')?.focusComposer(); }; this.addEventListener('focuscomposer', this.onFocus);
    this.onFullscreen = () => { this.expanded = document.fullscreenElement === this; };
    document.addEventListener('fullscreenchange', this.onFullscreen);
    this.onMediaLoad = () => this.followLatest(); this.renderRoot.addEventListener('load', this.onMediaLoad, true);
    void this.updateComplete.then(() => {
      if (!this.isConnected) return;
      this.scrollObserver = new ResizeObserver(() => this.followLatest());
      for (const node of this.renderRoot.querySelectorAll('.transcript, .messages')) this.scrollObserver.observe(node);
    });
    this.timer = setInterval(() => { if (!this.nativeView && !this.loading && !this.busy && this.address) void this.load(); }, 1800);
  }
  disconnectedCallback() { clearInterval(this.timer); this.scrollObserver?.disconnect(); cancelAnimationFrame(this.scrollFrame); this.scrollFrame = null; this.renderRoot.removeEventListener('load', this.onMediaLoad, true); this.removeEventListener('focuscomposer', this.onFocus); document.removeEventListener('fullscreenchange', this.onFullscreen); this.ticket++; super.disconnectedCallback(); }
  async load(older = false) {
    if (this.loading || !this.isConnected) return;
    if (older) this.following = false;
    const stream = this.renderRoot.querySelector('.transcript'), position = stream ? { top: stream.scrollTop, height: stream.scrollHeight } : null;
    const key = this.identity, ticket = ++this.ticket; this.loading = true;
    try {
      const previous = this.state, oldest = previous?.messages.at(-1)?.id;
      let page = await this.request(this.endpoint(older ? previous?.nextCursor : null, this.pending?.request?.requestId));
      let messages = older ? [...(previous?.messages ?? []), ...page.messages] : [...page.messages];
      const fresh = page;
      while (!older && oldest && page.nextCursor && page.messages.at(-1)?.id > oldest) {
        page = await this.request(this.endpoint(page.nextCursor)); messages.push(...page.messages);
      }
      if (key !== this.identity || ticket !== this.ticket || !this.isConnected) return;
      const unique = new Map(messages.map(message => [message.id, message]));
       this.state = { ...fresh, messages: [...unique.values()].sort((a, b) => b.id - a.id), nextCursor: page.nextCursor };
       if (['Waiting', 'Preparing'].includes(fresh.coordinator?.state)) this.externalOpen = true;
      if (older && position) {
        await this.updateComplete;
        if (key === this.identity && ticket === this.ticket && stream) stream.scrollTop = position.top + stream.scrollHeight - position.height;
      }
      this.stale = false; this.readError = ''; this.updateNotifications(fresh.notifications);
      if (this.pending && !this.pending.invalid && fresh.receipt?.requestId === this.pending.request.requestId) this.completeSend(key);
    } catch (error) { if (key === this.identity && ticket === this.ticket) { this.stale = true; this.readError = error.message; } }
    finally { if (key === this.identity && ticket === this.ticket) this.loading = false; }
  }
  async loadModels() {
    await this.renderRoot.querySelector('tg-ai-profile')?.controller?.load();
  }
  profileChanged(event) { this.profileState = event.detail; this.models = event.detail.models; this.model = event.detail.ready ? event.detail.model : ''; this.variant = event.detail.variant; this.modelsError = event.detail.error; }
  async refresh() {
    if (this.busy || this.loading) return;
    await Promise.all([this.load(), this.loadModels()]);
  }
  edit(value) { this.draft = value; try { sessionStorage.setItem(this.storage + ':draft', value); } catch { /* A draft is not a submitted intent. */ } }
  seedDraft(text) {
    if (this.busy || this.stale || !this.state?.canSend || this.pending || this.controlPending) return;
    if (this.draft.trim()) this.notice = 'Ваш черновик сохранён. Очистите его, если хотите использовать другую подсказку.';
    else { this.edit(text); this.notice = 'Подсказка добавлена в черновик. Проверьте текст и отправьте, когда будете готовы.'; }
    this.onFocus();
  }
  async insertCode() {
    if (this.busy || this.stale || !this.state?.canSend || this.pending || this.controlPending) return;
    const field = this.renderRoot.querySelector('textarea'), start = field.selectionStart, end = field.selectionEnd;
    const snippet = '\n```\n' + this.draft.slice(start, end) + '\n```\n';
    if (this.draft.length - (end - start) + snippet.length > 8000) { this.error = 'Сообщение с блоком кода превышает 8000 символов.'; return; }
    this.edit(this.draft.slice(0, start) + snippet + this.draft.slice(end));
    await this.updateComplete; field.focus(); field.setSelectionRange(start + 5, start + 5 + end - start);
  }
  async toggleFullscreen() {
    try { if (document.fullscreenElement === this) await document.exitFullscreen(); else await this.requestFullscreen(); }
    catch { this.error = 'Браузер не разрешил полноэкранный режим. Чат и черновик сохранены.'; }
  }
  toggleHistory() { this.historyOpen = !this.historyOpen; if (this.historyOpen) this.markSeen(); }
  externalMode(value) {
    try { localStorage.setItem(this.storage + ':connect-open', String(value)); this.externalOpen = value; }
    catch { this.error = 'Не удалось сохранить режим чата. Разрешите локальное хранилище браузера и повторите; черновик не изменён.'; }
  }
  showNative(value) {
    this.nativeView = value;
    try { localStorage.setItem(this.storage + ':view', value ? 'native' : 'product'); }
    catch { this.error = 'Не удалось сохранить выбор экрана. Черновики и подключение не изменены.'; }
    if (!value) { void this.load(); void this.updateComplete.then(() => this.loadModels()); }
  }
  async coordinatorConnected(event) {
    this.externalMode(false); this.notice = 'Выбранный разговор стал чатом координатора. История сохранена; новые сообщения отправляются здесь.';
    await this.load(); this.onFocus();
  }
  coordinatorStateChanged(event) {
    this.ticket++; this.loading = false;
    if (this.state) this.state = { ...this.state, ownerId: event.detail.ownerId, coordinator: event.detail };
    void this.load();
  }
  restoreLegacyDraft(event) {
    if (this.pending || this.controlPending || this.busy) { this.error = 'Сначала сверьте исходную отправку. Прежний черновик не изменён.'; return; }
    const text = event.detail;
    if (typeof text !== 'string' || !text.trim()) return;
    if (this.draft.includes(text)) { this.notice = 'Этот текст уже есть в черновике координатора.'; return; }
    const combined = this.draft ? this.draft + '\n\n' + text : text;
    if (combined.length > 8000) { this.error = 'Общий черновик превышает 8000 символов. Скопируйте нужную часть; оба исходных текста сохранены.'; return; }
    this.edit(combined); this.notice = 'Прежний текст добавлен в черновик координатора без отправки. Проверьте его перед отправкой.';
  }
  async showAssignments() {
    const first = this.state?.assignments.find(entry => !terminal(entry.assignment.status) && entry.assignment.status !== 'Recorded');
    if (!first) return;
    this.following = false; await this.updateComplete;
    this.renderRoot.querySelector(`[data-assignment-id="${CSS.escape(String(first.assignment.id))}"]`)?.scrollIntoView({ block: 'nearest' });
  }
  startProcess() {
    if (this.stale || !this.state || this.state.current || this.context.ownerId) return;
    this.changed('development-start-process');
  }
  async signatures(files) {
    return Promise.all(files.map(async file => ({ name: file.name, type: file.type, size: file.size,
      hash: Array.from(new Uint8Array(await crypto.subtle.digest('SHA-256', await file.arrayBuffer())), byte => byte.toString(16).padStart(2, '0')).join('') })));
  }
  addFiles(files) {
    if (this.busy || this.stale || !this.state?.canSend || this.controlPending) return;
    const next = [...this.files, ...files];
    if (next.some(file => !['image/png', 'image/jpeg', 'image/webp'].includes(file.type) || file.size > 10 * 1024 * 1024) || next.reduce((sum, file) => sum + file.size, 0) > 25 * 1024 * 1024) {
      this.error = 'PNG, JPEG или WebP: до 10 МБ каждый и до 25 МБ вместе.'; return;
    }
    this.files = next; this.error = '';
  }
  async send(retry = false) {
    if (this.busy || this.stale || !this.state?.canSend || this.pending?.invalid || this.controlPending) return;
    if (!retry && (this.pending || !this.draft.trim() || this.draft.length > 8000 || !this.model)) return;
    const key = this.identity, storage = this.storage, requestPath = this.url('dialog'), files = [...this.files]; this.busy = true; this.error = ''; this.notice = '';
    try {
      let pending = this.pending;
      if (!pending) {
        pending = { request: { requestId: crypto.randomUUID(), ownerId: this.context.ownerId ?? null, directory: this.context.ownerId ? null : this.directory,
          expectedRunId: this.state.runId, text: this.draft.trim(), model: this.model, variant: this.variant || null }, files: await this.signatures(files) };
        if (key !== this.identity || !this.isConnected) return;
        sessionStorage.setItem(storage + ':pending', JSON.stringify(pending)); this.pending = pending;
      } else {
        const checked = await this.request(this.endpoint(null, pending.request.requestId));
        if (key !== this.identity) return;
        if (checked.receipt?.requestId === pending.request.requestId) { this.completeSend(key); return; }
        if (JSON.stringify(await this.signatures(files)) !== JSON.stringify(pending.files)) throw new Error('Для повтора прикрепите те же изображения. Исходный RequestId сохранён; новая отправка не создаётся.');
      }
      const init = { method: 'POST' };
      if (key !== this.identity || !this.isConnected) return;
      if (files.length) {
        const form = new FormData(); form.set('payload', JSON.stringify(pending.request)); files.forEach(file => form.append('images', file, file.name)); init.body = form;
      } else { init.headers = { 'Content-Type': 'application/json' }; init.body = JSON.stringify(pending.request); }
      const response = await fetch(requestPath, init); let value; try { value = await response.json(); } catch { value = {}; }
      if (!response.ok) { const error = new Error(value.error ?? value.detail ?? `HTTP ${response.status}`); error.status = response.status; throw error; }
      if (value.requestId !== pending.request.requestId || !value.messageId || !value.ownerId) throw new Error('Квитанция сообщения не подтверждена.');
      if (key === this.identity && this.isConnected) { this.completeSend(key); this.following = true; }
      else sessionStorage.removeItem(storage + ':pending');
    } catch (error) {
      if (key === this.identity) {
        if ([400, 403, 404, 409, 413].includes(error.status)) { sessionStorage.removeItem(storage + ':pending'); this.pending = null; }
        this.error = error.message + (this.pending ? ' Исход не подтверждён — проверьте прежнюю отправку, не создавая новый RequestId.' : ' Черновик сохранён.');
      }
    } finally { if (key === this.identity) { this.busy = false; void this.load(); } }
  }
  completeSend(key) {
    if (key !== this.identity) return;
    const submittedText = this.pending?.request?.text;
    sessionStorage.removeItem(this.storage + ':pending'); this.pending = null; this.error = ''; this.files = []; if (this.draft.trim() === submittedText) this.edit('');
  }
  updateNotifications(events) {
    if (!this.seenLoaded) {
      events.filter(event => !['Error', 'Waiting'].includes(event.kind)).forEach(event => this.seen.add(event.id)); this.seenLoaded = true;
      try { localStorage.setItem(this.storage + ':seen', JSON.stringify([...this.seen])); } catch { /* Read markers are optional. */ }
    }
    const unseen = events.filter(event => !this.seen.has(event.id)); this.unread = unseen.length;
    this.latestNotice = unseen.at(-1)?.title ?? '';
  }
  markSeen() {
    (this.state?.notifications ?? []).forEach(event => this.seen.add(event.id)); this.unread = 0; this.latestNotice = '';
    try { localStorage.setItem(this.storage + ':seen', JSON.stringify([...this.seen])); } catch { /* Optional acknowledgement never changes a workflow. */ }
  }
  scrolled(event) { const node = event.target; this.following = node.scrollHeight - node.scrollTop - node.clientHeight < 80; }
  followLatest() {
    if (!this.following || !this.isConnected || this.scrollFrame) return;
    this.scrollFrame = requestAnimationFrame(() => { this.scrollFrame = null; if (this.following && this.isConnected) this.toLatest(false); });
  }
  toLatest(focus = false) { this.following = true; const stream = this.renderRoot.querySelector('.transcript'); if (stream) stream.scrollTop = stream.scrollHeight; if (focus) this.onFocus(); }
  async control(job, action, retry = false) {
    if (this.busy || this.stale || !this.state?.ownerId) return;
    if (!retry && !confirm(action === 'stop' ? 'Остановить только это поручение? Выполненные изменения сохранятся; повтор исполнения не запускается.' : 'Проверить прежнюю отправку без повторного поручения модели?')) return;
    const key = this.identity; this.busy = true;
    try {
      const body = retry ? this.controlPending : { requestId: crypto.randomUUID(), ownerId: this.state.ownerId, assignmentId: job.id, action, expectedRevision: job.revision };
      sessionStorage.setItem(this.storage + ':control', JSON.stringify(body)); this.controlPending = body;
      await this.request('assignments/control', { method: 'POST', body: JSON.stringify(body) });
      if (key === this.identity) { sessionStorage.removeItem(this.storage + ':control'); this.controlPending = null; this.error = ''; }
    } catch (error) {
      if (key === this.identity) {
        if ([400, 403, 404, 409].includes(error.status)) { sessionStorage.removeItem(this.storage + ':control'); this.controlPending = null; }
        this.error = error.message + (this.controlPending ? ' Сохранён исходный запрос действия.' : '');
      }
    } finally { if (key === this.identity) { this.busy = false; void this.load(); } }
  }
  job(job) {
    return html`<section class="assignment" data-assignment-id=${job.id} aria-label=${`Поручение ${job.id}`}><div class="assignment-heading"><strong>${icon('assignment')}Поручение #${job.id}</strong><span role="status">${states[job.status] ?? job.status}</span></div>
      ${!job.result ? this.profile(job.model, job.variant) : nothing}
      <details><summary>Задание исполнителю</summary>${markdown(job.instruction)}</details>
      ${job.error ? html`<p class="error" role="alert">${job.error}</p>` : nothing}
      ${!terminal(job.status) ? html`<div class="actions"><button ?disabled=${this.busy || this.stale || !!this.controlPending} @click=${() => this.control(job, 'stop')}>Остановить поручение</button>
        ${job.status === 'Uncertain' ? html`<button ?disabled=${this.busy || this.stale || !!this.controlPending} @click=${() => this.control(job, 'reconcile')}>Проверить прежнюю отправку</button>` : nothing}</div>` : nothing}
      </section>${job.result ? html`<article class="message executor" aria-label=${`Ответ исполнителя поручения ${job.id}`}><div class="meta"><strong>${icon('engineering')}Исполнитель · #${job.id}</strong>${this.profile(job.model, job.variant)}</div>${markdown(job.result.summary)}<details><summary>Проверки и ограничения</summary>${markdown(job.result.evidence)}</details><p class="hint">Отчёт исполнителя — не согласование и не завершение этапа.</p></article>` : nothing}`;
  }
  profile(model, variant) {
    return html`<span class="message-profile" aria-label="Профиль обработки">${model ? html`<code>${model}</code><span>${variant || 'По умолчанию'}</span>` : html`<span class="unknown-profile">Профиль не зафиксирован</span>`}</span>`;
  }
  message(item) {
    const jobs = (this.state.assignments ?? []).filter(entry => entry.sourceSupplementId === item.id);
    return html`<article class="exchange" data-message-id=${item.id}><div class=${'message ' + (item.source === 'TaskChat' ? 'human' : 'external')}>
      <div class="meta"><strong>${item.source === 'TaskChat' ? nothing : icon(item.source === 'PluginAction' ? 'extension' : item.source === 'Agent' ? 'smart_toy' : 'info')}${item.source === 'TaskChat' ? 'Вы' : item.source === 'PluginAction' ? 'Согласованное действие плагина' : item.source === 'Agent' ? 'Сообщение агента' : 'Обращение · источник не указан'}</strong><time datetime=${item.createdAt}>${new Date(item.createdAt).toLocaleString('ru-RU')}</time></div>
      ${item.text.length > 1500 ? html`<details><summary>${item.text.slice(0, 200)}…</summary>${markdown(item.text)}</details>` : markdown(item.text)}
      ${item.images?.map(image => html`<a href=${image.url} target="_blank" rel="noopener noreferrer"><img src=${image.url} alt=${image.fileName} loading="lazy"></a>`)}</div>
      <div class=${'delivery' + (['Reviewing', 'Applying'].includes(item.status) ? ' processing' : '')} role="status">${['Reviewing', 'Applying'].includes(item.status) ? icon('pending_actions') : nothing}${messageStates[item.status] ?? item.status}${!item.reply ? this.profile(item.model, item.variant) : nothing}</div>
      ${item.error ? html`<p class="error" role="alert">${item.error}</p>` : nothing}</article>
      ${item.reply ? html`<article class="message coordinator" data-source-message-id=${item.id} aria-label="Ответ координатора"><div class="meta"><strong>${icon('hub')}Координатор</strong>${this.profile(item.model, item.variant)}</div>${markdown(item.reply)}</article>` : nothing}
      ${jobs.map(entry => this.job(entry.assignment))}
      ${item.stageResult ? html`<article class="message executor" aria-label="Ответ исполнителя этапа"><div class="meta"><strong>${icon('engineering')}Исполнитель этапа</strong><span class="message-profile unknown-profile">Профиль этапа не зафиксирован в сообщении</span></div>${markdown(item.stageResult)}</article>` : nothing}`;
  }
  emptyState(disabled) {
    if (this.context.hostProcess && this.state.current) return html`<p class="hint">Задайте вопрос координатору или уточните работу. Ответ на запрос процесса отправляется отдельной кнопкой выше.</p>`;
    return html`<div class="empty-state">
      <svg class="welcome-art" viewBox="0 0 160 132" aria-hidden="true" focusable="false">
        <circle cx="78" cy="62" r="57" fill="#f1f9f4"></circle><circle cx="123" cy="94" r="24" fill="#f6fbf7"></circle>
        <path d="M49 40h38a10 10 0 0 1 10 10v19a10 10 0 0 1-10 10H62L49 90V79a10 10 0 0 1-10-10V50a10 10 0 0 1 10-10Z" fill="#c5ebd4"></path>
        <path d="M91 65h38a9 9 0 0 1 9 9v17a9 9 0 0 1-9 9v10l-12-10H91a9 9 0 0 1-9-9V74a9 9 0 0 1 9-9Z" fill="#b4e1c6"></path>
        <path d="M53 55h28M53 63h16M96 79h27M96 87h16" stroke="#28734a" stroke-width="3" stroke-linecap="round"></path>
      </svg>
      <h3>${this.state.current ? 'Обсудим работу?' : 'Процесс не запущен'}</h3>
      <p>${this.state.current ? 'Задайте вопрос, уточните требования или поручите оставшуюся работу.' : html`Можно обсудить задачу, уточнить требования <br>или запустить процесс.`}</p>
      <div class="quick-actions">
        ${!this.state.current && !this.context.ownerId ? html`<button type="button" ?disabled=${disabled} @click=${() => this.startProcess()}>${icon('play_arrow')}Запустить процесс</button>` : nothing}
        <button type="button" ?disabled=${disabled || !!this.pending || !!this.controlPending} @click=${() => this.seedDraft('Поручи отдельному исполнителю разобрать текущие изменения в worktree: кратко объяснить, что изменено, отметить риски и предложить проверки. Только чтение, без изменения файлов, Git, публикации и запуска процесса.')}>${icon('auto_awesome')}Разобрать изменения</button>
        <button type="button" ?disabled=${disabled || !!this.pending || !!this.controlPending} @click=${() => this.seedDraft('Помоги сформулировать задачу: уточнить цель, требования и критерии готовности. Пока только обсуждение — не запускай исполнителей или процесс.')}>${icon('description')}Сформулировать задачу</button>
      </div>
    </div>`;
  }
  nativeHeaderActions() {
    return html`<div slot="header-actions" class="native-header-actions">
      ${uiButton({ label: 'История и процессы TodoGraph', icon: 'history', variant: 'outlined', color: 'gray', compact: true, onClick: () => this.showNative(false) })}
      <button type="button" aria-label=${this.expanded ? 'Выйти из полноэкранного режима' : 'Развернуть чат'} ?disabled=${!document.fullscreenEnabled} @click=${() => this.toggleFullscreen()}>${icon(this.expanded ? 'close_fullscreen' : 'open_in_full')}</button>
      <slot name="toolbar"></slot>
    </div>`;
  }
  render() {
    if (this.nativeView) return html`<section class="dialog native-dialog" aria-label="Чат разработки">
      ${this.pending || this.controlPending ? html`<tg-alert tone="warning" heading="Есть прежнее действие TodoGraph" message="Исходный запрос сохранён отдельно от чата OpenCode. Сверьте его в прежней переписке, не отправляя повторное поручение." action-label="Открыть прежнее действие" @alertaction=${() => this.showNative(false)}></tg-alert>` : nothing}
      ${this.directory ? html`<tg-external-chat .context=${{ projectId: this.projectId, directory: this.directory, storageKey: this.storage }}>
        ${this.nativeHeaderActions()}
        <div slot="process" class="native-process"><slot name="process"></slot></div>
      </tg-external-chat>` : html`<header class="chat-header"><h2>Чат OpenCode</h2>${this.nativeHeaderActions()}</header><div class="native-process"><slot name="process"></slot></div><tg-alert tone="error" heading="Worktree чата не определён" .message=${this.readError || 'Дождитесь загрузки рабочего контекста или откройте чат из нужного worktree.'} action-label="Повторить чтение контекста" .busy=${this.loading} @alertaction=${() => this.load()}></tg-alert>`}
    </section>`;
    const current = this.state?.current, active = this.state?.assignments.filter(item => !terminal(item.assignment.status) && item.assignment.status !== 'Recorded') ?? [];
    const processing = this.state && Object.hasOwn(this.state, 'processing') ? this.state.processing : this.state?.messages.find(item => ['Reviewing', 'Applying'].includes(item.status));
    const waiting = this.loading || !this.state && !this.stale, disabled = this.busy || this.stale || !this.state?.canSend || this.state?.coordinator && !['Ready', 'Deferred', 'Cancelled'].includes(this.state.coordinator.state);
    const empty = this.state && !this.state.messages.length && !this.state.assignments.length && !this.state.coordinator;
    const inputDisabled = disabled || !!this.pending || !!this.controlPending;
    return html`<section class=${'dialog' + (this.externalOpen ? ' connecting' : '')} aria-label="Чат разработки" aria-busy=${waiting || this.busy}>
      <header class="chat-header"><div class="chat-identity"><span class="chat-symbol">${icon('forum')}</span><h2>Чат разработки</h2>${active.length ? html`<button type="button" class="assignments-indicator" aria-label=${`Поручений в работе: ${active.length}`} title=${`Поручений в работе: ${active.length}. Перейти к активному поручению`} @click=${() => this.showAssignments()}>${icon('assignment')}<span class="assignments-label">Поручения</span><strong>${active.length}</strong></button>` : nothing}</div>
        <tg-ai-profile compact class="toolbar-profile" .address=${{ projectId: this.projectId, pluginId: this.pluginId, purpose: 'chat', directory: this.directory, legacyPurpose: 'chat' }} modelLabel="Модель чата" variantLabel="Режим модели чата" .disabled=${inputDisabled} @profilechange=${this.profileChanged}>
          <p slot="help" class="profile-help">Выбор действует на новые сообщения. Изображения: PNG, JPEG, WebP — до 10 МБ каждое, 25 МБ вместе.</p>
        </tg-ai-profile>
        <div class="header-tools">
          <button type="button" class="connect-external" @click=${() => this.showNative(true)}>${icon('forum')}Чат OpenCode</button>
          ${this.state?.coordinator ? html`<button type="button" @click=${() => this.externalMode(!this.externalOpen)}>${icon('hub')}Прежнее подключение координатора</button>` : nothing}
          <button type="button" class="icon-button" aria-label="Уведомления этапов" title=${this.unread ? `Уведомления этапов: новых ${this.unread}` : 'Уведомления этапов'} aria-expanded=${this.historyOpen} aria-controls="chat-history" @click=${() => this.toggleHistory()}>${icon('notifications')}${this.unread ? html`<span class="unread-dot" aria-label=${`Новых: ${this.unread}`}></span>` : nothing}</button>
          <button type="button" class="icon-button" aria-label="Обновить чат" title="Обновить чат и профиль ИИ" ?disabled=${this.busy || this.loading} @click=${() => this.refresh()}>${icon('refresh')}</button>
          <button type="button" class="icon-button" aria-label=${this.expanded ? 'Выйти из полноэкранного режима' : 'Развернуть чат'} title=${this.expanded ? 'Свернуть' : 'Развернуть чат'} ?disabled=${!document.fullscreenEnabled} @click=${() => this.toggleFullscreen()}>${icon(this.expanded ? 'close_fullscreen' : 'open_in_full')}</button>
          <slot name="toolbar"></slot>
          <span class="refresh-indicator" ?hidden=${!this.loading || !this.state} role="status" aria-label="Обновление чата"><span class="preloader"></span></span>
        </div></header>
      ${processing ? html`<div class="coordinator-activity" role="status" aria-label="Координатор в работе"><span class="preloader" aria-hidden="true"></span><strong>${processing.status === 'Applying' ? 'Координатор передаёт поручение этапу' : 'Координатор разбирает сообщение'}</strong><span>#${processing.id}</span>${this.profile(processing.model, processing.variant)}</div>` : nothing}
      <div class="chat-context-area">
      <div class="feedback">
        ${!this.state && waiting || this.busy ? html`<div class="preloader" role="status" aria-label=${this.busy ? 'Сохраняем сообщение или действие' : 'Загрузка чата'}></div>` : nothing}
        ${this.error ? html`<p role="alert" class="error">${this.error}</p>` : nothing}
        ${this.readError ? html`<p role="alert" class="error">${this.readError} <button type="button" ?disabled=${this.loading} @click=${() => this.load()}>Повторить загрузку чата</button></p>` : nothing}
        ${this.notice ? html`<p role="status" class="notice">${this.notice}</p>` : nothing}
      </div>
      <slot name="process"></slot>
      ${this.externalOpen ? html`<tg-coordinator-connection .context=${{ projectId: this.projectId, directory: this.directory, ownerId: this.context.ownerId ?? this.state?.ownerId, storageKey: this.storage, connection: this.state?.coordinator }} @coordinatorstatechanged=${this.coordinatorStateChanged} @restorelegacydraft=${this.restoreLegacyDraft} @coordinatorconnected=${this.coordinatorConnected} @closeconnection=${() => this.externalMode(false)}></tg-coordinator-connection>` : nothing}
      ${this.state?.coordinator && this.state.coordinator.state !== 'Ready' && !this.externalOpen ? html`<div class="situation attention" role="status"><strong>Подключение координатора требует решения</strong><span>${this.state.coordinator.error ?? 'Переход роли ещё не подтверждён.'}</span><button type="button" @click=${() => this.externalMode(true)}>Разрешить подключение</button></div>` : nothing}
      ${current && !this.context.hostProcess ? html`<div class=${'situation ' + (current.requiresHuman || current.error ? 'attention' : '')}><strong>${current.stageTitle ?? 'Процесс'}</strong><span>${processStates[current.status] ?? current.status}</span>
        ${current.requiresHuman ? html`<a href=${this.context.decisionAnchor ?? '#development-stage-actions'}>Требуется ваше действие — открыть действия этапа</a>` : nothing}
        ${current.currentUserPrompt ? html`<div class="human-prompt">${markdown(current.currentUserPrompt)}</div>` : nothing}
        ${current.error ? html`<p class="error">${current.error}</p>` : nothing}</div>` : nothing}
      ${this.state?.humanRequests?.length ? html`<div class="situation attention" role="status">${this.state.humanRequests.map(request => html`<span>${request.title}${request.assignmentId ? ` #${request.assignmentId}` : ''}</span>`)}<a href="/inbox">Открыть Входящие и ответить</a></div>` : nothing}
      ${this.state?.requestsError ? html`<p class="error" role="alert">${this.state.requestsError} <a href="/inbox">Открыть Входящие</a></p>` : nothing}
      ${this.historyOpen ? html`<section id="chat-history" class="history-panel" aria-label="Уведомления этапов"><div class="history-heading"><strong>Уведомления этапов</strong><button type="button" @click=${() => this.toggleHistory()}>Закрыть уведомления</button></div>
      ${this.state ? html`<details class="events" open><summary>Журнал этапов${this.unread ? html`<strong class="badge">Новых: ${this.unread}</strong>` : nothing}</summary>
        ${(this.state.notifications ?? []).length ? this.state.notifications.map(event => html`<article class=${'event event-' + event.kind}><strong>${event.title}</strong>${markdown(event.text)}${event.occurredAt ? html`<time>${new Date(event.occurredAt).toLocaleString('ru-RU')}</time>` : nothing}</article>`) : html`<p>Зафиксированных событий этапов пока нет.</p>`}</details>` : nothing}
      ${this.state?.observations?.length ? html`<details class="events"><summary>Наблюдения координатора · ${this.state.observations.length}</summary><p class="hint">Это предложения по событиям, а не ваши поручения. Действия автоматически не выполняются.</p>
        ${this.state.observations.map(note => html`<article class="event" data-observation-id=${note.id}><strong>${note.title}</strong>${markdown(note.reply)}${note.error ? html`<p class="error">${note.error}</p>` : nothing}<time>${new Date(note.observedAt).toLocaleString('ru-RU')}</time></article>`)}</details>` : nothing}
      <p class="hint">Переписка сохранена ниже. Предыдущие сообщения доступны в начале ленты.</p></section>` : nothing}
      ${this.latestNotice ? html`<button type="button" class="notification" @click=${() => { this.historyOpen = true; this.markSeen(); }}>${icon('notifications_active')}${this.latestNotice} · подробнее</button>` : nothing}
      </div>
      <div class="transcript-wrap">
      <div class=${'transcript' + (empty ? ' empty-transcript' : '')} role="log" aria-label="Сообщения чата" aria-live="polite" @scroll=${event => this.scrolled(event)}>
      <div class="messages">
        ${this.state?.coordinator?.state === 'Ready' ? html`<tg-coordinator-history .context=${{ projectId: this.projectId, ownerId: this.state.ownerId, directory: this.directory, chatId: this.state.coordinator.chatId }}></tg-coordinator-history>` : nothing}
        ${this.state?.nextCursor ? html`<button ?disabled=${this.loading || this.busy} @click=${() => this.load(true)}>Предыдущие сообщения</button>` : nothing}
        ${empty && !this.stale ? this.emptyState(disabled) : nothing}
        ${repeat([...(this.state?.messages ?? [])].reverse(), item => item.id, item => this.message(item))}
        ${repeat(this.state?.assignments.filter(entry => !this.state.messages.some(message => message.id === entry.sourceSupplementId)) ?? [], entry => entry.assignment.id, entry => this.job(entry.assignment))}
      </div>
      </div>
      ${!this.following ? html`<button type="button" class="latest" aria-label="К последним сообщениям" title="К последним сообщениям" @click=${() => this.toLatest()}>${icon('south')}</button>` : nothing}
      </div>
      <form class="composer" @submit=${event => { event.preventDefault(); void this.send(); }} @keydown=${event => { if ((event.ctrlKey || event.metaKey) && event.key === 'Enter') { event.preventDefault(); void this.send(); } }}
        @paste=${event => { const files = [...(event.clipboardData?.files ?? [])]; if (files.length) { event.preventDefault(); this.addFiles(files); } }}
         @dragover=${event => event.preventDefault()} @drop=${event => { event.preventDefault(); this.addFiles([...(event.dataTransfer?.files ?? [])]); }}>
        ${!this.model && !this.pending ? html`<span class="sr-only" id="send-guidance" role="status">${this.profileState.loading ? 'Проверяем профиль для отправки' : this.profileState.model ? 'Сохраните выбранный профиль в верхней панели' : 'Выберите модель в верхней панели'}</span>` : nothing}
        <label class="sr-only" for="development-message">Сообщение координатору</label>
        <textarea id="development-message" rows="1" maxlength="8000" title="Ctrl+Enter — отправить, Shift+Enter — новая строка" .value=${this.draft} ?disabled=${inputDisabled} @input=${event => { this.edit(event.target.value); this.notice = ''; }} placeholder="Вопрос, уточнение или поручение…"></textarea>
        ${this.files.length ? html`<ul class="files">${this.files.map((file, index) => html`<li>${file.name}<button type="button" aria-label=${`Убрать ${file.name}`} ?disabled=${this.busy} @click=${() => this.files = this.files.filter((_, at) => at !== index)}>×</button></li>`)}</ul>` : nothing}
        <div class="composer-footer"><div class="compose-tools"><input id="chat-images" class="file-input" aria-label="Прикрепить изображения" type="file" accept="image/png,image/jpeg,image/webp" multiple ?disabled=${disabled} @change=${event => { this.addFiles([...event.target.files]); event.target.value = ''; }}>
          <button type="button" class="icon-button" aria-label="Прикрепить изображения" title="Прикрепить PNG, JPEG или WebP" ?disabled=${disabled} @click=${() => this.renderRoot.querySelector('#chat-images').click()}>${icon('attach_file')}</button>
          <button type="button" class="icon-button" aria-label="Выбрать изображение" title="Выбрать изображение" ?disabled=${disabled} @click=${() => this.renderRoot.querySelector('#chat-images').click()}>${icon('image')}</button>
          <button type="button" class="icon-button" aria-label="Вставить блок кода" title="Вставить блок кода Markdown" ?disabled=${inputDisabled} @click=${() => this.insertCode()}>${icon('code')}</button></div>
          <span class="shortcut" title="Ctrl+Enter — отправить, Shift+Enter — новая строка">Ctrl+Enter</span>
          <button class="primary send" type="submit" title=${this.model ? 'Отправить сообщение · Ctrl+Enter' : this.profileState.model ? 'Сохраните выбранный профиль в верхней панели' : 'Выберите модель в верхней панели'} aria-describedby=${!this.model && !this.pending ? 'send-guidance' : nothing} ?disabled=${inputDisabled || !this.model || !this.draft.trim()}>${icon('send')}Отправить</button></div>
        ${this.pending && !this.pending.invalid ? html`<button type="button" ?disabled=${this.busy || this.stale} @click=${() => this.send(true)}>Проверить исходную отправку</button>` : nothing}
        ${this.controlPending ? html`<button type="button" ?disabled=${this.busy || this.stale} @click=${() => this.control(null, null, true)}>Проверить исходное действие поручения</button>` : nothing}
      </form></section>`;
  }
}
customElements.define('tg-development-chat', DevelopmentChat);
