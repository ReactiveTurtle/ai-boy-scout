import { PluginWidget, html, nothing, icon } from '../../UI/sdk.mjs';
import { css, unsafeCSS } from 'lit';
import styles from './styles.scss';
import '../../UI/ai-profile.mjs';
import { renderWorkspace, renderConnection, reviewOptions } from './workspace-view.mjs';
import { markdown } from '../../UI/markdown.mjs';
import { renderReplyComposer, replyExpanded } from './reply-view.mjs';
import { oldestNotes, newestDiscussions } from './presentation-order.mjs';
import { NoteDeletion } from './note-deletion.mjs';
import { avatarStyle } from './avatar-theme.mjs';
import { positionText, samePosition } from './discussion-context.mjs';
import { ReviewDialogue } from './review-dialogue.mjs';
import dialogueStyles from './review-dialogue.scss';
import { CodeContextView } from './code-context-view.mjs';
import { states, displayState, markStale, statusBadge, relevanceBadge } from './discussion-status.mjs';
import { ReviewRequests, LocalStatusActions } from './discussion-requests.mjs';
import { DiscussionResolution } from './discussion-resolution.mjs';
import { MrSearch } from './mr-search.mjs';
import { ReviewBatches } from './review-batches.mjs';
import { renderCommentCode } from './comment-code.mjs';
import { registerRemarksSource } from './remarks-source.mjs';

