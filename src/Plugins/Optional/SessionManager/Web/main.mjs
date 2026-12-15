import { PluginWidget, html, nothing, icon } from '../../../UI/sdk.mjs';
import { css, unsafeCSS } from 'lit';
import { markdown } from '../../../UI/markdown.mjs';
import styles from './styles.scss';
import './create.mjs';

const states = { Running: 'Выполняется', Completed: 'Завершена', Failed: 'Ошибка', Interrupted: 'Остановлена', Idle: 'Ожидает', Unknown: 'Статус неизвестен', Missing: 'Не найдена', Unavailable: 'Недоступна' };
const roles = { user: 'Входное сообщение', assistant: 'Ассистент', synthetic: 'Синтетическое сообщение', system: 'Система', idle: 'Событие завершения', compaction: 'Сжатие контекста', shell: 'Shell', skill: 'Активация skill', 'agent-selected': 'Выбор агента', 'model-selected': 'Выбор модели', 'location-switched': 'Смена каталога' };
const date = value => value ? new Date(value).toLocaleString('ru-RU') : '';
class SessionManager extends PluginWidget {
  static properties = { ...PluginWidget.properties, items: { state: true }, nextOffset: { state: true }, listLoading: { state: true }, listError: { state: true }, query: { state: true },
    selected: { state: true }, transcript: { state: true }, nextCursor: { state: true }, messagesLoading: { state: true }, messagesError: { state: true }, observedAt: { state: true }, creationOpen: { state: true }, creationState: { state: true } };
  static styles = [PluginWidget.styles, css`${unsafeCSS(styles)}`];
  constructor() {
    super(); this.items = null; this.query = ''; this.listLoading = false; this.listError = ''; this.selected = null;
    this.transcript = null; this.messagesLoading = false; this.messagesError = ''; this.listTicket = 0; this.messageTicket = 0;
    this.nextOffset = null; this.nextCursor = null; this.cursors = new Set();
    this.creationOpen = false; this.creationState = ''; this.selectionRevision = 0; this.createRevision = 0;
  }
  // Read-only global page: intentionally does not use Git intent persistence/actions from PluginWidget.
  updated(changed) { if (changed.has('context') && this.context?.application && this.items === null && !this.listLoading) void this.loadList(); }
  disconnectedCallback() { this.listTicket++; this.messageTicket++; super.disconnectedCallback(); }
  api(path) { return '/api/plugins/session-manager/' + path; }
  async loadList(more = false) {
    if (this.listLoading) return;
    const ticket = ++this.listTicket, offset = more ? this.nextOffset : 0;
    if (offset === null) return;
    this.listLoading = true; this.listError = '';
    try {
      const page = await this.request(this.api('chats?limit=20&offset=' + offset));
      if (ticket !== this.listTicket || !this.isConnected) return;
      this.items = more ? [...new Map([...this.items, ...page.items].map(item => [item.chatId, item])).values()] : page.items;
      this.nextOffset = page.nextOffset; this.observedAt = page.observedAt;
      if (this.selected) this.selected = this.items.find(item => item.chatId === this.selected.chatId) ?? this.selected;
    } catch (error) { if (ticket === this.listTicket) this.listError = error.message; }
    finally { if (ticket === this.listTicket) this.listLoading = false; }
  }
  async select(item) {
    this.selectionRevision++;
    this.messageTicket++; this.selected = item; this.transcript = null; this.nextCursor = null; this.cursors = new Set(); this.messagesLoading = false; this.messagesError = '';
    if (!['Missing', 'Unavailable'].includes(item.state)) await this.loadMessages();
    await this.updateComplete; this.renderRoot.querySelector('.conversation h2')?.focus({ preventScroll: true });
  }
  back() { this.selectionRevision++; this.messageTicket++; this.selected = null; this.messagesLoading = false; this.transcript = null; this.messagesError = ''; }
  openCreation() { this.createRevision = this.selectionRevision; this.creationOpen = true; }
  async openCreated(event) {
    const { creation, explicit } = event.detail;
    if (!explicit && this.selectionRevision !== this.createRevision) return;
    this.listTicket++; this.listLoading = false;
    const item = { chatId: creation.chat.chatId, title: creation.title, directory: creation.directory, state: 'Unknown', model: creation.model, error: null };
    this.items = [...new Map([...(this.items ?? []), item].map(row => [row.chatId, row])).values()]; this.query = '';
    this.creationOpen = false; this.creationState = 'Completed';
    await this.select(item); await this.updateComplete; this.renderRoot.querySelector('.conversation')?.scrollIntoView({ block: 'start', behavior: 'instant' });
  }
  async loadMessages(more = false) {
    if (!this.selected || this.messagesLoading) return;
    const id = this.selected.chatId, ticket = ++this.messageTicket, cursor = more ? this.nextCursor : null;
    if (more && !cursor) return;
    this.messagesLoading = true; this.messagesError = '';
    try {
      const page = await this.request(this.api('chats/' + id + '/messages?limit=30' + (cursor ? '&cursor=' + encodeURIComponent(cursor) : '')));
      if (ticket !== this.messageTicket || this.selected?.chatId !== id || !this.isConnected) return;
      if (page.chatId !== id || !Array.isArray(page.messages)) throw new Error('Адрес ответа сессии не подтверждён. Повторите чтение.');
      if (!more) this.cursors = new Set();
      if (page.nextCursor && (page.nextCursor === cursor || this.cursors.has(page.nextCursor))) throw new Error('OpenCode повторил страницу истории. Обновите переписку.');
      if (cursor) this.cursors.add(cursor);
      this.transcript = more ? [...new Map([...this.transcript, ...page.messages].map(item => [item.id, item])).values()] : page.messages;
      this.nextCursor = page.nextCursor;
    } catch (error) {
      if (ticket === this.messageTicket) this.messagesError = error.status === 404 ? 'Сессия больше не найдена в OpenCode. Регистрация сохранена; обновите список.' : error.message;
    } finally { if (ticket === this.messageTicket) this.messagesLoading = false; }
  }
  loader(label) { return html`<span class="preloader" role="status" aria-label=${label}>${label}</span>`; }
  renderMessage(message) {
    const label = roles[message.type] ?? 'Событие · ' + (message.type ?? 'неизвестный тип');
    return html`<article class=${'message ' + (message.type === 'user' ? 'input-message' : '')}>
      <div class="message-meta"><strong>${label}</strong><time>${date(message.time?.created)}</time></div>
      ${typeof message.text === 'string' ? html`<div class="message-text">${message.text}</div>` : nothing}
      ${message.type === 'user' ? html`<p class="hint">Вход OpenCode: автором может быть человек или автоматический сценарий.</p>` : nothing}
      ${(message.content ?? []).map(part => part.type === 'text' ? markdown(part.text) : part.type === 'reasoning'
        ? html`<details><summary>Рассуждение ассистента</summary><div class="message-text">${part.text}</div></details>`
        : html`<details><summary>Инструмент · ${part.tool ?? part.type ?? 'данные'}</summary><pre>${JSON.stringify(part, null, 2)}</pre></details>`)}
      ${message.error ? html`<p class="error">${message.error.message ?? 'Ошибка выполнения'}</p>` : nothing}
      <details><summary>Исходные данные сообщения</summary><pre>${JSON.stringify(message, null, 2)}</pre></details>
    </article>`;
  }
  render() {
    const visible = (this.items ?? []).filter(item => [item.title, item.directory, item.chatId].some(value => value?.toLowerCase().includes(this.query.trim().toLowerCase())));
    return html`<header class="page-heading"><div><span class="eyebrow">TODOGRAPH · OPENCODE</span><p class="hint">Только чаты из реестра TodoGraph. Старые и ручные сессии автоматически не добавляются.</p></div><div class="actions">${this.creationState && !this.creationOpen ? html`<span class="hint">${this.creationState === 'Completed' ? 'Сессия создана' : 'Запрос создания сохранён'}</span>` : nothing}<button class="primary" @click=${this.openCreation}>${icon('add')} Новая сессия</button></div></header>
      ${this.creationOpen ? html`<tg-user-session-create @closecreation=${() => this.creationOpen = false} @usercreationstatus=${event => this.creationState = event.detail.state} @userchatcreated=${this.openCreated}></tg-user-session-create>` : nothing}
      <div class=${'workspace ' + (this.selected ? 'has-selection' : '')}>
        <section class="session-list" aria-label="Зарегистрированные сессии" aria-busy=${String(this.listLoading)}>
          <div class="toolbar"><h2>Список сессий</h2><button @click=${() => this.loadList()} ?disabled=${this.listLoading} aria-label="Обновить список">${icon('refresh')} Обновить</button></div>
          <label class="search">Поиск среди загруженных сессий<input type="search" .value=${this.query} @input=${event => this.query = event.target.value} placeholder="Название или каталог" /></label>
          ${this.listLoading ? this.loader('Загрузка сессий') : nothing}
          ${this.listError ? html`<div class="error" role="alert">${this.listError}<button @click=${() => this.loadList()} ?disabled=${this.listLoading}>Повторить чтение списка</button></div>` : nothing}
          ${this.items !== null ? html`<p class="hint snapshot">Загружено: ${this.items.length} · ${date(this.observedAt)}${this.listError ? ' · прежние данные' : ''}</p>
            ${visible.length ? html`<div class="rows">${visible.map(item => html`<button data-chat-id=${item.chatId} class=${'session-row ' + (this.selected?.chatId === item.chatId ? 'selected' : '')} aria-pressed=${String(this.selected?.chatId === item.chatId)} @click=${() => this.select(item)}>
              <span class="row-top"><span class=${'state ' + item.state}>${states[item.state] ?? 'Статус неизвестен'}</span><time>${date(item.updatedAt)}</time></span>
              <strong>${item.title || 'Сессия · ' + item.chatId.slice(0, 8)}</strong><span class="path">${item.directory ?? item.error}</span>${item.model ? html`<span class="model">${item.model}</span>` : nothing}
            </button>`)}</div>` : !this.listLoading ? html`<div class="empty"><h3>${this.items.length ? 'Нет совпадений' : 'Зарегистрированных сессий пока нет'}</h3><p>${this.items.length ? 'Измените поиск или загрузите следующую страницу.' : 'Создайте пустую пользовательскую сессию кнопкой «Новая сессия».'}</p>${this.query ? html`<button @click=${() => this.query = ''}>Сбросить поиск</button>` : nothing}</div>` : nothing}
            ${this.nextOffset !== null ? html`<button class="more" @click=${() => this.loadList(true)} ?disabled=${this.listLoading}>Загрузить ещё сессии</button>` : nothing}` : nothing}
        </section>
        <section class="conversation" aria-label="Переписка сессии" aria-busy=${String(this.messagesLoading)}>
          ${this.selected ? html`<div class="conversation-heading"><button class="back" @click=${this.back}>${icon('arrow_back')} К списку</button><div class="toolbar"><h2 tabindex="-1">${this.selected.title || 'Сессия · ' + this.selected.chatId.slice(0, 8)}</h2><button @click=${() => this.loadMessages()} ?disabled=${this.messagesLoading}>Обновить переписку</button></div><p class="path">${this.selected.directory ?? ''}</p>
            <div class="actions"><span class=${'state ' + this.selected.state}>${states[this.selected.state]}</span>${this.selected.model ? html`<span class="hint">${this.selected.model}</span>` : nothing}</div>
            <p class="hint">Снимок на момент чтения. Просмотр не меняет права и выполнение. Отправка сообщений и управление появятся отдельно.</p>
            <details><summary>Адрес сессии</summary><code>${this.selected.chatId}</code></details></div>
            ${this.selected.error ? html`<p class="error">${this.selected.error}</p>` : nothing}
            ${this.messagesLoading ? this.loader('Загрузка переписки') : nothing}
            ${this.messagesError ? html`<div class="error" role="alert">${this.messagesError}<button @click=${() => this.loadMessages()} ?disabled=${this.messagesLoading}>Повторить чтение переписки</button></div>` : nothing}
            ${this.transcript !== null ? this.transcript.length ? this.transcript.map(message => this.renderMessage(message)) : !this.messagesLoading ? html`<div class="empty"><h3>Сообщений пока нет</h3><p>OpenCode вернул пустую историю этой сессии.</p></div>` : nothing : nothing}
            ${this.nextCursor ? html`<button class="more" @click=${() => this.loadMessages(true)} ?disabled=${this.messagesLoading}>Загрузить следующие сообщения</button>` : nothing}`
          : html`<div class="welcome">${icon('forum')}<h2>Выберите сессию</h2><p>История сообщений, состояние и рабочий каталог — в одном месте.</p><p class="hint">Просмотр не запускает модель и не вмешивается в работу автоматических сценариев.</p></div>`}
        </section>
      </div>`;
  }
}
customElements.define('tg-session-manager', SessionManager);
