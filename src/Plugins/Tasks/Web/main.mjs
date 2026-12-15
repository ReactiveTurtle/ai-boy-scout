import { PluginWidget, html, nothing, icon, uiButton } from 'todograph:ui/sdk.mjs';
import { css, unsafeCSS } from 'lit';
import styles from './styles.scss';
import { invalidateJiraTags } from './jira-tag-invalidation.mjs';
import './source.mjs';
import './monitor.mjs';
import './status-settings.mjs';
import './jira-worktree-tags.mjs';

const date = value => value ? new Date(value).toLocaleString('ru-RU') : '';
class JiraBoard extends PluginWidget {
  static styles = [PluginWidget.styles, css`${unsafeCSS(styles)}`];
  static properties = { ...PluginWidget.properties, status: { state: true }, statusError: { state: true }, starting: { state: true }, migrationSource: { state: true },
    view: { state: true }, settingsSection: { state: true }, jira: { state: true }, loading: { state: true }, errors: { state: true }, messages: { state: true },
    baseDraft: { state: true }, tokenDraft: { state: true }, jiraDirty: { state: true }, jiraRevision: { state: true },
    pendingActions: { state: true }, actions: { state: true }, connection: { state: true }, checking: { state: true } };
  constructor() {
    super(); this.pluginId = 'tasks'; this.status = null; this.statusError = ''; this.starting = false; this.migrationSource = '';
    this.view = 'initial'; this.settingsSection = 'connection'; this.jira = null; this.loading = {}; this.errors = {}; this.messages = {};
    this.baseDraft = ''; this.tokenDraft = ''; this.jiraDirty = false; this.jiraRevision = 0;
    this.pendingActions = {}; this.actions = {}; this.connection = null; this.checking = false; this.epoch = 0;
  }
  get projectId() { return ''; }
  url(path) { return `/api/plugins/tasks/board/${path}`; }
  storage() { return 'todograph:tasks:board:v1'; }
  updated(changed) {
    if (changed.has('context') && this.context.application && !this.started) { this.started = true; void this.loadBoard(); }
    if (this.jiraDirty && (changed.has('baseDraft') || changed.has('tokenDraft'))) this.connection = null;
  }
  disconnectedCallback() { this.epoch++; this.started = false; clearTimeout(this.timer); this.tokenDraft = ''; super.disconnectedCallback(); }
  async loadBoard() {
    if (this.starting || !this.isConnected) return;
    this.starting = true; clearTimeout(this.timer);
    try {
      const status = await this.request(this.url('status')); if (!this.isConnected) return;
      this.status = status; this.statusError = '';
      if (status.ready) {
        if (!this.restored) { this.restorePending(); this.restored = true; }
        await this.loadArea('jira');
        for (const kind of ['jira', 'setup']) if (this.pendingActions[kind]) void this.reconcile(kind);
      } else if (!status.error && status.sources.length <= 1) this.timer = setTimeout(() => void this.loadBoard(), 3000);
    } catch (error) { this.statusError = error.message; }
    finally { this.starting = false; }
  }
  restorePending() {
    try {
      let saved = sessionStorage.getItem(this.storage() + ':pending');
      if (!saved && this.status.legacyProjectId && !sessionStorage.getItem(this.storage() + ':legacy-imported')) {
        const old = JSON.parse(sessionStorage.getItem('todograph:tasks:v1:' + this.status.legacyProjectId + ':pending') ?? '{}');
        const selected = Object.fromEntries(Object.entries(old).filter(([kind]) => ['jira', 'setup'].includes(kind)));
        if (Object.keys(selected).length) { saved = JSON.stringify(selected); sessionStorage.setItem(this.storage() + ':pending', saved); }
        sessionStorage.setItem(this.storage() + ':legacy-imported', 'true');
      }
      const pending = JSON.parse(saved ?? '{}');
      if (Object.entries(pending).some(([kind, value]) => !['jira', 'setup'].includes(kind) || !/^[0-9a-f-]{36}$/i.test(value.requestId ?? '') || !['jira', 'setup'].includes(value.kind))) throw new Error('Invalid intent');
      this.pendingActions = pending;
    } catch { this.errors = { ...this.errors, storage: 'Не удалось прочитать сохранённое действие. Настройки не отправлялись повторно.' }; this.pendingActions = { invalid: true }; }
  }
  async initialize() {
    if (this.busy || !this.migrationSource) return;
    this.busy = true;
    try {
      const key = this.storage() + ':migration';
      const pending = JSON.parse(sessionStorage.getItem(key) ?? 'null') ?? { requestId: crypto.randomUUID(), sourceProjectId: this.migrationSource };
      if (pending.sourceProjectId !== this.migrationSource) throw new Error('Есть неподтверждённый перенос другого подключения. Сначала проверьте состояние доски.');
      sessionStorage.setItem(key, JSON.stringify(pending));
      const status = await this.request(this.url('initialize'), { method: 'POST', body: JSON.stringify(pending) });
      if (!status.ready) throw new Error('Перенос пока не подтверждён.');
      sessionStorage.removeItem(key); await this.loadBoard();
    } catch (error) { this.statusError = error.message; }
    finally { this.busy = false; }
  }
  async loadArea(area) {
    if (area !== 'jira' || this.loading.jira) return;
    const epoch = this.epoch; this.loading = { ...this.loading, jira: true };
    try {
      const data = await this.request(this.url('jira')); if (!this.isConnected || epoch !== this.epoch) return;
      this.jira = data;
      if (!this.jiraDirty) { this.baseDraft = data.baseUrl; this.jiraRevision = data.revision; }
      if (this.view === 'initial') this.view = data.setupCompleted ? 'tasks' : 'jira';
      this.errors = { ...this.errors, jira: '' };
    } catch (error) { if (epoch === this.epoch) this.errors = { ...this.errors, jira: error.message }; }
    finally { if (epoch === this.epoch) this.loading = { ...this.loading, jira: false }; }
  }
  setView(view) {
    if (view === 'settings' && this.jira && !this.jira.setupCompleted) view = 'jira';
    if (view === this.view || view === 'source' && (!this.connection?.connected || this.jiraDirty)) return;
    if (!['jira', 'settings'].includes(view) && this.tokenDraft && !confirm('Несохранённый токен будет очищен. Перейти в другой раздел?')) return;
    if (!['jira', 'settings'].includes(view)) this.tokenDraft = '';
    this.view = view;
  }
  openSettings(section = 'connection') { this.settingsSection = section; this.setView('settings'); }
  async continueSetup() {
    if (this.actions.jira || this.checking || !this.jira || this.pendingActions.jira || this.pendingActions.invalid) return;
    if (this.jiraDirty) await this.saveJira();
    if (this.view !== 'jira' || this.jiraDirty || this.pendingActions.jira || this.errors.jira) return;
    await this.checkJira(); if (this.isConnected && this.view === 'jira' && this.connection?.connected) this.setView('source');
  }
  async saveJira() { await this.mutateSettings('jira', { expectedRevision: this.jiraRevision, baseUrl: this.baseDraft, token: this.tokenDraft || null }); }
  async finishSetup(event) {
    if (!event.detail.global || !this.jira || this.jiraDirty || event.detail.connectionRevision !== this.jira.revision) { this.errors = { ...this.errors, setup: 'Подключение изменилось. Проверьте источник повторно.' }; return; }
    await this.mutateSettings('setup', { expectedRevision: this.jira.revision, sourceUrl: event.detail.sourceUrl });
  }
  async mutateSettings(area, body) {
    if (this.actions[area] || this.pendingActions.invalid) return;
    this.actions = { ...this.actions, [area]: true };
    try {
      const digest = [...new Uint8Array(await crypto.subtle.digest('SHA-256', new TextEncoder().encode(JSON.stringify(body))))].map(byte => byte.toString(16).padStart(2, '0')).join('');
      if (!this.isConnected) return;
      const prior = this.pendingActions[area];
      if (prior && prior.digest !== digest) throw new Error('Прежнее сохранение пока не подтверждено. Восстановите тот же ввод перед повтором.');
      const pending = prior ?? { requestId: crypto.randomUUID(), kind: area, taskId: null, digest };
      this.pendingActions = { ...this.pendingActions, [area]: pending }; this.savePending(); this.errors = { ...this.errors, [area]: '' };
      try {
        const receipt = await this.request(this.url(area === 'setup' ? 'jira/setup' : 'jira'), { method: 'POST', body: JSON.stringify({ requestId: pending.requestId, ...body }) });
        await this.complete(area, pending, receipt, body);
      } catch (error) {
        if ([400, 403, 404, 409].includes(error.status)) { const copy = { ...this.pendingActions }; delete copy[area]; this.pendingActions = copy; this.savePending(); }
        throw error;
      }
    } catch (error) { this.errors = { ...this.errors, [area]: error.message }; }
    finally { this.actions = { ...this.actions, [area]: false }; }
  }
  savePending() { sessionStorage.setItem(this.storage() + ':pending', JSON.stringify(this.pendingActions)); }
  async complete(area, pending, receipt, submitted = null) {
    if (receipt.requestId !== pending.requestId || receipt.state !== 'Completed' || !Number.isInteger(receipt.settingsRevision)) throw new Error('Сохранение пока не подтверждено.');
    if (area === 'jira') invalidateJiraTags();
    const copy = { ...this.pendingActions }; delete copy[area]; this.pendingActions = copy; this.savePending();
    if (area === 'jira' && submitted && this.baseDraft === submitted.baseUrl && this.tokenDraft === (submitted.token ?? '')) { this.tokenDraft = ''; this.jiraDirty = false; }
    const first = !this.jira?.setupCompleted;
    this.messages = { ...this.messages, [area]: area === 'setup' ? 'Источник сохранён.' : 'Настройки сохранены.' }; this.connection = null;
    await this.loadArea('jira');
    if (area === 'setup' && first && this.jira?.setupCompleted && this.view === 'source') this.view = 'tasks';
  }
  async reconcile(area) {
    const pending = this.pendingActions[area]; if (!pending || this.actions[area]) return;
    this.actions = { ...this.actions, [area]: true };
    try { await this.complete(area, pending, await this.request(this.url(`receipts/${pending.requestId}`))); this.errors = { ...this.errors, [area]: '' }; }
    catch { this.errors = { ...this.errors, [area]: 'Результат сохранения пока не подтверждён. Ваш ввод сохранён; можно проверить ещё раз.' }; }
    finally { this.actions = { ...this.actions, [area]: false }; }
  }
  async checkJira() {
    if (this.checking || this.jiraDirty || this.pendingActions.jira) return;
    const revision = this.jira.revision, epoch = this.epoch; this.checking = true; this.connection = null;
    const current = () => this.isConnected && this.epoch === epoch && !this.jiraDirty && this.jira.revision === revision;
    try { const result = await this.request(this.url('jira/check'), { method: 'POST' }); if (current()) this.connection = result; }
    catch (error) { if (current()) this.connection = { connected: false, message: error.message }; }
    finally { if (epoch === this.epoch) this.checking = false; }
  }
  loader(label) { return html`<span class="preloader" role="status" aria-label=${label}>${label}</span>`; }
  feedback(area) { return html`${this.errors[area] ? html`<tg-alert tone="error" heading="Не удалось сохранить настройки" .message=${this.errors[area]}></tg-alert>` : nothing}${this.messages[area] ? html`<p class="notice" role="status">${icon('check_circle')}${this.messages[area]}</p>` : nothing}${this.pendingActions[area] ? uiButton({ label: 'Проверить сохранение', variant: 'outlined', color: 'gray', busy: !!this.actions[area], onClick: () => this.reconcile(area) }) : nothing}`; }
  jiraView() {
    const configured = !!this.jira?.setupCompleted;
    return html`<section class="jira-panel" aria-label="Подключение Jira"><div class="toolbar"><h2>${configured ? 'Подключение Jira' : 'Подключите Jira'}</h2>${uiButton({ label: 'Перечитать настройки', variant: 'outlined', color: 'gray', busy: !!this.loading.jira, onClick: () => this.loadArea('jira') })}</div>
      ${this.feedback('jira')}${this.jira ? html`<form @submit=${event => { event.preventDefault(); void (configured ? this.saveJira() : this.continueSetup()); }}>
        <label>Адрес Jira<input type="url" aria-label="JIRA_BASE_URL" required maxlength="2048" .value=${this.baseDraft} @input=${event => { this.baseDraft = event.target.value; this.jiraDirty = true; }} /></label>
        <label>Персональный токен<input type="password" aria-label="JIRA_TOKEN" autocomplete="new-password" maxlength="8192" .value=${this.tokenDraft} placeholder=${this.jira.tokenConfigured ? 'Уже задан — повторный ввод не нужен' : 'Введите персональный токен Jira'} @input=${event => { this.tokenDraft = event.target.value; this.jiraDirty = true; }} /></label>
        <p class="hint">${this.jira.tokenConfigured ? 'Оставьте токен пустым, чтобы сохранить прежний.' : 'Токен хранится защищённо и не передаётся в браузер.'}</p>
        ${this.jiraDirty && this.jira.revision !== this.jiraRevision ? html`<p>Настройки изменились в другой вкладке. Ваш ввод сохранён.</p>${uiButton({ label: 'Использовать текущую редакцию', variant: 'outlined', color: 'gray', onClick: () => this.jiraRevision = this.jira.revision })}` : nothing}
        <div class="actions"><button class="primary" ?disabled=${this.actions.jira || this.checking || !this.baseDraft.trim() || !this.tokenDraft.trim() && !this.jira.tokenConfigured || !!this.pendingActions.jira || this.pendingActions.invalid || configured && !this.jiraDirty}>${icon(configured ? 'save' : 'arrow_forward')}${this.actions.jira ? 'Сохраняем…' : this.checking ? 'Проверяем…' : configured ? 'Сохранить настройки' : 'Продолжить'}</button>${uiButton({ label: 'Проверить подключение', variant: 'outlined', color: 'gray', busy: this.checking, disabled: this.jiraDirty || !!this.pendingActions.jira || !this.jira.tokenConfigured, onClick: () => this.checkJira() })}</div>
      </form>` : this.loader('Загрузка подключения')}
      ${this.connection ? html`<div class=${this.connection.connected ? 'connection success' : 'connection warning'} role="status"><div><strong>${this.connection.connected ? 'Подключение подтверждено' : 'Не удалось подключиться'}</strong><p>${this.connection.message}</p>${this.connection.checkedAt ? html`<p class="hint">Проверено ${date(this.connection.checkedAt)}</p>` : nothing}</div></div>` : nothing}
    </section>`;
  }
  render() {
    const configured = !!this.jira?.setupCompleted;
    if (!this.status?.ready) return html`${this.statusError || this.status?.error ? html`<tg-alert tone="error" heading="Доска пока недоступна" .message=${this.statusError || this.status.error} action-label="Повторить" @alertaction=${this.loadBoard}></tg-alert>` : this.loader('Подготовка доски Jira')}${this.status?.sources?.length > 1 ? html`<section class="jira-panel"><h2>Перенесите прежнее подключение</h2><p>Найдены разные прежние подключения. Выберите одно; история остальных не удаляется.</p><label>Прежнее подключение Jira<select .value=${this.migrationSource} @change=${event => this.migrationSource = event.target.value}><option value="">Выберите подключение</option>${this.status.sources.map(source => html`<option value=${source.projectId}>${source.name} · ${source.tasks} задач</option>`)}</select></label>${uiButton({ label: 'Перенести в общую доску', busy: this.busy, disabled: !this.migrationSource, onClick: () => this.initialize() })}</section>` : nothing}`;
    return html`<nav class="view-nav page-tabs" aria-label="Разделы доски Jira"><button class=${this.view === 'tasks' ? 'active' : ''} aria-pressed=${String(this.view === 'tasks')} @click=${() => this.setView('tasks')}>${icon('view_kanban')}Задачи</button><button class=${this.view !== 'tasks' ? 'active' : ''} aria-pressed=${String(this.view !== 'tasks')} @click=${() => this.setView('settings')}>${icon('settings')}Настройки</button></nav>
      ${this.errors.storage ? html`<tg-alert tone="error" heading="Действие не восстановлено" .message=${this.errors.storage}></tg-alert>` : nothing}${this.feedback('setup')}
      <div class=${this.view === 'tasks' ? '' : 'settings-workspace'}>
        ${configured && this.view === 'settings' ? html`<nav class="view-nav settings-nav" aria-label="Разделы настроек">${[['connection', 'Подключение Jira', 'link'], ['source', 'Источник задач', 'filter_alt'], ['statuses', 'Статусы и цвета', 'palette']].map(([section, label, symbol]) => html`<button class=${this.settingsSection === section ? 'active' : ''} aria-pressed=${String(this.settingsSection === section)} @click=${() => this.settingsSection = section}>${icon(symbol)}${label}</button>`)}</nav>` : nothing}
        ${!configured && this.view !== 'tasks' ? html`<nav class="setup-steps" aria-label="Шаги настройки Jira"><button @click=${() => this.setView('jira')} aria-current=${this.view === 'jira' ? 'step' : nothing}>1 · Подключение Jira</button><button @click=${() => this.setView('source')} ?disabled=${!this.connection?.connected || this.jiraDirty} aria-current=${this.view === 'source' ? 'step' : nothing}>2 · Источник задач</button></nav>` : nothing}
        ${this.view === 'initial' ? html`${this.loader('Загрузка доски')}${this.errors.jira ? html`<tg-alert tone="error" heading="Подключение не прочитано" .message=${this.errors.jira} action-label="Повторить" @alertaction=${() => this.loadArea('jira')}></tg-alert>` : nothing}` : nothing}
        <tg-jira-monitor .global=${true} .legacyProject=${this.status.legacyProjectId ?? ''} ?hidden=${this.view !== 'tasks'} @monitor-settings=${() => this.openSettings('connection')} @monitor-status-settings=${() => this.openSettings('statuses')}></tg-jira-monitor>
        <div ?hidden=${this.view !== 'jira' && !(this.view === 'settings' && this.settingsSection === 'connection')}>${this.jiraView()}</div>
        ${configured ? html`<tg-jira-status-settings .global=${true} .legacyProject=${this.status.legacyProjectId ?? ''} ?hidden=${this.view !== 'settings' || this.settingsSection !== 'statuses'}></tg-jira-status-settings>` : nothing}
        <tg-jira-source .global=${true} ?hidden=${this.view !== 'source' && !(this.view === 'settings' && this.settingsSection === 'source')} .connection=${this.jiraDirty ? null : this.jira} .configured=${configured} .saving=${!!this.actions.setup} @setup-save=${this.finishSetup} @setup-back=${() => this.setView('jira')}></tg-jira-source>
      </div>`;
  }
}
customElements.define('tg-tasks', JiraBoard);
