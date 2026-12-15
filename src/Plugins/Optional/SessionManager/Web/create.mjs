import { PluginWidget, html, nothing, icon } from '../../../UI/sdk.mjs';
import { css, unsafeCSS } from 'lit';
import { readAiModelPreference, saveAiModelPreference, availableAiModelPreference } from '../../../../ui/ai-model-preferences.ts';
import styles from './create.scss';
const storageKey = 'todograph:user-session-create:v1';
const guid = /^[a-f0-9]{8}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{12}$/i;
const purpose = 'plugin:session-manager:new-session';
class UserSessionCreate extends PluginWidget {
  static properties = { ...PluginWidget.properties, draft: { state: true }, projects: { state: true }, directories: { state: true }, models: { state: true },
    projectLoading: { state: true }, directoryLoading: { state: true }, modelLoading: { state: true }, projectError: { state: true }, directoryError: { state: true }, modelError: { state: true },
    intent: { state: true }, creation: { state: true }, invalid: { state: true } };
  static styles = [PluginWidget.styles, css`${unsafeCSS(styles)}`];
  constructor() {
    super(); this.draft = { title: '', projectId: '', directory: '', model: '', variant: '' }; this.projects = null; this.directories = null; this.models = null;
    this.projectLoading = false; this.directoryLoading = false; this.modelLoading = false; this.projectError = ''; this.directoryError = ''; this.modelError = '';
    this.intent = null; this.creation = null; this.invalid = false; this.ticket = 0; this.directoryTicket = 0; this.modelTicket = 0; this.receiptLoading = false;
    try {
      const saved = JSON.parse(localStorage.getItem(storageKey) ?? 'null');
      if (saved) {
        if (!saved.draft || typeof saved.draft.title !== 'string') throw new Error('Invalid stored draft');
        this.draft = { ...this.draft, ...saved.draft }; this.intent = saved.intent ?? null;
        if (this.intent && (!guid.test(this.intent.requestId) || !guid.test(this.intent.projectId) || typeof this.intent.model !== 'string')) throw new Error('Invalid stored intent');
      }
    } catch { this.invalid = true; this.error = 'Сохранённая запись повреждена. Новый запрос не отправляется; сначала проверьте исход в реестре сессий.'; }
  }
  connectedCallback() {
    super.connectedCallback(); void this.loadProjects();
    if (this.intent && !this.invalid) void this.readReceipt();
    this.timer = setInterval(() => { if (this.intent && !this.busy && !['Completed', 'Deferred', 'Cancelled'].includes(this.creation?.state)) void this.readReceipt(); }, 2500);
  }
  disconnectedCallback() { clearInterval(this.timer); this.ticket++; this.directoryTicket++; this.modelTicket++; super.disconnectedCallback(); }
  updated() { /* This is not a Git mutation widget. No inherited Git intent/replay machinery. */ }
  api(path) { return '/api/plugins/session-manager/' + path; }
  projectPath(path) { return this.api('projects/' + encodeURIComponent(this.intent?.projectId ?? this.draft.projectId) + '/' + path); }
  save() {
    try { localStorage.setItem(storageKey, JSON.stringify({ draft: this.draft, intent: this.intent })); return true; }
    catch { this.error = 'Не удалось сохранить черновик и RequestId в браузере. Действие не отправлено; разрешите локальное хранилище и повторите.'; return false; }
  }
  edit(name, value) { this.draft = { ...this.draft, [name]: value }; this.save(); }
  async loadProjects() {
    const ticket = ++this.ticket; this.projectLoading = true; this.projectError = '';
    try {
      const projects = await this.request(this.api('creation-projects'));
      if (ticket !== this.ticket || !this.isConnected) return;
      this.projects = projects;
      if (this.draft.projectId) void this.loadDirectories();
    } catch (error) { if (ticket === this.ticket) this.projectError = error.message; }
    finally { if (ticket === this.ticket) this.projectLoading = false; }
  }
  async chooseProject(value) {
    this.directoryTicket++; this.modelTicket++; this.directories = null; this.models = null; this.directoryError = ''; this.modelError = '';
    this.directoryLoading = false; this.modelLoading = false;
    this.draft = { ...this.draft, projectId: value, directory: '', model: '', variant: '' }; this.save();
    if (value) await this.loadDirectories();
  }
  async loadDirectories() {
    if (!this.draft.projectId) return;
    const project = this.draft.projectId, ticket = ++this.directoryTicket; this.directoryLoading = true; this.directoryError = '';
    try {
      const directories = await this.request(this.api('projects/' + encodeURIComponent(project) + '/creation-directories'));
      if (ticket !== this.directoryTicket || this.draft.projectId !== project || !this.isConnected) return;
      this.directories = directories;
      if (this.draft.directory && directories.some(item => item.directory === this.draft.directory)) void this.loadModels();
      else if (this.draft.directory) this.directoryError = 'Сохранённая рабочая копия больше не найдена. Выберите доступную; запрос автоматически не меняется.';
    } catch (error) { if (ticket === this.directoryTicket) this.directoryError = error.message; }
    finally { if (ticket === this.directoryTicket) this.directoryLoading = false; }
  }
  chooseDirectory(value) {
    this.modelTicket++; this.models = null; this.modelError = ''; this.modelLoading = false;
    this.draft = { ...this.draft, directory: value, model: '', variant: '' }; this.save();
    if (value) void this.loadModels();
  }
  async loadModels() {
    if (!this.draft.directory || !this.draft.projectId) return;
    const project = this.draft.projectId, directory = this.draft.directory, ticket = ++this.modelTicket; this.modelLoading = true; this.modelError = '';
    try {
      const models = await this.request(this.api('projects/' + encodeURIComponent(project) + '/creation-models?directory=' + encodeURIComponent(directory)));
      if (ticket !== this.modelTicket || this.draft.projectId !== project || this.draft.directory !== directory || !this.isConnected) return;
      this.models = models;
      if (!this.intent && !this.draft.model) {
        const saved = availableAiModelPreference(readAiModelPreference(purpose, project, directory), models);
        this.draft = { ...this.draft, model: saved.model, variant: saved.variant }; this.save();
      }
    } catch (error) { if (ticket === this.modelTicket) this.modelError = error.message; }
    finally { if (ticket === this.modelTicket) this.modelLoading = false; }
  }
  chooseModel(value) { this.draft = { ...this.draft, model: value, variant: '' }; this.savePreference(); }
  savePreference() { this.save(); saveAiModelPreference(purpose, this.draft.projectId, this.draft.directory, { model: this.draft.model, variant: this.draft.variant }); }
  get valid() {
    const model = this.models?.find(item => item.id === this.draft.model), project = this.projects?.find(item => item.id === this.draft.projectId);
    return !this.invalid && !this.intent && !this.busy && project?.available && this.draft.title.trim().length > 0 && this.draft.title.length <= 240 &&
      !this.directoryLoading && !this.directoryError && this.directories?.some(item => item.directory === this.draft.directory) && !this.modelLoading && !this.modelError &&
      model && (!this.draft.variant || model.variants.includes(this.draft.variant));
  }
  async submit(event) {
    event?.preventDefault(); if (!this.valid) return;
    this.intent = { requestId: crypto.randomUUID(), projectId: this.draft.projectId, title: this.draft.title.trim(), directory: this.draft.directory, model: this.draft.model, variant: this.draft.variant || null };
    if (!this.save()) { this.intent = null; return; }
    await this.sendOriginal();
  }
  async sendOriginal() {
    if (!this.intent || this.busy || this.invalid) return;
    if (!this.save()) return;
    this.busy = true; this.error = ''; this.publish('Pending');
    try { this.apply(await this.request(this.projectPath('creations'), { method: 'POST', body: JSON.stringify(this.intent) }), true); }
    catch (error) { this.error = error.message + ' Исходный RequestId сохранён; новый запрос не создаётся.'; }
    finally { this.busy = false; }
  }
  async readReceipt() {
    if (!this.intent || this.receiptLoading || this.invalid) return;
    this.receiptLoading = true;
    try { this.apply(await this.request(this.projectPath('creations/' + this.intent.requestId)), false); this.error = ''; }
    catch (error) { this.error = error.status === 404 ? 'Сервер ещё не подтвердил исходный запрос. Можно повторить только сохранённую отправку с тем же RequestId.' : error.message; }
    finally { this.receiptLoading = false; }
  }
  async control(option = null) {
    if (!this.intent || this.busy) return;
    this.busy = true; this.error = '';
    try { this.apply(await this.request(this.projectPath('creations/' + this.intent.requestId + (option ? '/decision' : '/check')), { method: 'POST', body: option ? JSON.stringify({ option, decisionId: this.creation?.decisionId }) : undefined }), option === 'retry'); }
    catch (error) { this.error = error.message; }
    finally { this.busy = false; }
  }
  apply(value, automatic) {
    if (!this.isConnected || value.requestId !== this.intent?.requestId || value.projectId !== this.intent?.projectId) return;
    if (['Completed', 'Deferred', 'Cancelled'].includes(this.creation?.state) && value.state !== this.creation.state) return;
    const address = value => (value ?? '').replaceAll('\\', '/').replace(/\/+$/, '').toLowerCase();
    if (value.title !== this.intent.title || address(value.directory) !== address(this.intent.directory) || value.model !== this.intent.model || (value.variant || null) !== (this.intent.variant || null)) throw new Error('Сервер вернул другой ввод для RequestId. Исходная запись сохранена; проверьте адрес запроса.');
    this.creation = value; this.publish(value.state);
    if (value.state === 'Completed' && value.chat && automatic) this.openChat(false);
  }
  publish(state) { this.dispatchEvent(new CustomEvent('usercreationstatus', { bubbles: true, composed: true, detail: { state } })); }
  openChat(explicit = true) { if (this.creation?.chat) this.dispatchEvent(new CustomEvent('userchatcreated', { bubbles: true, composed: true, detail: { creation: this.creation, explicit } })); }
  another() {
    if (!['Completed', 'Deferred', 'Cancelled'].includes(this.creation?.state) || this.busy) return;
    this.intent = null; this.creation = null; this.error = ''; this.draft = { ...this.draft, title: '' }; this.save(); this.publish('Draft');
  }
  resetInvalid() {
    if (!this.invalid || !confirm('Исходный запрос и реестр сессий проверены вручную? Сохранить повреждённую запись отдельно и начать новый черновик? Это не отменяет серверную операцию и не удаляет сессию.')) return;
    try {
      const original = localStorage.getItem(storageKey); if (original) localStorage.setItem(storageKey + ':damaged:' + Date.now(), original);
      localStorage.removeItem(storageKey); this.draft = { title: '', projectId: '', directory: '', model: '', variant: '' }; this.intent = null; this.creation = null; this.invalid = false; this.error = '';
    } catch { this.error = 'Запись не сброшена: локальное хранилище недоступно.'; }
  }
  loader(name) { return html`<span class="preloader" role="status" aria-label=${name}>${name}</span>`; }
  render() {
    const frozen = !!this.intent || this.busy || this.invalid, model = this.models?.find(item => item.id === this.draft.model), project = this.projects?.find(item => item.id === this.draft.projectId);
    return html`<section class="card create-card" aria-label="Новая пользовательская сессия"><div class="toolbar"><h2>Новая сессия</h2><button type="button" @click=${() => this.dispatchEvent(new CustomEvent('closecreation', { bubbles: true, composed: true }))}>Свернуть</button></div>
      <p class="hint">Пустой чат с обычными правилами проекта/OpenCode. Права не расширяются; сообщение и запуск модели — отдельные действия.</p>
      ${this.error ? html`<p class="error" role="alert">${this.error}</p>` : nothing}
      ${this.invalid ? html`<p class="hint">Проверьте реестр и сохранённый исходный запрос; повреждённая запись не сбрасывается автоматически.</p><button @click=${this.resetInvalid}>Исход проверен — новый черновик</button>` : nothing}
      <form @submit=${this.submit}><div class="fields"><label>Название сессии<input name="title" maxlength="240" required .value=${this.draft.title} ?disabled=${frozen} @input=${event => this.edit('title', event.target.value)} placeholder="Например, исследование задачи" /></label>
        <div aria-busy=${String(this.projectLoading)}><label>Проект<select name="project" .value=${this.draft.projectId} ?disabled=${frozen || this.projectLoading} @change=${event => this.chooseProject(event.target.value)}><option value="">Выберите проект</option>${(this.projects ?? []).map(item => html`<option value=${item.id} ?selected=${item.id === this.draft.projectId} ?disabled=${!item.available}>${item.name}${item.available ? '' : ' · плагин недоступен'}</option>`)}</select></label>
          ${this.projectLoading ? this.loader('Загрузка проектов') : nothing}${this.projectError ? html`<p class="error">${this.projectError}</p><button type="button" @click=${this.loadProjects}>Повторить проекты</button>` : nothing}
          ${this.projects?.length === 0 && !this.projectLoading ? html`<p class="hint">Сначала добавьте проект в TodoGraph.</p><a href="/">Открыть проекты</a>` : nothing}
          ${project && !project.available ? html`<p class="error">${project.reason}</p><a href=${'/projects/' + project.id + '/settings'}>Настройки проекта</a>` : nothing}</div>
        <div aria-busy=${String(this.directoryLoading)}><label>Рабочая копия<select name="directory" .value=${this.draft.directory} ?disabled=${frozen || !this.draft.projectId || this.directoryLoading} @change=${event => this.chooseDirectory(event.target.value)}><option value="">Выберите worktree</option>${(this.directories ?? []).map(item => html`<option value=${item.directory} ?selected=${item.directory === this.draft.directory}>${item.branch ?? 'Без ветки'} · ${item.directory}</option>`)}</select></label>
          ${this.directoryLoading ? this.loader('Загрузка рабочих копий') : nothing}${this.directoryError ? html`<p class="error">${this.directoryError}</p><button type="button" @click=${this.loadDirectories}>Повторить рабочие копии</button>` : nothing}
          ${this.directories?.length === 0 && !this.directoryLoading ? html`<p class="hint">Нет доступных рабочих копий. Проверьте каталог проекта.</p>` : nothing}</div>
        <div aria-busy=${String(this.modelLoading)}><label>Модель<select name="model" .value=${this.draft.model} ?disabled=${frozen || !this.draft.directory || this.modelLoading} @change=${event => this.chooseModel(event.target.value)}><option value="">Выберите модель</option>${(this.models ?? []).map(item => html`<option value=${item.id} ?selected=${item.id === this.draft.model}>${item.name} · ${item.id}</option>`)}</select></label>
          ${this.modelLoading ? this.loader('Загрузка моделей') : nothing}${this.modelError ? html`<p class="error">${this.modelError}</p><button type="button" @click=${this.loadModels}>Повторить модели</button>` : nothing}
          ${this.models?.length === 0 && !this.modelLoading ? html`<p class="hint">Доступных chat-моделей нет. Настройте OpenCode и повторите чтение.</p><button type="button" @click=${this.loadModels}>Обновить модели</button>` : nothing}</div>
        <label>Режим модели<select name="variant" .value=${this.draft.variant} ?disabled=${frozen || !model} @change=${event => { this.edit('variant', event.target.value); this.savePreference(); }}><option value="">По умолчанию модели</option>${(model?.variants ?? []).map(value => html`<option value=${value} ?selected=${value === this.draft.variant}>${value}</option>`)}</select></label></div>
        ${!this.intent ? html`<button class="primary" type="submit" ?disabled=${!this.valid}>${icon('add')} Создать пустую сессию</button>` : nothing}</form>
      ${this.draft.directory ? html`<details class="selection-details"><summary>Полные параметры выбранной сессии</summary><dl><dt>Проект</dt><dd>${project?.name ?? this.draft.projectId}</dd><dt>Рабочая копия</dt><dd><code>${this.draft.directory}</code></dd><dt>Модель</dt><dd>${this.draft.model || 'Ещё не выбрана'}${this.draft.variant ? ' · ' + this.draft.variant : ''}</dd></dl></details>` : nothing}
      ${this.busy ? this.loader('Создание / проверка исходного запроса') : nothing}
      ${this.intent ? html`<div class="receipt" aria-busy=${String(this.busy)}><p class="hint">Запрос <code>${this.intent.requestId}</code>. Можно свернуть форму или открыть другой чат — сервер сохранит операцию.</p><a href=${'/projects/' + this.intent.projectId + '/settings'}>Проверить настройки проекта и доступность плагина</a>
        ${this.creation?.state === 'Completed' ? html`<p class="notice" role="status">Сессия создана. Модель не запускалась.</p><button type="button" @click=${() => this.openChat()}>Открыть созданную сессию</button><button type="button" @click=${this.another}>Создать ещё</button>`
          : ['Deferred', 'Cancelled'].includes(this.creation?.state) ? html`<p role="status">${this.creation.state === 'Deferred' ? 'Создание отложено.' : 'Повтор создания отменён.'} Возможная уже созданная сессия не удаляется.</p><button type="button" @click=${this.another}>Новый запрос</button>`
          : this.creation?.state === 'Waiting' ? html`<p class="error">${this.creation.error}</p><p class="hint">${this.creation.decisionUndelivered ? 'Обращение не доставлено в AInbox. Восстановите подключение и повторите доставку.' : 'Ожидается адресное решение через AInbox. Обращение №' + this.creation.decisionId}</p><div class="actions">
            ${this.creation.decisionId && !this.creation.decisionUndelivered ? html`<button type="button" @click=${() => this.control('retry')} ?disabled=${this.busy}>Повторить исходный запрос</button><button type="button" @click=${() => this.control('defer')} ?disabled=${this.busy}>Отложить</button><button type="button" @click=${() => this.control('cancel')} ?disabled=${this.busy}>Отменить повтор</button>` : html`<button type="button" @click=${() => this.control()} ?disabled=${this.busy}>Восстановить доставку обращения</button>`}</div>`
          : html`<p role="status">Исходный запрос сохранён; проверяется результат.</p><button type="button" @click=${this.sendOriginal} ?disabled=${this.busy}>Проверить / повторить сохранённую отправку</button>`}</div>` : nothing}
    </section>`;
  }
}
customElements.define('tg-user-session-create', UserSessionCreate);
