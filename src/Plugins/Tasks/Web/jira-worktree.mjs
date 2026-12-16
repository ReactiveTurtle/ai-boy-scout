import { PluginWidget, html, nothing, icon, uiButton } from 'todograph:ui/sdk.mjs';
import { ContributionSlotController } from 'todograph:ui/contributions.mjs';
import { css, unsafeCSS } from 'lit';
import styles from './styles.scss';
import { importBoardIntent } from './board-intents.mjs';
import { invalidateJiraTags } from './jira-tag-invalidation.mjs';
import { searchStateLabel, searchDecisionView, searchIsActive } from './worktree-search.mjs';
import './jira-mr-worktree.mjs';

const pendingStates = new Set(['Draft', 'Submitting', 'Queued', 'Running', 'CancelRequested', 'Unknown', 'WaitingDecision', 'ReadyToSubmit', 'Deferred']);
const labels = { Draft: 'Форма создания подготовлена', Submitting: 'Подтверждаем приём', Queued: 'Создание в очереди', Running: 'ИИ создаёт worktree', CancelRequested: 'Останавливаем создание', Unknown: 'Исход создания не подтверждён', WaitingDecision: 'Создание ждёт решения', ReadyToSubmit: 'Продолжаем исходное создание', Deferred: 'Создание отложено', Question: 'ИИ уточняет создание', Created: 'Worktree создан и привязан', CreatedUnlinked: 'Создан — нужна привязка', Failed: 'Создание не выполнено', Canceled: 'Создание отменено' };
class JiraWorktree extends PluginWidget {
  static styles = [PluginWidget.styles, css`${unsafeCSS(styles)}`];
  static properties = { ...PluginWidget.properties, project: { attribute: false }, global: { type: Boolean }, terminal: { type: Boolean }, legacyProject: { attribute: false }, row: { attribute: false }, creation: { attribute: false }, search: { attribute: false }, localSearch: { state: true }, searchBusy: { state: true }, searchHidden: { state: true }, searchForm: { state: true }, mode: { state: true }, catalog: { state: true }, reading: { state: true }, readError: { state: true }, selected: { state: true }, expectedRevision: { state: true }, surface: { state: true }, sourceError: { state: true }, sourceLoading: { state: true }, projectChoices: { state: true }, projectChoice: { state: true }, projectError: { state: true } };
  constructor() { super(); this.pluginId = 'tasks'; this.project = ''; this.row = null; this.creation = null; this.scope = ''; this.mode = ''; this.catalog = null; this.reading = false; this.readError = ''; this.selected = ''; this.epoch = 0; this.surface = null; this.sourceError = ''; this.sourceLoading = false; this.sourceContainer = document.createElement('div'); }
  get projectId() { return this.project; }
  get key() { return (this.global ? 'todograph:tasks:board:worktree' : super.key) + ':' + (this.row?.issue.id ?? ''); }
  get draftKey() { return this.key + ':draft'; }
  get issuePath() { return `jira/issues/${encodeURIComponent(this.row?.issue.id ?? '')}`; }
  get running() { return pendingStates.has(this.creation?.state); }
  get searchState() { return this.localSearch ?? this.search; }
  get inlineSearch() { return ['search', 'mr'].includes(this.mode) || this.mode === 'project' && ['search', 'mr'].includes(this.nextMode); }
  updated(changed = new Map()) {
    const scope = `${this.global ? 'board' : this.project}:${this.row?.issue.id}`;
    if (scope === this.scope) {
      if (changed.has('search') && this.search) {
        const local = this.localSearch;
        if (local?.state !== 'Rejected' && (!local || local.requestId === this.search.requestId && (searchIsActive(local) || !searchIsActive(this.search)) || !local.pending && local.requestId !== this.search.requestId)) this.localSearch = null;
        if (!this.renderRoot.querySelector('tg-worktree-search')) this.searchBusy = false;
      }
      if (this.global && !this.mode && !this.pending && !this.surface) this.project = this.creation?.projectId ?? this.row?.worktree?.projectId ?? this.project;
      if (this.surface && this.creation?.requestId === this.surface.bindingId && ['Created', 'CreatedUnlinked', 'Canceled'].includes(this.creation.state)) this.disposeSource();
      if (this.pending?.kind === 'create' && this.creation?.requestId === this.pending.body.requestId && !['Unknown', 'Submitting'].includes(this.creation.state)) {
        try { sessionStorage.removeItem(this.key); this.pending = null; } catch { this.error = 'Приём подтверждён, но RequestId не удалось убрать из хранилища вкладки.'; }
      } return;
    }
    this.cancelRead(); this.scope = scope; this.catalog = null; this.reading = false; this.readError = ''; this.error = ''; this.notice = ''; this.busy = false; this.mode = ''; this.localSearch = null; this.searchBusy = false;
    this.expectedRevision = this.row?.worktreeRevision ?? 0; this.selected = this.row?.worktree?.directory ?? '';
    try {
      if (this.global && this.legacyProject) {
        const prefix = `/api/plugins/tasks/projects/${this.legacyProject}/${this.issuePath}/`;
        importBoardIntent(this.key, `todograph:plugin-intent:v1:tasks:tg-jira-worktree:${this.legacyProject}::${this.row?.issue.id}`, new Map(['worktree', 'creation', 'creation/open', 'creation/cancel', 'creation/reply', 'creation/resume', 'creation/retry'].map(path => [prefix + path, prefix + path])), this.legacyProject);
      }
      const draft = JSON.parse(sessionStorage.getItem(this.draftKey) ?? 'null');
      this.pending = JSON.parse(sessionStorage.getItem(this.key) ?? 'null');
      if (this.global) this.project = this.pending?.path?.match(/^\/api\/plugins\/tasks\/projects\/([0-9a-f-]{36})\//i)?.[1] ?? this.creation?.projectId ?? draft?.project ?? this.row?.worktree?.projectId ?? '';
      if (this.pending && (!this.pending.path?.startsWith(this.url(this.issuePath + '/')) || !/^[0-9a-f-]{36}$/i.test(this.pending.body?.requestId ?? ''))) throw new Error('Invalid intent');
      if (draft) { this.description = typeof draft.description === 'string' ? draft.description : ''; this.lastQuestion = draft.lastQuestion; this.selected = typeof draft.selected === 'string' ? draft.selected : this.selected; this.expectedRevision = Number.isInteger(draft.expectedRevision) ? draft.expectedRevision : this.expectedRevision; }
    } catch { this.pending = { invalid: true }; this.error = 'Исходный запрос не прочитан. Восстановите хранилище вкладки; новый запрос не отправлен.'; }
    if (this.pending?.kind === 'link') void this.reconcileLink();
  }
  disposeSource() { this.sourceController?.dispose(); this.sourceController = null; this.surface = null; this.sourceContainer.replaceChildren(); this.openedBinding = null; clearInterval(this.sourceTimer); this.sourceTimer = null; this.sourceLoading = false; }
  cancelRead() { this.epoch++; this.controller?.abort(); this.disposeSource(); }
  disconnectedCallback() { this.cancelRead(); super.disconnectedCallback(); }
  remember() {
    try { sessionStorage.setItem(this.draftKey, JSON.stringify({ project: this.project, description: this.description, selected: this.selected, expectedRevision: this.expectedRevision, lastQuestion: this.lastQuestion })); }
    catch { this.error = 'Черновик не сохранился. Не закрывайте вкладку до подтверждения результата.'; }
  }
  async open(mode, chosen = false) {
    if (this.global && mode === 'search' && chosen !== true) return this.selectProject('search');
    if (this.global && chosen !== true && !this.pending && !this.running && this.creation?.state !== 'Question') return this.selectProject(mode);
    if (mode === 'create') return this.openOwner(true);
    if (mode === 'search') { this.searchHidden = false; this.searchForm = true; }
    this.mode = mode;
    try { if (!this.pending && !sessionStorage.getItem(this.draftKey)) { this.expectedRevision = this.row.worktreeRevision ?? 0; this.selected = this.row.worktree?.directory ?? ''; } } catch { this.error = 'Хранилище вкладки недоступно.'; }
    await this.updateComplete;
    if (!['search', 'mr'].includes(mode)) { const dialog = this.renderRoot.querySelector('dialog'); if (!dialog.open) dialog.showModal(); }
    if (mode === 'link') void this.loadCatalog();
  }
  close() {
    const search = this.inlineSearch; this.renderRoot.querySelector('dialog')?.close();
    // Keep an already submitted child alive only for original-intent reconciliation.
    if (this.mode === 'search') this.searchHidden = true; else this.mode = '';
    if (search) this.renderRoot.querySelector('.search-launch')?.focus();
  }
  async selectProject(mode) {
    this.nextMode = mode; this.projectChoice = this.project || ''; this.mode = 'project'; this.projectError = '';
    await this.updateComplete;
    if (!['search', 'mr'].includes(mode)) { const dialog = this.renderRoot.querySelector('dialog'); if (!dialog.open) dialog.showModal(); }
    if (this.projectChoices) return;
    try { const choices = await this.request('/api/projects'); if (!Array.isArray(choices)) throw new Error('Список проектов не подтверждён.'); this.projectChoices = choices; }
    catch (error) { this.projectError = error.message; }
  }
  async continueProject() {
    if (!this.projectChoice || !this.projectChoices?.some(row => row.id === this.projectChoice) || this.busy || this.pending) return;
    this.cancelRead(); this.reading = false; this.project = this.projectChoice; this.catalog = null; this.readError = ''; this.remember();
    const mode = this.nextMode; this.close();
    if (mode === 'create') await this.openOwner(true); else await this.open(mode, true);
  }
  async loadCatalog() {
    if (this.reading || !this.project) return;
    this.reading = true; const epoch = this.epoch, scope = this.scope; this.controller = new AbortController();
    try { const result = await this.request(this.url('worktrees'), { signal: this.controller.signal }); if (epoch === this.epoch && scope === this.scope && this.isConnected) { this.catalog = result; this.readError = result.error ?? (!result.loaded ? 'Каталог ещё не загружен. Повторите чтение.' : ''); } }
    catch (error) { if (epoch === this.epoch && error.name !== 'AbortError') this.readError = error.message; }
    finally { if (epoch === this.epoch) this.reading = false; }
  }
  changed() { this.dispatchEvent(new CustomEvent('jira-worktree-changed', { bubbles: true, composed: true })); }
  searchProgress(event) {
    const data = event.detail;
    if (data.projectId !== this.project || data.issueId !== this.row?.issue.id) return;
    const wasPending = this.localSearch?.pending;
    this.searchBusy = !!data.busy;
    if ('search' in data) this.localSearch = data.search;
    if (data.background) { this.searchHidden = true; this.searchForm = false; this.renderRoot.querySelector('.search-launch')?.focus(); }
    // Background progress lives in the row; only an unconfirmed intent keeps reads.
    if (wasPending && data.search && !data.search.pending && data.search.state !== 'Rejected') this.changed();
  }
  async openSearchState(job) {
    this.project = job.projectId; this.searchForm = false; this.searchHidden = false; this.mode = 'search';
    await this.updateComplete;
    // A command must not race the child's initial scope/intent restoration.
    await this.renderRoot.querySelector('tg-worktree-search')?.updateComplete;
  }
  async searchControl(job, action, optionId = null) {
    if (this.searchBusy || this.busy || this.pending) return;
    this.searchBusy = true;
    try {
      await this.openSearchState(job);
      const child = this.renderRoot.querySelector('tg-worktree-search');
      if (optionId) await child.replyOriginal(job.requestId, job.problem.decisionId, optionId);
      else await child.commandOriginal(job.requestId, action);
    } finally { this.searchBusy = false; }
  }
  searchOverview(job, blocked) {
    if (!job) return nothing;
    const count = job.candidateCount ?? job.candidates?.length ?? 0;
    return html`<section class="search-overview" aria-label=${`Поиск worktree ${this.row.issue.key}`}>
      <p class="search-overview-state" role="status">${['Submitting', 'Running'].includes(job.state) ? html`<span class="preloader" role="status" aria-label=${searchStateLabel(job)}></span>` : icon(job.state === 'Completed' ? 'check_circle' : ['WaitingDecision', 'Failed', 'Unknown', 'Rejected'].includes(job.state) ? 'warning' : 'search')}<strong>${job.state === 'Completed' ? count ? `Кандидатов: ${count}` : 'Совпадений нет' : searchStateLabel(job)}</strong></p>
      ${job.message && !job.problem && ['Failed', 'Unknown', 'Rejected', 'Deferred'].includes(job.state) ? html`<p class="hint">${job.message}</p>` : nothing}
      <div class="actions">${uiButton({ label: job.state === 'Completed' ? 'Посмотреть результат' : 'Открыть состояние поиска', icon: job.state === 'Completed' ? 'list' : 'open_in_new', variant: 'outlined', color: 'gray', compact: true, disabled: blocked, onClick: () => this.openSearchState(job) })}
        ${['Queued', 'Running'].includes(job.state) ? uiButton({ label: 'Отменить поиск', variant: 'outlined', color: 'gray', compact: true, disabled: blocked || this.searchBusy, onClick: () => this.searchControl(job, 'cancel') }) : nothing}
        ${job.state === 'Deferred' ? uiButton({ label: this.terminal ? 'Продолжить поиск вручную' : 'Продолжить поиск', compact: true, disabled: blocked || this.searchBusy, onClick: () => this.searchControl(job, 'resume') }) : nothing}
      </div>
    </section>`;
  }
  projectForm() { return html`<p class="hint">Выберите проект, среди worktree которого искать. Список задач Jira остаётся общим.</p>${this.projectError ? html`<tg-alert tone="error" heading="Проекты не загружены" .message=${this.projectError} action-label="Повторить" @alertaction=${() => this.selectProject(this.nextMode)}></tg-alert>` : !this.projectChoices ? html`<span class="preloader" role="status" aria-label="Загрузка проектов"></span>` : html`<div class="project-choice"><label>Проект для worktree<select aria-label="Проект для worktree" .value=${this.projectChoice ?? ''} @change=${event => this.projectChoice = event.target.value}><option value="">Выберите проект</option>${this.projectChoices.map(row => html`<option value=${row.id}>${row.name}</option>`)}</select></label>${uiButton({ label: 'Продолжить', disabled: !this.projectChoice, onClick: () => this.continueProject() })}</div>`}`; }
  worktreeMessages() { return html`${this.busy ? html`<span class="preloader" role="status" aria-label="Сохранение действия worktree"></span>` : nothing}
    ${this.error ? html`<tg-alert tone="error" heading="Действие не подтверждено" .message=${this.error}></tg-alert>` : nothing}${this.notice ? html`<p class="notice" role="status">${this.notice}</p>` : nothing}
    ${this.pending ? html`<div class="pending"><p>Исходный запрос <code>${this.pending.body?.requestId ?? 'не прочитан'}</code>. Новый ID не создаётся.</p>${!this.pending.invalid ? html`<div class="actions"><button ?disabled=${this.busy} @click=${() => this.pending.kind === 'link' ? this.reconcileLink() : this.changed()}>Проверить состояние</button><button ?disabled=${this.busy} @click=${() => this.send(this.pending.kind, '', {}, true)}>Повторить исходный запрос</button></div>` : nothing}</div>` : nothing}`; }
  async send(kind, path, body, replay = false) {
    if (this.busy || this.pending?.invalid || this.pending && !replay) return;
    const intent = replay ? this.pending : { kind, path: this.url(path), body: { ...body, requestId: crypto.randomUUID() } };
    const key = this.key, scope = this.scope, project = this.project, issueId = this.row.issue.id; const current = () => this.isConnected && this.key === key && this.scope === scope && this.project === project;
    try { sessionStorage.setItem(key, JSON.stringify(intent)); } catch { this.error = 'RequestId не сохранился. Действие не отправлено.'; return; }
    this.pending = intent; this.busy = true; this.error = ''; this.notice = '';
    try {
      const result = await this.request(intent.path, { method: 'POST', body: JSON.stringify(intent.body) });
      if (intent.kind === 'link' && (result.requestId !== intent.body.requestId || result.state !== 'Completed' || result.jiraWorktree?.issueId !== issueId)) throw new Error('Квитанция связи не подтверждена.');
      if (intent.kind === 'link') invalidateJiraTags();
      if (intent.kind === 'create' && result.creation?.requestId !== intent.body.requestId) throw new Error('Исход создания не подтверждён.');
      if (intent.kind === 'create' && ['Unknown', 'Submitting'].includes(result.creation.state)) throw new Error(result.creation.message ?? 'Приём не подтверждён. Сохранён исходный RequestId для проверки и явного повтора.');
      if (intent.kind === 'open' && result.surface && (!result.surface.bindingId || !result.surface.pluginId || result.surface.slot !== 'repository.toolbar')) throw new Error('Публичная форма владельца не подтверждена.');
      sessionStorage.removeItem(key);
      if (current()) { this.pending = null; this.notice = intent.kind === 'link' ? 'Связь сохранена.' : intent.kind === 'cancel' ? 'Запрошена остановка исходного создания.' : 'Запрос создания сохранён. Результат появится на карточке.';
        if (intent.kind === 'link') { sessionStorage.removeItem(this.draftKey); this.expectedRevision = result.jiraWorktree.revision; this.close(); }
        if (intent.kind === 'open' && result.surface) { this.surface = result.surface; this.sourceError = ''; await this.mountSource(); }
        this.changed(); }
    } catch (error) {
      if (['link', 'create', 'open'].includes(intent.kind) && [400, 403, 404, 409].includes(error.status)) { sessionStorage.removeItem(key); if (current()) this.pending = null; }
      if (current()) { this.error = error.message; this.changed(); }
    } finally { if (current()) this.busy = false; }
  }
  async reconcileLink() {
    const intent = this.pending, issueId = this.row?.issue.id; if (intent?.kind !== 'link' || !issueId || this.busy) return; const key = this.key; this.busy = true;
    try { const receipt = await this.request(this.url(`receipts/${intent.body.requestId}`)); if (receipt.requestId !== intent.body.requestId || receipt.state !== 'Completed' || receipt.jiraWorktree?.issueId !== issueId) throw new Error('Квитанция не подтверждена.'); invalidateJiraTags(); sessionStorage.removeItem(key); sessionStorage.removeItem(key + ':draft'); if (this.key === key && this.isConnected) { this.pending = null; this.expectedRevision = this.row.worktreeRevision ?? receipt.jiraWorktree.revision; this.selected = this.row.worktree?.directory ?? ''; this.notice = 'Исходная связь подтверждена квитанцией.'; this.changed(); } }
    catch (error) { if (this.key === key) this.error = error.status === 404 ? 'Квитанция пока не найдена. Повтор возможен только с исходным RequestId.' : error.message; }
    finally { if (this.key === key) this.busy = false; }
  }
  save() {
    const item = this.catalog?.items?.find(item => item.directory === this.selected);
    if (this.readError || !this.catalog?.loaded || this.selected && !item) return;
    void this.send('link', this.issuePath + '/worktree', { expectedRevision: this.expectedRevision, worktree: item ? { pluginId: this.catalog.pluginId, directory: item.directory, branch: item.branch } : null });
  }
  async openOwner(chosen = false) {
    if (this.global && chosen !== true && !this.pending && !this.running && this.creation?.state !== 'Question') return this.selectProject('create');
    if (this.pending && this.pending.kind !== 'open') return this.open('link');
    if (this.pending?.kind === 'open') return this.send('open', '', {}, true);
    await this.send('open', this.issuePath + '/creation/open', { expectedRevision: this.row.worktreeRevision ?? 0 });
  }
  async mountSource() {
    this.sourceController?.dispose(); clearInterval(this.sourceTimer); this.openedBinding = null;
    await this.updateComplete;
    const surface = this.surface, scope = this.scope; if (!surface || !this.isConnected) return;
    this.sourceLoading = true;
    this.sourceController = new ContributionSlotController({ slot: surface.slot, selection: { pluginId: surface.pluginId, element: surface.element }, containerFor: () => this.sourceContainer, onUnmount: () => { this.openedBinding = null; },
      onChange: (records, discovery) => {
        if (!this.isConnected || this.surface !== surface || this.scope !== scope) return;
        this.sourceLoading = !records.some(row => row.state === 'ready') && !discovery.error && !records.some(row => row.error);
        this.sourceError = discovery.error ?? records.find(row => row.error)?.error ?? '';
        const node = records.find(row => row.state === 'ready')?.elementNode;
        if (!node || this.openedBinding === surface.bindingId) return;
        this.openedBinding = surface.bindingId;
        if (typeof node.openWorktreeCreation !== 'function') { this.sourceError = 'Владелец не поддерживает публичное открытие формы. Обновите совместимый плагин.'; return; }
        node.addEventListener('worktreecreationchange', event => { if (this.surface === surface && event.detail?.projectId === this.project && event.detail?.bindingId === surface.bindingId) this.changed(); });
        void node.openWorktreeCreation(this.sourceContext(surface).creationBinding).catch(error => { if (this.surface === surface) this.sourceError = error.message; });
      } });
    this.sourceController.setContext(this.sourceContext(surface));
    this.sourceTimer = setInterval(() => void this.sourceController?.refresh(), 15000);
  }
  sourceContext(surface) {
    return { projectId: this.project, epoch: this.epoch, active: true, repositoryPath: surface.repositoryPath, creationBinding: { bindingId: surface.bindingId, consumerId: this.pluginId, consumerContract: '1.0', description: surface.description, previousRequestId: surface.previousRequestId, nativeRequestId: surface.nativeRequestId } };
  }
  render() {
    if (!this.row) return nothing;
    const link = this.row.worktree, creation = this.creation, blocked = this.busy || !!this.pending;
    return html`<section class="jira-worktree" aria-label=${`Worktree ${this.row.issue.key}`}>
      <div class="worktree-row"><div class="worktree-reference">${link ? html`<a href=${`/projects/${link.projectId ?? this.project}/worktree?directory=${encodeURIComponent(link.directory)}`}>${icon('account_tree')}${link.branch ?? 'Без ветки'}${icon('open_in_new')}</a><code>${link.directory}</code>` : html`<span class="hint">${icon('account_tree')}Worktree не привязан</span>`}</div>
        <div class="actions worktree-actions">${uiButton({ label: link ? 'Изменить связь' : 'Выбрать существующий', icon: 'folder_open', variant: 'outlined', color: 'gray', compact: true, onClick: () => this.open('link') })}${uiButton({ label: 'Найти по MR', icon: 'merge', variant: 'outlined', color: 'gray', compact: true, disabled: blocked, onClick: () => this.open('mr') })}${uiButton({ label: 'Найти worktree с ИИ', icon: 'search', variant: 'outlined', color: 'gray', compact: true, className: 'search-launch', disabled: blocked, onClick: () => searchIsActive(this.searchState) ? this.openSearchState(this.searchState) : this.open('search') })}${!this.surface ? uiButton({ label: 'Создать worktree', icon: 'auto_awesome', variant: 'outlined', color: 'gray', compact: true, disabled: this.busy, onClick: () => this.openOwner() }) : nothing}</div>
        ${this.mode !== 'search' || this.searchHidden ? this.searchOverview(this.searchState, blocked) : nothing}
      </div>
      ${this.mode !== 'search' || this.searchHidden ? searchDecisionView(this.searchState, this.searchState?.projectId, blocked || this.searchBusy, id => this.searchControl(this.searchState, '', id), () => this.searchControl(this.searchState, 'publish')) : nothing}
      ${this.inlineSearch ? html`<section class="search-inline" ?hidden=${this.mode === 'search' && this.searchHidden} aria-label=${`Поиск worktree ${this.row.issue.key}`} @keydown=${event => { if (event.key === 'Escape') { event.preventDefault(); this.close(); } }}>
        <div class="toolbar"><h3>${this.mode === 'project' ? 'Проект для поиска' : this.mode === 'mr' ? 'Worktree по связанным MR' : this.searchForm ? 'Новый поиск worktree' : 'Кандидаты worktree'}</h3>${uiButton({ label: 'Закрыть', variant: 'outlined', color: 'gray', compact: true, onClick: () => this.close() })}</div>
        ${this.worktreeMessages()}
        ${this.mode === 'project' ? this.projectForm() : this.mode === 'mr' ? html`<tg-jira-mr-worktree .project=${this.project} .projectName=${this.projectChoices?.find(row => row.id === this.project)?.name ?? this.project} .row=${this.row} .blocked=${blocked} @candidate-link=${event => { if (event.detail.projectId === this.project && !blocked) void this.send('link', this.issuePath + '/worktree', { expectedRevision: event.detail.expectedRevision, worktree: event.detail.worktree }); }}></tg-jira-mr-worktree>` : html`${this.searchForm && this.projectChoices?.some(row => row.id === this.project) ? html`<p class="hint">Проект: ${this.projectChoices.find(row => row.id === this.project).name}</p>` : nothing}<tg-worktree-search .project=${this.project} .terminal=${this.terminal} .row=${this.row} .blocked=${blocked} .form=${!!this.searchForm && !this.searchHidden} .background=${!!this.searchHidden} @worktree-search-state=${this.searchProgress} @candidate-link=${event => { if (event.detail.projectId === this.project && !blocked) void this.send('link', this.issuePath + '/worktree', { expectedRevision: event.detail.expectedRevision, worktree: event.detail.worktree }); }}></tg-worktree-search>`}
      </section>` : nothing}
      ${this.surface ? html`<section aria-label="Создание у владельца worktree" aria-busy=${this.sourceLoading}>${this.sourceLoading ? html`<span class="preloader" role="status" aria-label="Открытие формы создания worktree"></span>` : nothing}${this.sourceContainer}${this.sourceError ? html`<tg-alert tone="error" heading="Форма владельца недоступна" .message=${this.sourceError} action-label="Повторить подключение" @alertaction=${this.openOwner}></tg-alert>` : nothing}</section>` : nothing}
      ${creation ? html`<div class="creation-summary" role="status"><p>${icon(creation.state === 'Created' ? 'check_circle' : creation.state === 'Unknown' || creation.state === 'Failed' ? 'warning' : 'account_tree')}${labels[creation.state] ?? 'Состояние создания'}</p>${creation.message ? html`<p class="hint">${creation.message}</p>` : nothing}${creation.state === 'Question' ? html`<p>${creation.question}</p><button @click=${() => this.open('create')}>Ответить ИИ</button>` : nothing}${creation.directory && creation.state === 'CreatedUnlinked' ? html`<p class="worktree-path"><code>${creation.directory}</code></p><a href=${`/projects/${this.project}/worktree?directory=${encodeURIComponent(creation.directory)}`}>Открыть созданный worktree</a>` : nothing}</div>` : nothing}
      ${this.error && (!this.mode || this.inlineSearch && this.searchHidden) ? html`<tg-alert tone="warning" heading="Нужно проверить worktree" .message=${this.error} action-label="Открыть проверку" @alertaction=${() => this.open(this.pending?.kind === 'link' ? 'link' : 'create')}></tg-alert>` : nothing}
      ${creation && !creation.ownerUi && creation.state === 'Unknown' ? html`<div class="actions"><button ?disabled=${blocked} @click=${this.changed}>Перечитать исходное создание</button><button ?disabled=${blocked} @click=${() => this.send('retry', this.issuePath + '/creation/retry', { originalId: creation.requestId })}>Повторить исходный запрос владельцу</button></div><p class="hint">Восстановление прежней операции: <code>${creation.requestId}</code>. Новый ID создания не назначается; новую форму до подтверждения результата не запускаем.</p>` : nothing}
      ${creation && !creation.ownerUi && ['Queued', 'Running'].includes(creation.state) ? html`<button ?disabled=${blocked} @click=${() => this.send('cancel', this.issuePath + '/creation/cancel', { originalId: creation.requestId })}>Запросить остановку прежнего создания</button>` : nothing}
      ${creation?.problem ? this.problemView(creation, blocked) : creation?.state === 'Deferred' ? html`<button ?disabled=${this.busy} @click=${() => this.send('resume', this.issuePath + '/creation/resume', { originalId: creation.requestId })}>Продолжить исходное создание</button>` : nothing}
      <dialog aria-label=${`Worktree задачи ${this.row.issue.key}`} @cancel=${() => this.mode = ''}><div class="toolbar"><h2>${this.mode === 'project' ? 'Проект для worktree' : this.mode === 'link' ? 'Привязать worktree' : 'Создать worktree через ИИ'}</h2><button @click=${this.close}>Закрыть</button></div><p>${this.row.issue.key} · ${this.row.issue.title}</p>
        ${this.mode === 'project' && !this.inlineSearch ? this.projectForm() : nothing}
        ${!this.inlineSearch ? this.worktreeMessages() : nothing}
        ${this.mode === 'link' ? this.linkForm(blocked) : nothing}
      </dialog></section>`;
  }
  linkForm(blocked) { return html`<section aria-busy=${this.reading && !this.catalog ? 'true' : 'false'}><div class="toolbar"><h3>Существующий worktree</h3><button @click=${this.loadCatalog} ?disabled=${this.reading}>Перечитать каталог</button></div>${this.reading && !this.catalog ? html`<span class="preloader" role="status" aria-label="Загрузка каталога worktree"></span>` : nothing}
    ${this.readError ? html`<tg-alert tone="warning" heading="Каталог worktree недоступен" .message=${this.readError} action-label="Повторить чтение" .busy=${this.reading} @alertaction=${this.loadCatalog}></tg-alert>` : nothing}
    <label>Worktree<select aria-label="Worktree задачи Jira" ?disabled=${blocked || !this.catalog?.loaded} @change=${event => { this.selected = event.target.value; this.remember(); }}><option value="" ?selected=${!this.selected}>Без worktree — убрать связь</option>${(this.catalog?.items ?? []).map(item => html`<option value=${item.directory} ?selected=${this.selected === item.directory}>${item.branch ?? 'Без ветки'} · ${item.directory}</option>`)}</select></label>
    ${this.selected ? html`<p class="worktree-path"><code>${this.selected}</code></p>` : nothing}
    ${(this.row.worktreeRevision ?? 0) !== this.expectedRevision ? html`<tg-alert tone="warning" heading="Связь изменилась" message="Ваш выбор сохранён. Перечитайте текущую связь перед сохранением." action-label="Использовать текущую редакцию" @alertaction=${() => { this.expectedRevision = this.row.worktreeRevision ?? 0; this.remember(); }}></tg-alert>` : nothing}
    <button class="primary" @click=${this.save} ?disabled=${blocked || !this.catalog?.loaded || !!this.readError || this.expectedRevision !== (this.row.worktreeRevision ?? 0)}>Сохранить связь</button></section>`; }
  problemView(creation, blocked) { const problem = creation.problem; return html`<section class="monitor-decision" aria-label="Решение по созданию worktree"><h3>Как продолжить создание</h3><p>${problem.message}</p><p class="hint">Продолжение относится только к этой задаче и исходному RequestId. Ответ не устанавливает код и не выдаёт Git/ИИ права. Отказ после отправки не означает остановку уже выполняющейся операции владельца.</p><a href=${`/projects/${this.project}/settings#plugins`}>Плагины проекта</a>
    <div class="actions">${[['retry', 'Настройки исправлены — продолжить'], ['defer', 'Отложить'], ['cancel', 'Отказаться']].map(([optionId, text]) => html`<button ?disabled=${blocked || !problem.decisionId} @click=${() => this.send('reply', this.issuePath + '/creation/reply', { originalId: creation.requestId, decisionId: problem.decisionId, optionId })}>${text}</button>`)}</div>
    <p class="hint">${problem.decisionId ? `Обращение AInbox №${problem.decisionId} · ${problem.delivery}` : 'Обращение AInbox ещё не доставлено; локальное согласие не принято.'}</p>${problem.deliveryError ? html`<p class="hint">${problem.deliveryError}</p>` : nothing}${!problem.decisionId || problem.deliveryError ? html`<button ?disabled=${blocked} @click=${() => this.send('resume', this.issuePath + '/creation/resume', { originalId: creation.requestId })}>Повторить отправку обращения</button>` : nothing}</section>`; }
}
customElements.define('tg-jira-worktree', JiraWorktree);