const guid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const directoryAddress = value => { const path = (value ?? '').replaceAll('\\', '/').replace(/\/$/, ''); return /^[a-z]:\//i.test(path) ? path.toLowerCase() : path; };
class Comments extends PluginWidget {
  static properties = { ...PluginWidget.properties, projects: { state: true }, connection: { state: true }, connectionLoading: { state: true }, connectionError: { state: true },
    subscriptions: { state: true }, tasks: { state: true }, loading: { state: true }, refreshing: { state: true }, stale: { state: true }, urlDraft: { state: true }, history: { state: true },
    models: { state: true }, model: { state: true }, variant: { state: true }, modelLoading: { state: true }, modelError: { state: true }, reviewPending: { state: true }, reviewSubmitting: { state: true },
    connectionEditing: { state: true }, serverDraft: { state: true }, connectionDraftRevision: { state: true }, worktree: { state: true }, previousSubscriptions: { state: true },
    editingMr: { state: true }, mrError: { state: true }, allowWritesDraft: { state: true }, allowDeleteDraft: { state: true }, replyDrafts: { state: true }, replyPending: { state: true }, replyError: { state: true }, replyErrorKey: { state: true }, replyOpen: { state: true }, reviewConfigKey: { state: true }, reviewHelp: { state: true } };
  static styles = [PluginWidget.styles, css`${unsafeCSS(styles)}`, css`${unsafeCSS(dialogueStyles)}`];
  constructor() {
    super(); this.pluginId = 'gitlab-comments'; this.projects = null; this.connection = null;
    this.subscriptions = null; this.tasks = []; this.loading = false; this.stale = false; this.urlDraft = ''; this.history = null; this.ticket = 0; this.historyTicket = 0;
    this.models = []; this.model = ''; this.variant = ''; this.modelLoading = false; this.modelError = ''; this.reviewPending = null; this.address = ''; this.modelTicket = 0; this.refreshing = false; this.reviewSubmitting = false;
    this.connectionEditing = false; this.serverDraft = ''; this.connectionDraftRevision = '';
    this.worktree = null; this.previousSubscriptions = [];
    this.editingMr = false; this.mrError = '';
    this.allowWritesDraft = false; this.replyDrafts = {}; this.replyPending = null; this.replyError = ''; this.replyErrorKey = '';
    this.allowDeleteDraft = false; this.deletion = new NoteDeletion(this);
    this.replyOpen = {}; this.reviewConfigKey = ''; this.reviewHelp = false;
    this.analysis = new ReviewDialogue(this);
    this.codeContexts = new CodeContextView(this);
    this.resolution = new DiscussionResolution(this); this.allowResolveDraft = false;
    this.batches = new ReviewBatches(this);
    this.connectionLoading = false; this.connectionError = ''; this.connectionTicket = 0;
    this.mrSearch = new MrSearch(this);
    this.reviewRequests = new ReviewRequests(this); this.localStatus = new LocalStatusActions(this); this.threadDetails = {}; this.resolvedOpen = {};
  }
  get worktreeDirectory() { return this.context?.directory ?? ''; }
  get scopeAddress() { return this.projectId + ':' + directoryAddress(this.worktreeDirectory); }
  // The host supplies an exact worktree; project-only entry never guesses one.
  updated(changed) {
    if (changed.has('context') && this.context?.active === false) this.cancelConnection();
    if (changed.has('context') && this.scopeAddress !== this.address) {
      this.address = this.scopeAddress; this.ticket++; this.historyTicket++; this.modelTicket++;
      this.clearToken(); this.connection = null; this.connectionEditing = false; this.serverDraft = ''; this.connectionDraftRevision = '';
      this.connectionTicket++; this.connectionLoading = false; this.connectionError = '';
      this.subscriptions = null; this.tasks = []; this.history = null; this.urlDraft = ''; this.error = ''; this.notice = '';
      this.worktree = null; this.previousSubscriptions = []; this.models = []; this.model = ''; this.variant = ''; this.modelError = ''; this.modelLoading = false; this.busy = false; this.refreshing = false;
      this.editingMr = false; this.mrError = ''; this.reviewSubmitting = false; this.reviewSubmitOperation = null; this.reviewPending = this.readReviewIntent();
      this.readReplyState();
      this.replyOpen = {}; this.reviewConfigKey = ''; this.reviewHelp = false;
      this.deletion.reset();
      this.analysis.reset();
      this.codeContexts.reset();
      this.resolution.reset();
      this.mrSearch.reset();
      this.batches.reset();
      this.reviewRequests.reset(); this.localStatus.reset(); this.threadDetails = {}; this.resolvedOpen = {};
      void this.initialize();
    }
    this.publishTabStatus();
    this.mrSearch.observe();
  }
  publishTabStatus() {
    const latest = new Map();
    for (const item of [...(this.subscriptions ?? []), ...this.previousSubscriptions]) for (const job of item.reviews ?? []) latest.set(item.id + ':' + job.discussionId, job);
    const jobs = [...latest.values()], count = jobs.filter(job => ['Queued', 'Running'].includes(job.status)).length + (this.codeContexts?.pendingKeys.size ?? 0);
    const repliesNeedAttention = [...(this.subscriptions ?? []), ...this.previousSubscriptions].some(item => item.replies?.some(receipt => ['Started', 'Unknown'].includes(receipt.state) && !receipt.acknowledgedAt));
    const fixing = (this.analysis?.items ?? []).filter(entry => ['Queued', 'CreatingChat', 'Running', 'Uncertain'].includes(entry.execution?.status));
    const resolutionAttention = [...(this.subscriptions ?? []), ...this.previousSubscriptions].some(item => item.resolutions?.some(r => ['Preparing', 'Started', 'Unknown', 'AwaitingDecision', 'AwaitingDelivery', 'ReadyToRetry', 'Deferred'].includes(r.state)));
    const sending = this.reviewSubmitting || this.busy && !!(this.replyPending || this.deletion.pending || this.analysis?.pending);
    const status = { busy: count > 0 || sending || fixing.length > 0, count: count + fixing.length + (sending ? 1 : 0), attention: !!(this.error || this.mrError || this.replyError || this.deletion.error || this.deletion.pending || this.deletion.unresolved.length || this.stale || this.reviewPending || this.replyPending || this.analysis?.error || this.analysis?.pending || fixing.some(entry => entry.execution.status === 'Uncertain') || repliesNeedAttention || this.worktree?.warning || jobs.some(job => ['Unknown', 'NeedsClarification', 'Failed'].includes(job.status) || !job.isCurrent && !!job.reply)) };
    status.attention ||= resolutionAttention || !!this.resolution?.error || !!this.resolution?.pending;
    status.busy ||= !!this.resolution?.running;
    status.busy ||= this.mrSearch.running;
    status.attention ||= !!this.mrSearch.error;
    status.busy ||= this.reviewRequests?.inFlight.size > 0 || this.localStatus?.running.size > 0;
    status.attention ||= Object.keys(this.reviewRequests?.errors ?? {}).length > 0;
    const signature = JSON.stringify(status); if (signature === this.statusSignature) return; this.statusSignature = signature;
    this.dispatchEvent(new CustomEvent('plugintabstatus', { detail: status, bubbles: true, composed: true }));
  }
  connectedCallback() {
    super.connectedCallback();
    this.timer = setInterval(() => { if (!this.busy && !this.loading && !this.refreshing && !this.connectionLoading && !this.analysis.loading && this.projectId && this.worktreeDirectory) void this.load(); }, 3000);
  }
  disconnectedCallback() { this.mrSearch.reset(); this.clearToken(); clearInterval(this.timer); this.ticket++; this.historyTicket++; this.modelTicket++; this.connectionTicket++; this.connectionLoading = false; this.reviewSubmitting = false; this.reviewSubmitOperation = null; super.disconnectedCallback(); }
  async initialize() {
    if (!this.projectId || !this.worktreeDirectory) return; const ticket = ++this.ticket, project = this.projectId; this.loading = true;
    try {
      const projects = await this.request('/api/projects');
      if (ticket !== this.ticket || !this.isConnected) return;
      this.projects = projects;
      if (!projects.some(item => item.id === project)) throw new Error('Проект плагина не найден. Другой проект автоматически не выбирается.');
      this.error = ''; this.loading = false; const reading = this.load(); void this.loadModels(); await reading;
    } catch (error) { if (ticket === this.ticket) { this.error = error.message; this.stale = true; this.loading = false; } }
  }
  async load() {
    if (!this.projectId || !this.worktreeDirectory) return;
    const address = this.scopeAddress, epoch = this.context?.epoch ?? 0, ticket = ++this.ticket; this.loading = !this.worktree; this.refreshing = !!this.worktree;
    const connectionRead = this.loadConnection();
    try {
      const valid = () => ticket === this.ticket && address === this.scopeAddress && epoch === (this.context?.epoch ?? 0) && this.isConnected;
      const worktree = await this.request('worktree?directory=' + encodeURIComponent(this.worktreeDirectory));
      if (!valid()) return;
      this.worktree = worktree; this.subscriptions = worktree.isCurrent && worktree.subscription ? [worktree.subscription] : [];
      this.onWorktreeRead?.(worktree);
      const previous = [...(!worktree.isCurrent && worktree.subscription ? [worktree.subscription] : []), ...worktree.previous, ...worktree.unassigned];
      this.previousSubscriptions = [...new Map(previous.map(item => [item.id, item])).values()];
      this.stale = false; this.error = ''; this.reconcileIntent();
      this.reconcileReply();
      this.deletion.observe();
      this.resolution.observe();
      this.reviewRequests.observe();
      this.loading = false; this.refreshing = false; this.requestUpdate();
      if (!this.analysis.loading) void this.analysis.load();
    } catch (error) { if (ticket === this.ticket && epoch === (this.context?.epoch ?? 0)) { this.stale = true; this.error = error.message; } }
    finally { if (ticket === this.ticket && epoch === (this.context?.epoch ?? 0)) { this.loading = false; this.refreshing = false; } }
    await connectionRead;
  }
  findInViews(selector) { return this.renderRoot.querySelector(selector) ?? [...(this.remarkPanels ?? [])].map(panel => panel.renderRoot?.querySelector(selector)).find(Boolean); }
  findViewById(id) { return this.renderRoot.getElementById(id) ?? [...(this.remarkPanels ?? [])].map(panel => panel.renderRoot?.getElementById(id)).find(Boolean); }
  async viewsUpdated() { await this.updateComplete; await Promise.all([...(this.remarkPanels ?? [])].map(panel => panel.updateComplete)); }
  async loadConnection() {
    const address = this.scopeAddress, ticket = ++this.connectionTicket; this.connectionLoading = true;
    try {
      const connection = await this.request(`/api/plugins/gitlab-connection/projects/${encodeURIComponent(this.projectId)}/connection`);
      if (ticket !== this.connectionTicket || address !== this.scopeAddress || !this.isConnected) return;
      this.connection = connection; this.connectionError = ''; this.deletion.observe(); this.resolution.observe();
    } catch (error) {
      if (ticket === this.connectionTicket && address === this.scopeAddress && this.isConnected) this.connectionError = error.message;
    } finally { if (ticket === this.connectionTicket && address === this.scopeAddress) this.connectionLoading = false; }
  }
  async act(path, body, method = 'POST', scope = '') {
    if (this.busy || this.loading) return;
    const address = this.scopeAddress; this.busy = true; this.error = ''; this.notice = '';
    try {
      const result = await this.request(path, { method, body: body === undefined ? undefined : JSON.stringify(body) });
      if (address !== this.scopeAddress || !this.isConnected) return;
      this.notice = result.error ? '' : 'Сохранено в TodoGraph. Это действие не запускает ИИ и не пишет в GitLab.';
      if (path === 'subscriptions') { this.urlDraft = ''; this.editingMr = false; this.mrError = ''; }
      await this.load();
    } catch (error) { if (address === this.scopeAddress) { if (scope === 'mr') this.mrError = error.message; else this.error = error.message; this.stale = true; } }
    finally { if (address === this.scopeAddress) this.busy = false; }
  }
  async connectMr(event) {
    event?.preventDefault();
    if (!this.worktree?.branch || this.busy || this.loading || this.stale || this.mrSearch.connecting) return;
    if (this.worktree.subscription && this.urlDraft.trim().replace(/#.*$/, '') !== this.worktree.subscription.url && !confirm('Заменить собственный MR этого worktree? Прежние комментарии, отметки и review останутся в истории. Другие worktree не меняются.')) return;
    this.mrError = '';
    await this.act('subscriptions', { mergeRequestUrl: this.urlDraft.trim(), directory: this.worktree.directory,
      expectedWorktreeToken: this.worktree.token, expectedWorktreeRevision: this.worktree.revision }, 'POST', 'mr');
  }
  async editMr() { this.urlDraft = this.worktree?.subscription?.url ?? ''; this.mrError = ''; this.editingMr = true; await this.updateComplete; this.renderRoot.querySelector('[aria-label="URL merge request"]')?.focus(); }
  async reviewAction(item, discussion) {
    if (!this.model || this.modelError) {
      this.reviewConfigKey = this.replyKey(item, discussion); await this.updateComplete;
      await this.viewsUpdated(); await this.findInViews('[data-review-config] tg-ai-profile')?.focusModel(); return;
    }
    this.reviewConfigKey = ''; return this.startReview(item, discussion);
  }
  async toggleReply(item, discussion) {
    const key = this.replyKey(item, discussion), wasExpanded = replyExpanded(this, item, discussion);
    const forced = replyExpanded(this, item, discussion, false);
    this.replyOpen = { ...this.replyOpen, [key]: !wasExpanded || forced }; await this.viewsUpdated();
    if (replyExpanded(this, item, discussion)) this.findViewById('reply-' + key)?.querySelector('textarea,button')?.focus();
  }
  refreshProjection() { if (this.refreshing || this.loading || this.mrSearch.connecting) return; this.mrSearch.reset(); this.mrError = ''; return this.projects ? this.load() : this.initialize(); }
  async syncMr(item) {
    if (this.syncing) return;
    const address = this.scopeAddress; this.syncing = true; this.mrError = ''; this.requestUpdate();
    try { await this.request(`subscriptions/${item.id}/sync`, { method: 'POST' }); if (address === this.scopeAddress && this.isConnected) await this.load(); }
    catch (error) { if (address === this.scopeAddress) this.mrError = error.message; }
    finally { if (address === this.scopeAddress) { this.syncing = false; this.requestUpdate(); } }
  }
  fresh(item) { return !this.stale && !item.error && item.synchronizedAt && Date.now() - Date.parse(item.synchronizedAt) <= 300000; }
  clearToken() { const field = this.renderRoot?.querySelector('[name="gitlab-token"]'); if (field) field.value = ''; }
  async editConnection() {
    if (this.busy || this.loading || !this.connection) return;
    this.clearToken(); this.serverDraft = this.connection.serverUrl ?? ''; this.connectionDraftRevision = this.connection.revision; this.allowWritesDraft = !this.connection.readOnly; this.connectionEditing = true;
    this.allowDeleteDraft = !!this.connection.allowDeleteOwnNotes;
    this.allowResolveDraft = !!this.connection.allowResolveDiscussions;
    await this.updateComplete; this.renderRoot.querySelector('[aria-label="Сервер GitLab"]')?.focus();
  }
  cancelConnection() { this.clearToken(); this.connectionEditing = false; this.serverDraft = ''; this.connectionDraftRevision = ''; }
  async saveConnection(event) {
    event.preventDefault(); if (this.busy || this.loading || !this.connectionEditing) return;
    // Secret is deliberately not a reactive property, model preference, intent or browser storage entry.
    const secret = this.renderRoot.querySelector('[name="gitlab-token"]')?.value || null;
    this.clearToken();
    await this.changeConnection('connection', { serverUrl: this.serverDraft.trim(), token: secret, expectedRevision: this.connectionDraftRevision, allowWrites: this.allowWritesDraft, allowDeleteOwnNotes: this.allowDeleteDraft, allowResolveDiscussions: this.allowResolveDraft }, 'PUT');
  }
  async disconnectConnection() {
    if (!this.connection || this.busy || this.loading || !confirm('Отключить GitLab только для этого проекта и всех его worktree? История, отметки и уже запрошенные review сохранятся. Серверная настройка автоматически не включится.')) return;
    this.clearToken(); await this.changeConnection('connection/disconnect', { expectedRevision: this.connection.revision }, 'POST');
  }
  async changeConnection(path, body, method) {
    this.connectionTicket++; this.connectionLoading = false;
    const address = this.scopeAddress; this.busy = true; this.error = ''; this.notice = '';
    try {
      const connection = await this.request(`/api/plugins/gitlab-connection/projects/${encodeURIComponent(this.projectId)}/${path}`, { method, body: JSON.stringify(body) });
      if (address !== this.scopeAddress || !this.isConnected) return;
      this.connection = connection; this.connectionError = ''; this.cancelConnection(); this.deletion.observe(); this.resolution.observe();
      this.notice = path.endsWith('/disconnect') ? 'GitLab отключён для проекта; история сохранена.' : 'Подключение сохранено для проекта. Аккаунт проверен; доступ к выбранному MR проверяется отдельно.';
    } catch (error) {
      if (address === this.scopeAddress && this.isConnected) {
        this.stale = true; this.error = error.message;
        this.notice = 'Токен очищен из формы. Перечитайте состояние перед повтором: после потери ответа сохранение могло завершиться. Автоматического повтора нет.';
      }
    } finally { if (address === this.scopeAddress) this.busy = false; }
  }
  get intentKey() { return `todograph:gitlab-review-intent:v2:${this.projectId}:${directoryAddress(this.worktreeDirectory)}`; }
  readReviewIntent() {
    try {
      this.pendingStorageKey = this.intentKey;
      let saved = sessionStorage.getItem(this.intentKey);
      if (saved === null && sessionStorage.getItem(`todograph:gitlab-review-intent:v1:${this.projectId}`) !== null) {
        this.pendingStorageKey = `todograph:gitlab-review-intent:v1:${this.projectId}`; saved = sessionStorage.getItem(this.pendingStorageKey);
      }
      const value = JSON.parse(saved ?? 'null');
      if (value && this.pendingStorageKey === this.intentKey && (typeof value.request?.directory !== 'string' || directoryAddress(value.request.directory) !== directoryAddress(this.worktreeDirectory) || !/^[0-9a-f]{32}$/i.test(value.request.expectedWorktreeRevision ?? ''))) throw new Error('Invalid worktree review intent');
      if (value && (!guid.test(value.subscriptionId ?? '') || !guid.test(value.request?.requestId ?? '') || typeof value.request?.discussionId !== 'string' ||
        typeof value.request?.expectedVersion !== 'string' || value.request.expectedVersion.length !== 64 || typeof value.request?.expectedBinding !== 'string' || value.request.expectedBinding.length !== 64 ||
        typeof value.request?.model !== 'string' || value.request.variant !== null && typeof value.request.variant !== 'string')) throw new Error('Invalid review intent');
      return value;
    } catch { return { invalid: true }; }
  }
  reconcileIntent() {
    const pending = this.reviewPending; if (!pending || pending.invalid) return;
    const item = [...(this.subscriptions ?? []), ...this.previousSubscriptions].find(item => item.id === pending.subscriptionId);
    const job = item?.reviews?.find(job => job.id === pending.request.requestId);
    if (!job) return;
    if (job.discussionId !== pending.request.discussionId || job.version !== pending.request.expectedVersion || job.binding !== pending.request.expectedBinding ||
      job.model !== pending.request.model || job.variant !== pending.request.variant) { this.error = 'Квитанция review не совпала с исходным запросом. Новый запуск заблокирован.'; return; }
    try { sessionStorage.removeItem(this.pendingStorageKey ?? this.intentKey); this.reviewPending = null; } catch { this.error = 'Не удалось закрыть запись ожидания review. Новый запуск заблокирован.'; }
  }
  resetInvalidIntent() {
    if (!this.reviewPending?.invalid || this.busy || !confirm('Проверьте сохранённые review ниже и исходные сессии. Сбросить только повреждённую запись этой вкладки? Никакой новый запуск сейчас не выполняется.')) return;
    try { sessionStorage.removeItem(this.pendingStorageKey ?? this.intentKey); this.reviewPending = null; } catch { this.error = 'Не удалось сбросить запись ожидания review.'; }
  }
  async loadModels() {
    await this.renderRoot.querySelector('tg-ai-profile')?.controller?.load();
  }
  profileChanged(event) { this.models = event.detail.models; this.model = event.detail.ready ? event.detail.model : ''; this.variant = event.detail.variant; this.modelLoading = event.detail.loading; this.modelError = event.detail.error; }
  async startReview(item, discussion) {
    return this.reviewRequests.enqueue(item, discussion);
  }
  async submitPending() {
    const pending = this.reviewPending; if (!pending || pending.invalid || this.busy || this.loading || this.reviewSubmitting) return;
    const key = this.pendingStorageKey ?? this.intentKey, address = this.scopeAddress; this.reviewSubmitting = true; this.error = ''; this.notice = '';
    const operation = {}; this.reviewSubmitOperation = operation;
    const current = () => address === this.scopeAddress && this.reviewSubmitOperation === operation && this.isConnected;
    const clearStored = () => { const stored = JSON.parse(sessionStorage.getItem(key) ?? 'null'); if (stored?.request?.requestId === pending.request.requestId) sessionStorage.removeItem(key); };
    try {
      const job = await this.request(`subscriptions/${pending.subscriptionId}/reviews`, { method: 'POST', body: JSON.stringify(pending.request) });
      if (job.id !== pending.request.requestId || job.discussionId !== pending.request.discussionId || job.version !== pending.request.expectedVersion || job.binding !== pending.request.expectedBinding ||
        job.model !== pending.request.model || job.variant !== pending.request.variant) throw new Error('Запуск review не подтверждён.');
      clearStored();
      if (!current()) return;
      this.reviewPending = null; this.notice = 'Запрос review сохранён. Отдельная сессия не меняет код, отметки человека или GitLab.'; await this.load();
    } catch (error) {
      if ([400, 403, 404, 409].includes(error.status)) { clearStored(); if (current()) this.reviewPending = null; }
      if (current()) { this.error = error.message; if (this.reviewPending) this.notice = 'Сохранён исходный RequestId. Проверьте этот запуск; новый запрос не отправляется.'; }
    } finally { if (current()) { this.reviewSubmitting = false; this.reviewSubmitOperation = null; } }
  }
  async checkReview(item, job) {
    if (this.busy || this.loading) return;
    const address = this.scopeAddress; this.busy = true; this.error = '';
    try {
      const result = await this.request(`subscriptions/${item.id}/reviews/${job.id}/check`, { method: 'POST' });
      if (result.id !== job.id) throw new Error('Адрес исходного review не подтверждён.');
      if (address === this.scopeAddress && this.isConnected) { this.notice = 'Проверяется исходная сессия; повторная отправка input запрещена.'; await this.load(); }
    } catch (error) { if (address === this.scopeAddress) this.error = error.message; }
    finally { if (address === this.scopeAddress) this.busy = false; }
  }
  async showHistory(item, edition) {
    const ticket = ++this.historyTicket, address = this.scopeAddress;
    if (!edition) { this.history = null; return; }
    this.history = { id: item.id, edition, loading: true }; // Historical data never replace the current projection.
    try {
      const snapshot = await this.request(`subscriptions/${item.id}/history/${edition}`);
      if (ticket === this.historyTicket && address === this.scopeAddress && this.isConnected) this.history = { id: item.id, edition, snapshot };
    } catch (error) { if (ticket === this.historyTicket && address === this.scopeAddress) this.history = { id: item.id, edition, error: error.message }; }
  }
  get replyStorageKey() { return `todograph:gitlab-reply:v1:${this.scopeAddress}`; }
  replyKey(item, discussion) { return item.id + ':' + discussion.id; }
  readReplyState() {
    this.replyError = ''; this.replyErrorKey = '';
    try {
      const saved = JSON.parse(sessionStorage.getItem(this.replyStorageKey) ?? '{"drafts":{}}');
      if (!saved || typeof saved.drafts !== 'object' || Array.isArray(saved.drafts) || Object.values(saved.drafts).some(value => typeof value !== 'string' || value.length > 16000) ||
          saved.pending && (!guid.test(saved.pending.subscriptionId ?? '') || !guid.test(saved.pending.request?.requestId ?? '') || directoryAddress(saved.pending.request.directory) !== directoryAddress(this.worktreeDirectory))) throw new Error('Invalid reply state');
      this.replyDrafts = saved.drafts; this.replyPending = saved.pending ?? null;
    } catch { this.replyDrafts = {}; this.replyPending = { invalid: true }; this.replyError = 'Хранилище ответов недоступно или повреждено. Отправка заблокирована; проверьте историю в GitLab.'; }
  }
  saveReplyState() {
    try { sessionStorage.setItem(this.replyStorageKey, JSON.stringify({ drafts: this.replyDrafts, pending: this.replyPending })); return true; }
    catch { this.replyError = 'Не удалось сохранить черновик и RequestId. Отправка не выполняется.'; return false; }
  }
  draftReply(item, discussion, text) {
    const key = this.replyKey(item, discussion); this.replyErrorKey = key;
    this.replyOpen = { ...this.replyOpen, [key]: true };
    this.replyDrafts = { ...this.replyDrafts, [key]: text }; this.saveReplyState();
  }
  async prepareReply(item, discussion, job) {
    const text = job.recommendation?.replyDraft, key = this.replyKey(item, discussion);
    if (!text || this.busy || this.loading || this.replyPending || !job.isCurrent || job.codeContext?.isCurrent === false) return;
    const old = this.replyDrafts[key];
    if (old?.trim() && old !== text && !confirm('В форме уже есть черновик. Заменить его предложенным ответом ИИ? Отправки в GitLab не будет.')) return;
    this.draftReply(item, discussion, text);
    this.notice = 'Черновик ИИ перенесён в форму. Проверьте текст; в GitLab ничего не отправлено.';
    await this.viewsUpdated(); this.findViewById('reply-' + key)?.querySelector('textarea,button')?.focus();
  }
  reconcileReply() {
    const pending = this.replyPending; if (!pending || pending.invalid) return;
    const item = [...(this.subscriptions ?? []), ...this.previousSubscriptions].find(item => item.id === pending.subscriptionId);
    const receipt = item?.replies?.find(receipt => receipt.requestId === pending.request.requestId);
    if (!receipt) return;
    if (JSON.stringify(receipt.request) !== JSON.stringify(pending.request)) { this.replyError = 'Квитанция не совпала с исходным ответом. Повтор заблокирован.'; return; }
    if (receipt.state === 'Completed' || receipt.state === 'Rejected' || receipt.acknowledgedAt) {
      if (receipt.state === 'Completed') {
        const key = item.id + ':' + pending.request.discussionId;
        if (this.replyDrafts[key] === pending.request.body) { const drafts = { ...this.replyDrafts }; delete drafts[key]; this.replyDrafts = drafts; }
        this.replyOpen = { ...this.replyOpen, [key]: false };
      }
      this.replyPending = null; this.saveReplyState();
    }
  }
  async sendReply(item, discussion) {
    if (this.busy || this.loading || this.connectionLoading || this.connectionError || !this.connection?.configured || this.stale || this.replyPending || this.connection.readOnly || !this.worktree?.isCurrent) return;
    const body = this.replyDrafts[this.replyKey(item, discussion)] ?? ''; if (!body.trim()) return;
    this.replyPending = { subscriptionId: item.id, request: { requestId: crypto.randomUUID(), discussionId: discussion.id,
      expectedVersion: discussion.version, expectedBinding: item.reviewBinding, directory: this.worktree.directory,
      expectedWorktreeRevision: this.worktree.revision, expectedConnectionRevision: this.connection.revision, body } };
    if (!this.saveReplyState()) { this.replyPending = null; return; }
    await this.submitReply();
  }
  async submitReply() {
    const pending = this.replyPending; if (!pending || pending.invalid || this.busy || this.loading) return;
    const address = this.scopeAddress; this.busy = true; this.replyError = ''; this.replyErrorKey = pending.subscriptionId + ':' + pending.request.discussionId; this.notice = '';
    let published = false;
    try {
      const receipt = await this.request(`subscriptions/${pending.subscriptionId}/replies`, { method: 'POST', body: JSON.stringify(pending.request) });
      if (address !== this.scopeAddress || !this.isConnected) return;
      if (receipt.requestId !== pending.request.requestId) throw new Error('GitLab reply receipt mismatch');
      this.replyError = receipt.error ?? '';
      this.notice = receipt.state === 'Completed' ? 'Ответ опубликован в GitLab.' : '';
      published = receipt.state === 'Completed';
      await this.load();
      // Sync only reads GitLab. Never replay a POST just to refresh the thread.
      if (receipt.state === 'Completed' && address === this.scopeAddress && this.isConnected) { await this.request(`subscriptions/${pending.subscriptionId}/sync`, { method: 'POST' }); if (address === this.scopeAddress && this.isConnected) await this.load(); }
    } catch (error) {
      if (address === this.scopeAddress) {
        this.replyError = error.message;
        if ([400, 403, 404, 409].includes(error.status)) { await this.load(); if (this.replyPending) { const exists = [...(this.subscriptions ?? []), ...this.previousSubscriptions].some(item => item.replies?.some(receipt => receipt.requestId === pending.request.requestId)); if (!exists) { this.replyPending = null; this.saveReplyState(); } } }
      }
    } finally { if (address === this.scopeAddress) {
      this.busy = false;
      if (published && this.isConnected) { await this.viewsUpdated(); this.findViewById('reply-toggle-' + pending.subscriptionId + ':' + pending.request.discussionId)?.focus(); }
    } }
  }
  async checkStoredReply(item, receipt) {
    if (this.busy || this.loading || this.replyPending?.invalid) return;
    if (this.replyPending && this.replyPending.request.requestId !== receipt.requestId) {
      this.replyError = 'Сначала проверьте другой исходный запрос этой вкладки.'; this.replyErrorKey = item.id + ':' + receipt.request.discussionId; return;
    }
    // Restore the EXACT server receipt. Replaying it returns that receipt and
    // never re-enters dispatch, even after a crash left it at Started.
    this.replyPending = { subscriptionId: item.id, request: receipt.request };
    const key = item.id + ':' + receipt.request.discussionId;
    if (this.replyDrafts[key] === undefined) this.replyDrafts = { ...this.replyDrafts, [key]: receipt.request.body };
    if (this.saveReplyState()) await this.submitReply();
  }
  async acknowledgeReply(item, receipt) {
    if (this.busy || this.loading || !confirm('Вы проверили обсуждение в GitLab и убедились, был ли опубликован этот ответ? Закрыть ожидание без повторной отправки? Исходная квитанция останется неподтверждённой.')) return;
    const address = this.scopeAddress; this.busy = true;
    try {
      await this.request(`subscriptions/${item.id}/replies/${receipt.requestId}/acknowledge`, { method: 'POST', body: JSON.stringify({ directory: this.worktree.directory, expectedWorktreeRevision: this.worktree.revision, checkedInGitLab: true }) });
      if (address === this.scopeAddress && this.isConnected) { this.notice = 'Ожидание закрыто после ручной проверки. Ответ не отправлялся повторно.'; await this.load(); }
    } catch (error) { if (address === this.scopeAddress) this.replyError = error.message; }
    finally { if (address === this.scopeAddress) this.busy = false; }
  }
  historyPicker(item) {
    return html`<label class="history-picker">Редакция MR<select aria-label=${`Редакция MR ${item.snapshot?.iid}`} .value=${this.history?.id === item.id ? String(this.history.edition) : ''} @change=${event => this.showHistory(item, Number(event.target.value))}><option value="">Текущая</option>${Array.from({ length: item.historyCount }, (_, index) => html`<option value=${index + 1}>Редакция ${index + 1}</option>`)}</select></label>`;
  }
  historyPanel(item, withPicker = true) {
    return html`${withPicker ? this.historyPicker(item) : nothing}
      ${this.history?.id === item.id ? html`<section class="history-result" aria-label=${`Сохранённая редакция ${this.history.edition}`} aria-busy=${!!this.history.loading}><h3>Сохранённая редакция ${this.history.edition}</h3>${this.history.loading ? html`<div class="preloader" role="status" aria-label="Загрузка редакции">Загрузка редакции</div>` : this.history.error ? html`<p class="error" role="alert">${this.history.error}</p><button @click=${() => this.showHistory(item, this.history.edition)}>Повторить загрузку редакции</button>` : html`<p class="hint">Исторический снимок от ${new Date(this.history.snapshot.capturedAt).toLocaleString('ru-RU')}. Отметки здесь не меняются.</p>${newestDiscussions(this.history.snapshot.discussions).map(discussion => this.discussion(item, discussion, true))}`}</section>` : nothing}`;
  }
  notes(discussion, item, historical = false, skipRoot = false) {
    const notes = oldestNotes(discussion.notes), position = notes[0]?.position;
    return html`<div class="thread-notes">${notes.map((note, index) => skipRoot && index === 0 ? nothing : html`<article class=${index ? 'note note-response' : 'note note-root'} aria-label=${`Комментарий ${note.id}`}><div class="note-avatar" style=${avatarStyle(note.authorId, item.url)} aria-hidden="true">${note.author.slice(0, 1).toUpperCase()}</div><div class="note-content"><div class="note-meta"><strong>${note.author}</strong><a href=${`${item.url}#note_${note.id}`} target="_blank" rel="noopener noreferrer" title=${`Комментарий ${note.id}`}><time datetime=${note.createdAt}>${new Date(note.createdAt).toLocaleString('ru-RU')}</time></a>${note.updatedAt !== note.createdAt ? html`<span>изменён ${new Date(note.updatedAt).toLocaleString('ru-RU')}</span>` : nothing}${this.deletion.menu(item, discussion, note, historical)}</div>
      ${note.position && !samePosition(note.position, position) ? html`<p class="path">${positionText(note.position)}</p>` : nothing}
      ${index === 0 || !samePosition(note.position, position) ? renderCommentCode(item, discussion, note) : nothing}
      ${markdown(note.body)}</div></article>`)}</div>`;
  }
  discussion(item, discussion, historical = false) {
    const key = this.replyKey(item, discussion), mark = item.marks[discussion.id], root = oldestNotes(discussion.notes)[0];
    const unresolved = receipt => ['Preparing', 'Started', 'Unknown', 'AwaitingDecision', 'AwaitingDelivery', 'ReadyToRetry', 'Deferred'].includes(receipt.state);
    const addressed = pending => pending?.subscriptionId === item.id && (pending.discussionId ?? pending.request?.discussionId) === discussion.id;
    const latest = item.reviews?.filter(job => job.discussionId === discussion.id).at(-1);
    const mustShow = !historical && !!(replyExpanded(this, item, discussion) || this.analysis.drafts[key]?.text || this.analysis.open[key] ||
      this.reviewRequests.pending[key] || this.reviewRequests.inFlight.has(key) || this.reviewRequests.errors[key] ||
      this.localStatus.pending[key] || this.localStatus.running.has(key) || this.localStatus.errors[key] ||
      addressed(this.analysis.pending) || addressed(this.resolution.pending) || addressed(this.deletion.pending) ||
      this.resolution.errorKey === key && this.resolution.error || this.resolution.runningKey === key || this.reviewConfigKey === key || ['Queued', 'Running', 'Unknown', 'Failed', 'NeedsClarification', 'Blocked'].includes(latest?.status) ||
      item.resolutions?.some(receipt => receipt.request.discussionId === discussion.id && unresolved(receipt)) ||
      item.deletions?.some(receipt => receipt.request.discussionId === discussion.id && ['Started', 'Unknown', 'Rejected'].includes(receipt.state) && !receipt.acknowledgedAt) ||
      this.analysis.items.some(entry => entry.subscriptionId === item.id && entry.proposal.discussionId === discussion.id &&
        (entry.error || entry.execution?.error || ['Queued', 'CreatingChat', 'Running', 'Uncertain', 'Blocked', 'Failed'].includes(entry.execution?.status))));
    const closed = discussion.resolved === true, expanded = !closed || mustShow || !!this.resolvedOpen[key];
    const toggle = async () => {
      this.resolvedOpen = { ...this.resolvedOpen, [key]: !expanded }; this.requestUpdate();
      await this.updateComplete; this.renderRoot.getElementById('resolved-toggle-' + key)?.focus();
    };
    const excerpt = root.body.replace(/\s+/g, ' ').trim();
    return html`<article class=${expanded ? 'discussion' : 'discussion resolved-compact'} data-local-state=${displayState(mark)} data-gitlab-resolved=${closed} data-collapsed=${!expanded} aria-label=${`Обсуждение ${discussion.id}`}>
      ${!expanded ? html`<button id=${'resolved-toggle-' + key} class="resolved-summary" aria-expanded="false" aria-controls=${'discussion-body-' + key} aria-describedby=${'resolved-preview-' + key} aria-label=${`Развернуть решённое обсуждение ${discussion.id}`} @click=${toggle}>
        ${icon('chevron_right')}<span class="gitlab-thread-state">GitLab: закрыто</span><span class="resolved-preview" id=${'resolved-preview-' + key} title=${excerpt}><strong>${root.author}</strong> · ${excerpt.slice(0, 140)}${excerpt.length > 140 ? '…' : ''}</span>${statusBadge(item, discussion)}${relevanceBadge(item, discussion, historical)}
      </button><div id=${'discussion-body-' + key} hidden></div>` : html`${closed && !mustShow ? html`<button id=${'resolved-toggle-' + key} class="collapse-resolved" aria-expanded="true" aria-controls=${'discussion-body-' + key} aria-label=${`Свернуть решённое обсуждение ${discussion.id}`} @click=${toggle}>${icon('expand_less')}Свернуть</button>` : nothing}
        <div id=${'discussion-body-' + key}>${this.discussionBody(item, discussion, historical)}</div>`}
    </article>`;
  }
  discussionBody(item, discussion, historical = false) {
    const root = oldestNotes(discussion.notes)[0];
    return html`<div class="toolbar discussion-heading">
      ${statusBadge(item, discussion)}
      <a class="discussion-context" href=${`${item.url}#note_${root.id}`} target="_blank" rel="noopener noreferrer" title="Открыть обсуждение в GitLab">${icon(root.position ? 'description' : 'chat_bubble_outline')}<span>${root.position ? positionText(root.position) : 'Обсуждение в GitLab'}</span>${icon('open_in_new')}</a>
      <span class="gitlab-thread-state" title="Статус обсуждения в GitLab — отдельно от локального">GitLab: ${discussion.resolved === true ? 'закрыто' : discussion.resolved === false ? 'открыто' : 'обычный комментарий'}</span>
      ${relevanceBadge(item, discussion, historical)}</div>
      ${this.notes(discussion, item, historical)}
      ${this.discussionActions(item, discussion, historical)}`;
  }
  discussionActions(item, discussion, historical = false, inline = false, area = 'all') {
    const mark = item.marks[discussion.id], changed = markStale(item, discussion, mark);
    const reviews = (item.reviews ?? []).filter(job => job.discussionId === discussion.id), latest = reviews.at(-1);
    const active = reviews.some(job => ['Queued', 'Running', 'Unknown'].includes(job.status)), key = this.replyKey(item, discussion);
    const hasLocalClose = latest?.recommendation?.action === 'Resolve' && latest.isCurrent && latest.codeContext?.isCurrent !== false && latest.status === 'Answered' && mark?.state !== 'Done';
    const detail = !!this.threadDetails[key], codeIssue = latest?.codeContext?.isCurrent === false || item.codeRefresh?.[discussion.id]?.state === 'Error';
    if (area === 'answer') return reviews.length ? this.analysis.render(item, discussion, reviews, historical, true, 'answer') : html`<section aria-label=${`Ревью ИИ ${discussion.id}`}><h4>${icon('auto_awesome')}Ответ ИИ</h4><p class="hint">Ещё не передано на обработку ИИ</p></section>`;
    return html`${inline ? reviews.length ? this.analysis.render(item, discussion, reviews, historical, true, area) : area === 'all' ? html`<p class="hint">Ещё не передано на обработку ИИ</p>` : nothing : nothing}
      ${codeIssue && item.codeRefresh?.[discussion.id]?.state === 'Error' ? html`<p class="hint" role="status">Не удалось обновить исходные данные. Прежняя оценка не подтверждена. <button @click=${() => this.codeContexts.check(item, discussion)} ?disabled=${this.codeContexts.pendingKeys.has(key)}>Повторить проверку</button></p>` : nothing}
      ${!historical ? html`<div class="thread-actions">
        <button id=${'reply-toggle-' + key} aria-expanded=${replyExpanded(this, item, discussion)} aria-controls=${'reply-' + key} @click=${() => this.toggleReply(item, discussion)} ?disabled=${this.busy || this.loading}>${icon('reply')}Ответить</button>
        <button class="primary" id=${'review-toggle-' + key} title=${this.model ? `Отдельная сессия · ${this.models.find(model => model.id === this.model)?.name ?? this.model}` : 'Сначала выберите модель; выбор ничего не запускает'} @click=${() => this.reviewAction(item, discussion)} ?disabled=${this.loading || this.modelLoading || !this.connection?.configured || !this.fresh(item) || active || this.reviewRequests.blocked(item, discussion)}>${icon('auto_awesome')}Разобрать с ИИ</button>
        ${this.localStatus.render(item, discussion, !hasLocalClose)}
        ${this.resolution.action(item, discussion)}
      </div>${changed ? html`<p class="attention" role="status">Есть изменения после отметки. Прежняя отметка не подтверждает обработку новой редакции.</p>` : nothing}
      ${!historical ? this.reviewRequests.render(item, discussion) : nothing}
      ${renderReplyComposer(this, item, discussion)}
      ${this.resolution.render(item, discussion, historical, false)}
      ${this.reviewConfigKey === key ? html`<section class="review-config" data-review-config aria-label=${`Модель разбора ${discussion.id}`} aria-busy=${this.modelLoading}><h4>Модель для разбора</h4>${reviewOptions(this, 'разбора')}<p class="hint">Выбор ничего не запускает. Затем нажмите «Разобрать с ИИ»: отдельная сессия только анализирует обсуждение и Diff; возможна оплата провайдеру.</p><button @click=${async () => { this.reviewConfigKey = ''; await this.viewsUpdated(); this.findViewById('review-toggle-' + key)?.focus(); }}>Закрыть выбор модели</button></section>` : nothing}` : nothing}
      ${historical && mark ? html`<p class="hint">Сохранённая отметка: ${states[mark.state] ?? mark.state}${changed ? ' · прежняя редакция' : ''}</p>` : nothing}
      ${!inline ? this.analysis.render(item, discussion, reviews, historical) : nothing}
      ${inline ? html`<button type="button" aria-expanded=${detail} @click=${() => { this.threadDetails = { ...this.threadDetails, [key]: !detail }; this.requestUpdate(); }}>${detail ? 'Закрыть историю обработки' : 'История обработки'}</button>${detail ? this.discussionDetails(item, discussion, historical, false) : nothing}` : html`<details class="thread-details" ?open=${detail} @toggle=${event => { if (event.currentTarget.open !== !!this.threadDetails[key]) { this.threadDetails = { ...this.threadDetails, [key]: event.currentTarget.open }; this.requestUpdate(); } }}><summary>Детали</summary>${detail ? this.discussionDetails(item, discussion, historical) : nothing}</details>`}`;
  }
  discussionDetails(item, discussion, historical, showCode = true) {
    const mark = item.marks[discussion.id];
    return html`${showCode ? this.codeContexts.render(item, discussion, historical) : nothing}<p class="hint">GitLab: ${discussion.resolved === null ? 'обычный комментарий' : discussion.resolved ? 'закрыто' : 'открыто'}. Локальное закрытие не меняет GitLab.</p>
      ${mark ? html`<p class="hint">Локальная отметка: ${states[mark.state] ?? mark.state} · ${mark.source === 'AI' ? 'ИИ' : mark.source === 'Human' ? 'вручную' : 'прежние данные'} · ${new Date(mark.at).toLocaleString('ru-RU')}</p>${mark.reason ? html`<p>${mark.reason}</p>` : nothing}` : nothing}${this.resolution.history(item, discussion)}`;
  }
  workspace() { return renderWorkspace(this); }
  render() { return this.workspace(); }
  connectionPanel() { return renderConnection(this); }
}
customElements.define('tg-gitlab-comments', Comments);
registerRemarksSource(Comments);
