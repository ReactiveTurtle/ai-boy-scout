import { PluginWidget, html, nothing, icon } from 'todograph:ui/sdk.mjs';
import { css, unsafeCSS } from 'lit';
import styles from './styles.scss';

const date = value => new Date(value).toLocaleString('ru-RU');
class JiraSourcePreview extends PluginWidget {
  static styles = [PluginWidget.styles, css`${unsafeCSS(styles)}`];
  static properties = { ...PluginWidget.properties, project: { attribute: false }, global: { type: Boolean }, connection: { attribute: false },
    configured: { attribute: false }, saving: { attribute: false }, sourceUrl: { state: true }, filter: { state: true }, sprints: { state: true }, loading: { state: true }, errors: { state: true } };
  constructor() {
    super(); this.pluginId = 'tasks'; this.project = ''; this.connection = null; this.sourceUrl = '';
    this.filter = null; this.sprints = null; this.loading = {}; this.errors = {}; this.scope = ''; this.epoch = 0;
    this.controllers = new Map(); this.drafts = new Map();
    this.configured = false; this.saving = false;
  }
  get projectId() { return this.project; }
  url(path) { return this.global ? `/api/plugins/tasks/board/${path}` : super.url(path); }
  updated() {
    const scope = `${this.global ? 'board' : this.project}:${this.connection?.baseUrl ?? ''}:${this.connection?.revision ?? ''}`;
    if (scope === this.scope) return;
    this.cancel(); this.scope = scope; this.sourceUrl = this.drafts.get(this.project) ?? this.connection?.sourceUrl ?? '';
    this.filter = null; this.sprints = null; this.loading = {}; this.errors = {};
  }
  disconnectedCallback() { this.cancel(); super.disconnectedCallback(); }
  cancel() { this.epoch++; for (const controller of this.controllers.values()) controller.abort(); this.controllers.clear(); }
  edit(value) {
    this.cancel(); this.loading = {}; this.sourceUrl = value;
    // Memory only. Never persist an unvalidated URL (it may contain credentials/query secrets).
    if (this.drafts.has(this.project) || this.drafts.size < 32) this.drafts.set(this.project, value);
  }
  get currentFilter() { return this.filter && this.filter.sourceUrl === this.sourceUrl.trim() && this.filter.connectionRevision === this.connection?.revision; }
  get canSave() { return this.currentFilter && this.sprints?.sourceUrl === this.filter.sourceUrl && this.sprints.connectionRevision === this.connection?.revision && !this.loading.filter && !this.loading.sprints && !this.errors.filter && !this.errors.sprints; }
  async preview() {
    if (this.loading.filter || !this.connection || !this.sourceUrl.trim()) return;
    const result = await this.read('filter');
    if (result && this.currentFilter) await this.read('sprints');
  }
  async read(area, more = false) {
    if (this.loading[area] || !this.projectId && !this.global || !this.connection || area === 'sprints' && !this.currentFilter) return null;
    const project = this.projectId, epoch = this.epoch, scope = this.scope, source = this.sourceUrl.trim();
    const revision = this.connection.revision, startAt = more ? this.sprints?.nextStartAt : 0;
    if (more && startAt == null) return null;
    const controller = new AbortController(); this.controllers.set(area, controller);
    const current = () => this.isConnected && this.projectId === project && this.scope === scope && this.epoch === epoch;
    this.loading = { ...this.loading, [area]: true }; this.errors = { ...this.errors, [area]: '' };
    try {
      const suffix = area === 'sprints' ? `&startAt=${startAt}` : '';
      const data = await this.request(this.url(`jira/source/${area}?sourceUrl=${encodeURIComponent(source)}${suffix}`), { signal: controller.signal });
      if (!current()) return null;
      if (!this.global && data.projectId !== project || data.connectionRevision !== revision || this.connection.revision !== revision) throw new Error('Подключение Jira изменилось. Обновите его настройки и повторите чтение источника.');
      if (area === 'filter') {
        if (!data.name || typeof data.jql !== 'string' || !data.sourceUrl) throw new Error('Условие выбранного фильтра не подтверждено.');
        if (this.sprints?.sourceUrl !== data.sourceUrl) this.sprints = null;
        this.filter = data; this.sourceUrl = data.sourceUrl;
        if (this.drafts.has(project) || this.drafts.size < 32) this.drafts.set(project, data.sourceUrl);
      } else {
        if (!Array.isArray(data.items) || data.startAt !== startAt || data.sourceUrl !== this.filter.sourceUrl) throw new Error('Страница активных спринтов не подтверждена.');
        if (more && data.items.some(item => this.sprints.items.some(old => old.id === item.id))) throw new Error('Список спринтов изменился между страницами. Обновите область с первой страницы; прежние данные сохранены.');
        this.sprints = { ...data, items: more ? [...this.sprints.items, ...data.items] : data.items };
      }
      return data;
    } catch (error) {
      if (current() && error.name !== 'AbortError') this.errors = { ...this.errors, [area]: error.message };
      return null;
    } finally { if (current()) { this.loading = { ...this.loading, [area]: false }; this.controllers.delete(area); } }
  }
  loader(label) { return html`<span class="preloader" role="status" aria-label=${label}>${label}</span>`; }
  failure(area) { return this.errors[area] ? html`<p class="error" role="alert">${icon('warning')}${this.errors[area]}</p>` : nothing; }
  render() {
    return html`<section class="source-panel" aria-label="Источник спринта">
      <div class="toolbar"><h2>${icon('filter_alt')}${this.configured ? 'Источник задач' : 'Добавьте источник'}</h2><span class="badge">Jira — только чтение</span></div>
      <p class="hint">Вставьте ссылку на доску Jira с выбранным быстрым фильтром. Мы покажем его условие и активные спринты.</p>
      <form @submit=${event => { event.preventDefault(); void this.preview(); }}>
        <label>Ссылка на доску Jira с быстрым фильтром<input type="url" aria-label="Ссылка на доску Jira с быстрым фильтром" required maxlength="2048" autocomplete="off" ?disabled=${this.saving} .value=${this.sourceUrl} @input=${event => this.edit(event.target.value)} placeholder="https://jira.example.com/secure/RapidBoard.jspa?rapidView=58&quickFilter=3451" /></label>
        <div class="actions"><button class="primary" ?disabled=${this.saving || this.loading.filter || !this.sourceUrl.trim() || !this.connection}>${icon('manage_search')}${this.loading.filter ? 'Читаем фильтр…' : 'Проверить источник'}</button>${!this.configured ? html`<button type="button" @click=${() => this.dispatchEvent(new CustomEvent('setup-back', { bubbles: true, composed: true }))}>${icon('arrow_back')}К подключению</button>` : nothing}</div>
      </form>
      ${!this.connection ? html`<p class="warning">Для проверки источника сначала сохраните изменения подключения Jira или повторите чтение его настроек.</p>` : nothing}
      ${this.filter || this.sprints || this.loading.filter || this.errors.filter ? html`<div class="source-results">
        <section aria-label="Быстрый фильтр" aria-busy=${this.loading.filter && !this.filter ? 'true' : 'false'}><h3>Быстрый фильтр</h3>
          ${this.loading.filter && !this.filter ? this.loader('Чтение быстрого фильтра') : nothing}${this.failure('filter')}
          ${this.filter ? html`<p><strong>${this.filter.name}</strong> <span class="badge">Доска ${this.filter.boardId} · фильтр ${this.filter.quickFilterId}</span></p><pre class="source-jql">${this.filter.jql}</pre><p class="hint">Прочитан ${date(this.filter.observedAt)}</p><a href=${this.filter.sourceUrl} target="_blank" rel="noopener noreferrer">${icon('open_in_new')}Открыть источник в Jira</a>${!this.currentFilter ? html`<p class="warning">Ниже последний проверенный источник. Ссылка или подключение изменились — сначала проверьте новый источник.</p>` : nothing}` : !this.loading.filter && !this.errors.filter ? html`<p class="hint">Вставьте ссылку и проверьте источник. Условие фильтра пока не прочитано.</p>` : nothing}
          ${this.errors.filter ? html`<button @click=${() => this.preview()} ?disabled=${this.loading.filter || !this.connection || !this.sourceUrl.trim()}>Повторить чтение фильтра</button>` : nothing}
        </section>
        <section aria-label="Активные спринты" aria-busy=${this.loading.sprints && !this.sprints ? 'true' : 'false'}><div class="toolbar"><h3>Активные спринты</h3><button @click=${() => this.read('sprints')} ?disabled=${!this.currentFilter || this.loading.sprints}>${icon('refresh')}Обновить спринты</button></div>
          ${this.loading.sprints && !this.sprints ? this.loader('Чтение активных спринтов') : nothing}${this.failure('sprints')}
          ${this.sprints ? html`${this.sprints.items.length ? html`<ul class="sprint-list">${this.sprints.items.map(item => html`<li><strong>${item.name}</strong><span class="badge">Активен · ID ${item.id}</span></li>`)}</ul>` : html`<p>На доске нет активных спринтов.</p>`}<p class="hint">${this.sprints.items.length} спринтов · ${this.sprints.nextStartAt == null ? 'Все страницы прочитаны' : 'Показана часть списка'} · Порция прочитана ${date(this.sprints.observedAt)}</p>${this.sprints.nextStartAt != null ? html`<button @click=${() => this.read('sprints', true)} ?disabled=${this.loading.sprints || !this.currentFilter}>Загрузить ещё спринты</button>` : nothing}` : !this.loading.sprints && !this.errors.sprints ? html`<p class="hint">Список появится после успешного чтения выбранного фильтра. Если спринтов несколько, ни один не выбирается по догадке.</p>` : nothing}
        </section>
      </div>` : nothing}
      <div class="setup-finish"><button class="primary" ?disabled=${this.saving || !this.canSave} @click=${() => this.dispatchEvent(new CustomEvent('setup-save', { detail: { global: !!this.global, projectId: this.projectId, sourceUrl: this.filter.sourceUrl, connectionRevision: this.filter.connectionRevision }, bubbles: true, composed: true }))}>${icon('check')}${this.saving ? 'Сохраняем…' : this.configured ? 'Сохранить источник' : 'Завершить настройку'}</button><p class="hint">${this.canSave ? this.configured ? 'Будет сохранён проверенный источник доски.' : 'После завершения будут открываться задачи. Изменить подключение и источник можно во вкладке «Настройки».' : 'Сначала проверьте фильтр и активные спринты. Данные не сохраняются при ошибке проверки.'}</p></div>
      <p class="scope-note">Это предпросмотр: импорт задач и исследование пока не запускаются. Используется внутренний API Jira Server 8.20; условия выбранного фильтра не подменяются.</p>
    </section>`;
  }
}
customElements.define('tg-jira-source', JiraSourcePreview);
