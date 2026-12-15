import { PluginWidget, html, nothing, icon, uiButton } from 'todograph:ui/sdk.mjs';
import { css, unsafeCSS } from 'lit';
import { repeat } from 'lit/directives/repeat.js';
import { markdown } from './markdown.mjs';
import styles from './external-chat.scss';

const sendStates = { Recorded: 'Запрос сохранён', Submitting: 'Доставка пока не подтверждена', Waiting: 'Нужно решение об отправке', Sent: 'Сообщение принято OpenCode', Deferred: 'Повтор отложен', Cancelled: 'Повтор отменён' };
const roles = { user: 'Входное сообщение', assistant: 'Ассистент OpenCode', synthetic: 'Синтетическое сообщение', system: 'Система', idle: 'Завершение хода', compaction: 'Сжатие контекста', shell: 'Команда', skill: 'Активация skill' };
const terminal = value => value && ['Sent', 'Deferred', 'Cancelled'].includes(value.state);
const date = value => value ? new Date(value).toLocaleString('ru-RU') : '';
const toolStates = { pending: 'Ожидает выполнения', running: 'Выполняется', completed: 'Завершено', error: 'Ошибка', cancelled: 'Отменено' };
function renderNativeTool(part) {
  const state = part.state ?? {}, failed = state.status === 'error' || state.metadata?.error === true;
  const target = [state.title, state.input?.filePath, state.input?.path, state.input?.command, state.input?.url, state.input?.pattern, state.input?.query].find(value => typeof value === 'string' && value.trim());
  const error = typeof state.error === 'string' ? state.error : state.error?.message;
  return html`<div class=${'tool-call' + (failed ? ' tool-failed' : '')}>
    <div class="tool">${icon(failed ? 'error' : state.status === 'running' ? 'pending' : 'construction')}
      <span class="tool-name">${part.name ?? part.tool ?? 'Инструмент'}</span>
      ${target ? html`<code class="tool-target">${target}</code>` : nothing}
      <span class="tool-state">${failed ? 'Ошибка' : toolStates[state.status] ?? state.status ?? 'Состояние не указано'}</span>
    </div>
    ${failed ? html`<div class="error" role="alert">${error || (state.content ?? []).filter(item => item.type === 'text').map(item => item.text).join('\n') || 'Инструмент сообщил об ошибке без подробностей.'}</div>` : nothing}
  </div>`;
}
export function renderNativeMessage(message) {
  return html`<article class=${'message ' + (message.type === 'assistant' ? 'assistant' : message.type === 'user' ? 'input' : 'event')} data-native-message-id=${message.id}>
    <div class="meta"><strong>${roles[message.type] ?? 'Событие OpenCode'}</strong><time>${date(message.time?.created)}</time></div>
    ${typeof message.text === 'string' ? markdown(message.text) : nothing}
    ${(message.content ?? []).filter(part => part.type === 'text').map(part => markdown(part.text))}
    ${(message.content ?? []).filter(part => part.type === 'tool').map(renderNativeTool)}
    ${message.files?.length ? html`<p class="hint">Вложения OpenCode: ${message.files.map(file => file.filename ?? file.name ?? file.mime ?? 'файл').join(', ')}</p>` : nothing}
    ${message.error ? html`<p class="error" role="alert">${message.error.message ?? 'Ошибка OpenCode'}</p>` : nothing}
    ${message.type !== 'user' && message.type !== 'assistant' && typeof message.text !== 'string' ? html`<p class="hint">${message.outcome ?? message.type}</p>` : nothing}
  </article>`;
}

class ExternalChat extends PluginWidget {
  static properties = { ...PluginWidget.properties, candidate: { state: true }, preview: { state: true }, link: { state: true }, editing: { state: true },
    transcript: { state: true }, nextCursor: { state: true }, reading: { state: true }, readError: { state: true }, updatedAt: { state: true },
    draft: { state: true }, receipt: { state: true }, permissions: { state: true }, permissionsError: { state: true }, permissionBusy: { state: true }, following: { state: true }, linkError: { state: true },
    initializing: { state: true }, connectionLoading: { state: true }, connectionError: { state: true }, connection: { state: true }, selectionWarning: { state: true } };
  static styles = [PluginWidget.styles, css`${unsafeCSS(styles)}`];
  constructor() {
    super(); this.pluginId = 'development-chat'; this.address = ''; this.generation = 0;
    this.candidate = ''; this.preview = null; this.link = null; this.linkId = ''; this.editing = true; this.transcript = null; this.nextCursor = null;
    this.reading = false; this.readError = ''; this.updatedAt = null; this.draft = ''; this.receipt = null; this.permissions = null;
    this.permissionsError = ''; this.permissionBusy = null; this.following = true;
    this.linkError = '';
    this.initializing = true; this.connectionError = ''; this.connection = null; this.selectionWarning = '';
  }
  get storage() { return this.context.storageKey + ':external'; }
  get identity() { return `${this.context.projectId}:${this.context.directory}:${this.storage}`; }
  get linkPath() { return this.url('external/links/' + this.linkId); }
  get unsettled() { return this.pending || this.receipt && !terminal(this.receipt); }
  connectedCallback() {
    super.connectedCallback(); this.timer = setInterval(() => { if (this.connection && this.linkId && !this.reading && !this.busy) void this.refresh(); }, 2500);
  }
  disconnectedCallback() { clearInterval(this.timer); this.abort?.abort(); this.generation++; super.disconnectedCallback(); }
  updated(changed) {
    if (changed.has('context') && this.address !== this.identity) {
      this.abort?.abort(); this.abort = new AbortController(); this.generation++; this.address = this.identity;
      this.link = null; this.preview = null; this.transcript = null; this.nextCursor = null; this.receipt = null; this.error = ''; this.readError = ''; this.permissionsError = '';
      this.permissions = null; this.permissionBusy = null; this.reading = false; this.busy = false; this.updatedAt = null; this.following = true;
      this.permissionsLoading = false; this.checking = false;
      this.linkLoading = false; this.linkError = '';
      this.initializing = true; this.connectionLoading = false; this.connection = null; this.connectionError = ''; this.selectionWarning = '';
      try {
        this.linkId = localStorage.getItem(this.storage + ':link') ?? '';
        this.candidate = localStorage.getItem(this.storage + ':candidate') ?? '';
        this.draft = localStorage.getItem(this.storage + ':draft:' + this.linkId) ?? '';
        this.pending = JSON.parse(localStorage.getItem(this.storage + ':pending:' + this.linkId) ?? 'null');
        if (this.linkId && !/^[0-9a-f-]{36}$/i.test(this.linkId) || this.pending && (!/^[0-9a-f-]{36}$/i.test(this.pending.requestId ?? '') || typeof this.pending.text !== 'string')) throw new Error('Invalid local state');
      } catch { this.pending = { invalid: true }; this.error = 'Локальная запись чата/отправки повреждена. Новая отправка заблокирована; восстановите исходный RequestId, не создавая замену.'; }
      this.editing = !this.linkId;
      void this.loadConnection();
    }
    if (changed.has('transcript') && this.following) void this.updateComplete.then(() => this.toLatest());
  }
  current(key, generation) { return this.isConnected && this.identity === key && this.generation === generation; }
  save(suffix, value) { localStorage.setItem(this.storage + suffix, value); }
  async loadConnection() {
    if (this.connectionLoading || !this.projectId || !this.directory) return;
    const key = this.identity, generation = this.generation; this.connectionLoading = true;
    try {
      const value = await this.request(this.url('external/connection?') + new URLSearchParams({ directory: this.directory }), { signal: this.abort.signal });
      if (!this.current(key, generation)) return;
      const wasLoaded = !!this.connection; this.connection = value; this.connectionError = ''; this.initializing = false;
      if (this.linkId && this.linkId !== value.linkId && this.unsettled) {
        this.selectionWarning = 'В настройках выбран другой чат. Сначала сверьте прежнюю отправку: она остаётся адресована исходной сессии. После сверки откроется сохранённый чат.';
        this.editing = false; void this.refresh(); return;
      }
      this.selectionWarning = '';
      if (this.linkId !== (value.linkId ?? '')) this.selectLink(value.linkId ?? '');
      if (!wasLoaded) this.editing = !value.linkId;
      if (this.linkId && !this.pending?.invalid) void this.refresh();
    } catch (error) { if (this.current(key, generation)) { this.connectionError = error.message; this.initializing = false; } }
    finally { if (this.identity === key) this.connectionLoading = false; }
  }
  selectLink(id, link = null) {
    const pending = JSON.parse(localStorage.getItem(this.storage + ':pending:' + id) ?? 'null');
    if (pending && (!/^[0-9a-f-]{36}$/i.test(pending.requestId ?? '') || typeof pending.text !== 'string')) throw new Error('Исходная запись отправки повреждена. Восстановите её, не создавая новый запрос.');
    const draft = localStorage.getItem(this.storage + ':draft:' + id) ?? '';
    this.save(':link', id); this.abort.abort(); this.abort = new AbortController(); this.generation++;
    this.linkId = id; this.link = link; this.transcript = null; this.receipt = null; this.pending = pending; this.draft = draft; this.nextCursor = null; this.following = true;
    this.reading = false; this.linkLoading = false; this.permissionsLoading = false; this.checking = false;
    this.permissions = null; this.permissionsError = ''; this.readError = ''; this.linkError = ''; this.updatedAt = null;
  }
  editCandidate(value) {
    this.candidate = value; this.preview = null;
    try { this.save(':candidate', value); this.error = ''; } catch { this.error = 'Не удаётся сохранить введённый ID. Разрешите локальное хранилище браузера.'; }
  }
  editDraft(value) {
    this.draft = value;
    try { this.save(':draft:' + this.linkId, value); } catch { this.error = 'Черновик не сохранён. Разрешите локальное хранилище перед отправкой.'; }
  }
  async inspect() {
    if (this.busy || !this.candidate.trim() || !this.directory) return;
    const key = this.identity, generation = this.generation, candidate = this.candidate.trim(); this.busy = true; this.error = '';
    try {
      const preview = await this.request(this.url('external/preview?') + new URLSearchParams({ directory: this.directory, sessionId: candidate }), { signal: this.abort.signal });
      if (this.current(key, generation) && candidate === this.candidate.trim()) this.preview = preview;
    } catch (error) { if (this.current(key, generation)) this.error = error.message; }
    finally { if (this.current(key, generation)) this.busy = false; }
  }
  async attach() {
    if (this.busy || !this.connection || this.connectionError || !this.preview || this.preview.sessionId !== this.candidate.trim() || this.unsettled) return;
    const key = this.identity, generation = this.generation; this.busy = true; this.error = '';
    try {
      const value = await this.request('external/links', { method: 'POST', body: JSON.stringify({ directory: this.directory, sessionId: this.preview.sessionId }) });
      if (!this.current(key, generation)) return;
      const selected = await this.request('external/connection', { method: 'POST', body: JSON.stringify({ directory: this.directory, linkId: value.linkId, expectedRevision: this.connection.revision }) });
      if (!this.current(key, generation)) return;
      this.connection = selected; this.selectLink(value.linkId, value); this.preview = null; this.editing = false; this.busy = false;
      void this.refresh();
    } catch (error) { if (this.current(key, generation)) this.error = error.message; }
    finally { if (this.current(key, generation)) this.busy = false; }
  }
  async refresh() {
    await Promise.allSettled([this.loadLink(), this.loadMessages(), this.loadPermissions(), this.pending && !this.pending.invalid ? this.checkSend() : Promise.resolve()]);
  }
  async loadLink() {
    if (!this.linkId || this.linkLoading) return;
    const key = this.identity, generation = this.generation, id = this.linkId; this.linkLoading = true;
    try {
      const link = await this.request(this.linkPath, { signal: this.abort.signal });
      if (this.current(key, generation) && id === this.linkId) { this.link = link; this.linkError = ''; }
    } catch (error) { if (this.current(key, generation) && id === this.linkId) this.linkError = error.message; }
    finally { if (this.current(key, generation)) this.linkLoading = false; }
  }
  async loadMessages(older = false) {
    if (!this.linkId || this.reading || older && !this.nextCursor) return;
    const key = this.identity, generation = this.generation, id = this.linkId, path = this.linkPath, old = this.transcript;
    const stream = this.renderRoot.querySelector('.transcript'), position = stream ? { top: stream.scrollTop, height: stream.scrollHeight } : null;
    this.reading = true; if (older) this.following = false;
    try {
      let page = await this.request(path + '/messages' + (older ? '?cursor=' + encodeURIComponent(this.nextCursor) : ''), { signal: this.abort.signal });
      const freshTime = page.observedAt, cursorSet = new Set(); let messages = page.messages;
      const oldest = old?.at(-1)?.id;
      // Keep an already-loaded history window on background refresh, even after many new turns.
      while (!older && oldest && page.nextCursor && !messages.some(item => item.id === oldest)) {
        if (cursorSet.has(page.nextCursor)) throw new Error('OpenCode повторил cursor истории. Повторите чтение.');
        cursorSet.add(page.nextCursor);
        page = await this.request(path + '/messages?cursor=' + encodeURIComponent(page.nextCursor), { signal: this.abort.signal }); messages.push(...page.messages);
      }
      if (!this.current(key, generation) || id !== this.linkId) return;
      this.transcript = [...new Map([...(older ? old ?? [] : []), ...messages].map(item => [item.id, item])).values()];
      this.nextCursor = page.nextCursor; this.updatedAt = freshTime; this.readError = '';
      if (older && position) { await this.updateComplete; if (stream) stream.scrollTop = position.top + stream.scrollHeight - position.height; }
    } catch (error) { if (this.current(key, generation) && id === this.linkId) this.readError = error.message; }
    finally { if (this.current(key, generation) && id === this.linkId) this.reading = false; }
  }
  async loadPermissions() {
    if (!this.linkId || this.permissionsLoading) return;
    const key = this.identity, generation = this.generation, id = this.linkId; this.permissionsLoading = true;
    try {
      const value = await this.request(this.linkPath + '/permissions', { signal: this.abort.signal });
      if (this.current(key, generation) && id === this.linkId) { this.permissions = value; this.permissionsError = ''; }
    } catch (error) { if (this.current(key, generation) && id === this.linkId) this.permissionsError = error.message; }
    finally { if (this.current(key, generation)) this.permissionsLoading = false; }
  }
  acceptReceipt(value, key, generation, id) {
    if (!this.current(key, generation) || this.linkId !== id || !value) return;
    if (value.linkId !== id || this.pending && value.requestId !== this.pending.requestId) throw new Error('Адрес квитанции отправки не подтверждён.');
    this.receipt = value;
    if (value.state === 'Sent') this.error = '';
    if (terminal(value)) {
      localStorage.removeItem(this.storage + ':pending:' + id); this.pending = null;
      if (value.state === 'Sent' && this.draft.trim() === value.text) this.editDraft('');
      if (this.selectionWarning) void this.loadConnection();
    }
  }
  async send() {
    if (this.busy || this.unsettled || this.selectionWarning || this.connectionError || !this.link || this.readError || !this.draft.trim() || this.draft.length > 8000) return;
    const key = this.identity, generation = this.generation, id = this.linkId, pending = { requestId: crypto.randomUUID(), text: this.draft.trim() };
    this.busy = true; this.error = '';
    try {
      this.save(':pending:' + id, JSON.stringify(pending)); this.pending = pending;
      const receipt = await this.request(this.linkPath + '/sends', { method: 'POST', body: JSON.stringify(pending) });
      this.acceptReceipt(receipt, key, generation, id);
      if (this.current(key, generation)) { this.following = true; void this.loadMessages(); }
    } catch (error) { if (this.current(key, generation)) this.error = error.message + ' Исходный RequestId сохранён; проверьте отправку, не создавая новую.'; }
    finally { if (this.current(key, generation)) this.busy = false; }
  }
  async checkSend() {
    if (!this.pending || this.pending.invalid || this.checking) return;
    const key = this.identity, generation = this.generation, id = this.linkId, requestId = this.pending.requestId; this.checking = true;
    try {
      const receipt = await this.request(this.linkPath + '/sends/' + requestId + '/check', { method: 'POST', signal: this.abort.signal });
      if (receipt) this.acceptReceipt(receipt, key, generation, id);
      else if (this.current(key, generation)) this.error = 'Сервер ещё не получил исходный запрос. Нажмите «Доставить сохранённый запрос» — используется прежний ID.';
    } catch (error) { if (this.current(key, generation)) this.error = error.message; }
    finally { if (this.current(key, generation)) this.checking = false; }
  }
  async deliverSaved() {
    if (this.busy || !this.pending || this.pending.invalid || this.receipt) return;
    const key = this.identity, generation = this.generation, id = this.linkId; this.busy = true;
    try { this.acceptReceipt(await this.request(this.linkPath + '/sends', { method: 'POST', body: JSON.stringify(this.pending) }), key, generation, id); }
    catch (error) { if (this.current(key, generation)) this.error = error.message; }
    finally { if (this.current(key, generation)) this.busy = false; }
  }
  async decide(option) {
    if (this.busy || !this.receipt?.decisionId || this.receipt.state !== 'Waiting') return;
    const key = this.identity, generation = this.generation, id = this.linkId; this.busy = true; this.error = '';
    try { this.acceptReceipt(await this.request(this.linkPath + '/sends/' + this.receipt.requestId + '/decision', { method: 'POST', body: JSON.stringify({ decisionId: this.receipt.decisionId, option }) }), key, generation, id); }
    catch (error) { if (this.current(key, generation)) this.error = error.message; }
    finally { if (this.current(key, generation)) this.busy = false; }
  }
  async replyPermission(request, decision) {
    if (this.permissionBusy) return;
    const key = this.identity, generation = this.generation; this.permissionBusy = request.id;
    try {
      await this.request(this.linkPath + '/permissions/' + request.id, { method: 'POST', body: JSON.stringify({ decision }) });
      if (this.current(key, generation)) await this.loadPermissions();
    } catch (error) { if (this.current(key, generation)) this.permissionsError = error.message; }
    finally { if (this.current(key, generation)) this.permissionBusy = null; }
  }
  focusComposer() { this.renderRoot.querySelector('textarea')?.focus(); }
  toLatest() { const stream = this.renderRoot.querySelector('.transcript'); if (stream) stream.scrollTop = stream.scrollHeight; }
  renderMessage(message) {
    return renderNativeMessage(message);
  }
  differentDirectories(session) { return !!session?.nativeDirectory && session.nativeDirectory !== session.directory; }
  directoryFacts(session) {
    const different = this.differentDirectories(session);
    return html`<dt>${icon('folder')}${different ? 'Открытый worktree' : 'Worktree'}</dt><dd data-directory="worktree">${session.directory}</dd>
      ${different ? html`<dt>${icon('terminal')}Каталог сессии OpenCode</dt><dd data-directory="session">${session.nativeDirectory}</dd>` : nothing}`;
  }
  openSettings() {
    if (!this.candidate) this.candidate = this.link?.session?.sessionId ?? '';
    this.preview = null; this.editing = true;
  }
  sessionFacts(session) {
    return html`<dl class="session-facts"><dt>${icon('chat')}Сессия</dt><dd><code>${session.sessionId}</code></dd>${this.directoryFacts(session)}<dt>${icon('smart_toy')}Модель</dt><dd>${session.model ?? 'Модель задана в OpenCode'}</dd></dl>`;
  }
  header(session) {
    return html`<header class="session-heading"><h2>${session?.title ?? 'Чат OpenCode'}</h2>
      <div class="actions"><slot name="header-actions"></slot>
        ${session?.state === 'Running' ? html`<span class="state" role="status">${icon('pending_actions')}Агент работает</span>` : session?.state === 'Archived' ? html`<span class="state">Архив</span>` : nothing}
        ${this.linkId && !this.editing ? uiButton({ label: 'Настройки', variant: 'outlined', color: 'gray', compact: true, disabled: this.busy || !!this.unsettled, onClick: () => this.openSettings() }) : nothing}
        ${this.updatedAt ? html`<time class="last-updated" datetime=${new Date(this.updatedAt).toISOString()} title=${'История обновлена: ' + date(this.updatedAt)} aria-label=${'История обновлена: ' + date(this.updatedAt)}>${new Date(this.updatedAt).toLocaleTimeString('ru-RU', { hour: '2-digit', minute: '2-digit' })}</time>` : nothing}
        ${this.linkId ? html`<button type="button" aria-label="Обновить чат OpenCode" title="Обновить чат OpenCode" ?disabled=${this.reading} @click=${() => this.refresh()}>${icon('refresh')}</button>` : nothing}
      </div></header>`;
  }
  render() {
    const session = this.link?.session, inputDisabled = this.busy || !!this.unsettled || !this.link || !!this.readError || !!this.connectionError || !!this.selectionWarning || this.editing;
    if (this.initializing) return html`${this.header(session)}<slot name="process"></slot><div class="connection-loading" aria-busy="true"><span class="preloader" role="status" aria-label="Читаем сохранённое подключение чата"></span></div>`;
    if (!this.connection) return html`${this.header(session)}<slot name="process"></slot><div class="external-content"><tg-alert tone="error" heading="Не удалось прочитать подключение" .message=${this.connectionError || 'Сохранённое подключение не подтверждено; новый чат не создаётся.'} action-label="Повторить чтение подключения" busy-label="Читаем подключение" .busy=${this.connectionLoading} @alertaction=${() => this.loadConnection()}></tg-alert></div>`;
    return html`<div class=${'external-content' + (this.editing ? ' connecting' : '')}>
      ${this.header(session)}
      <div class="context-area">
      <slot name="process"></slot>
      ${this.editing ? html`<form class="connect-form" aria-label="Подключение чата OpenCode" aria-busy=${this.busy} @submit=${event => { event.preventDefault(); void this.inspect(); }}>
        <div class="heading"><strong>${icon('link')}${this.linkId ? 'Настройки подключения' : 'Подключить существующий чат'}</strong>${this.linkId ? uiButton({ label: 'Вернуться к переписке', variant: 'outlined', color: 'gray', compact: true, onClick: () => this.editing = false }) : nothing}</div>
        ${session ? html`<section class="connection-details" aria-label="Текущее подключение"><strong>${session.title}</strong>${this.sessionFacts(session)}
          <p class="hint">Подключение не переносит сессию. Каталог сессии — её контекст в OpenCode, а не ограничение каталогов команд агента.</p>
          <p class="hint">Это тот же разговор OpenCode с прежними инструментами и разрешениями. Входные сообщения могут поступать из других клиентов или автоматизации.</p></section>` : nothing}
        <p class="hint">Вставьте session ID доступного чата OpenCode, в том числе созданного вне TodoGraph. Сессия может быть из main или другого worktree этого проекта. История, инструкции, модель и права останутся прежними.</p>
        <div class="connect-fields"><label>Session ID OpenCode<input autocomplete="off" spellcheck="false" maxlength="200" placeholder="ses_…" .value=${this.candidate} ?disabled=${this.busy} @input=${event => this.editCandidate(event.target.value)}></label>
          <button type="submit" ?disabled=${this.busy || !this.candidate.trim() || !this.directory}>${icon('search')}Проверить ID</button></div>
        ${this.busy ? html`<span class="preloader" role="status" aria-label="Проверка или подключение чата"></span>` : nothing}
        ${this.preview ? html`<div class="preview"><strong>${this.preview.title}</strong>${this.sessionFacts(this.preview)}
          ${this.differentDirectories(this.preview) ? html`<p class="hint">Подключение не переносит сессию. Каталог сессии — её контекст в OpenCode, а не ограничение каталогов команд агента.</p>` : nothing}
          <button type="button" class="primary" ?disabled=${this.busy || !!this.unsettled} @click=${() => this.attach()}>${icon('link')}Подключить этот чат</button><span class="hint">Подключение не отправляет сообщение и не запускает агента.</span></div>` : nothing}
      </form>` : nothing}
      ${this.error ? html`<tg-alert tone="error" heading="Действие не подтверждено" .message=${this.error} action-label="Перечитать подключение" @alertaction=${() => this.loadConnection()}></tg-alert>` : nothing}
      ${this.connectionError ? html`<tg-alert tone="error" heading="Подключение не подтверждено" .message=${this.connectionError} action-label="Повторить чтение подключения" @alertaction=${() => this.loadConnection()}></tg-alert>` : nothing}
      ${this.selectionWarning ? html`<tg-alert tone="warning" heading="Сначала сверьте прежнюю отправку" .message=${this.selectionWarning}></tg-alert>` : nothing}
      ${this.readError ? html`<tg-alert tone="error" heading="История не обновлена" .message=${this.readError} action-label="Повторить чтение истории" .busy=${this.reading} @alertaction=${() => this.loadMessages()}></tg-alert>` : nothing}
      ${this.linkError ? html`<tg-alert tone="error" heading="Сведения о сессии недоступны" .message=${this.linkError} action-label="Повторить чтение сессии" .busy=${this.linkLoading} @alertaction=${() => this.loadLink()}></tg-alert>` : nothing}
      ${this.receipt ? html`<section class=${'receipt ' + (this.receipt.state === 'Waiting' ? 'attention' : '')} role="status"><strong>${sendStates[this.receipt.state] ?? this.receipt.state}</strong>
        ${this.receipt.error ? html`<p>${this.receipt.error}</p>` : nothing}
        ${this.receipt.state === 'Waiting' ? html`<p>Предлагается проверить условия и повторить исходное сообщение с тем же ID. Это может запустить агента с прежними правами сессии. Отмена не отзывает доставленное сообщение и не останавливает агента.</p>
          <p>${this.receipt.decisionId ? `Обращение AInbox №${this.receipt.decisionId}` : 'Обращение ещё не доставлено. Восстановите AInbox и проверьте отправку.'}${this.receipt.decisionUndelivered ? ' Доставка/чтение обращения не подтверждены.' : ''}</p>
          <div class="actions"><button type="button" ?disabled=${this.busy || !this.receipt.decisionId || this.receipt.decisionUndelivered} @click=${() => this.decide('retry')}>Проверить и повторить</button><button type="button" ?disabled=${this.busy || !this.receipt.decisionId || this.receipt.decisionUndelivered} @click=${() => this.decide('defer')}>Отложить</button><button type="button" ?disabled=${this.busy || !this.receipt.decisionId || this.receipt.decisionUndelivered} @click=${() => this.decide('cancel')}>Отменить повтор</button></div>` : nothing}</section>` : nothing}
      ${this.pending && !this.pending.invalid ? html`<div class="actions"><button type="button" ?disabled=${this.busy} @click=${() => this.checkSend()}>Проверить исходную отправку</button>${!this.receipt ? html`<button type="button" ?disabled=${this.busy} @click=${() => this.deliverSaved()}>Доставить сохранённый запрос</button>` : nothing}</div>` : nothing}
      ${this.permissionsError ? html`<tg-alert tone="error" heading="Разрешения AInbox недоступны" .message=${this.permissionsError} action-label="Повторить чтение разрешений" @alertaction=${() => this.loadPermissions()}></tg-alert>` : nothing}
      ${(this.permissions ?? []).filter(request => ['pending', 'sending', 'unknown'].includes(request.state) || request.canReconcile).map(request => html`<section class="permission attention" aria-label="Запрос разрешения OpenCode"><strong>${icon('shield')}Разрешение · ${request.action}</strong><p>${request.reason ?? 'Агент ожидает адресного решения.'}</p><p class="path">${request.resources.join(', ')}</p><p class="hint">Только эта сессия; одно разрешение на указанные ресурсы. AInbox №${request.id} · ${request.state}</p>
        <p class="hint">Отказ отклонит все текущие запросы разрешений этой сессии и может прервать её шаг. Новый prompt автоматически не отправляется.</p>
        <div class="actions"><button type="button" ?disabled=${!!this.permissionBusy || request.state !== 'pending'} @click=${() => this.replyPermission(request, 'once')}>Разрешить один раз</button><button type="button" ?disabled=${!!this.permissionBusy || request.state !== 'pending'} @click=${() => this.replyPermission(request, 'reject')}>Отказать</button>${request.canReconcile ? html`<button type="button" ?disabled=${!!this.permissionBusy} @click=${() => this.replyPermission(request, 'reconcile')}>Сверить принятое решение</button>` : nothing}</div></section>`)}
      </div>
      <div class="transcript-wrap"><div class="transcript" role="log" aria-label="Переписка OpenCode" aria-busy=${this.reading && this.transcript === null} @scroll=${event => { const node = event.target; this.following = node.scrollHeight - node.scrollTop - node.clientHeight < 80; }}>
        ${this.reading && this.transcript === null ? html`<span class="preloader" role="status" aria-label="Загрузка истории OpenCode"></span>` : nothing}
        ${this.linkId && this.transcript?.length === 0 && !this.readError ? html`<p class="empty">В этом чате пока нет сообщений. Напишите первое сообщение ниже.</p>` : nothing}
        ${this.nextCursor ? html`<button type="button" ?disabled=${this.reading} @click=${() => this.loadMessages(true)}>Предыдущие сообщения OpenCode</button>` : nothing}
        ${repeat([...(this.transcript ?? [])].reverse(), item => item.id, item => this.renderMessage(item))}
        ${!this.linkId ? html`<div class="empty">${icon('forum')}<h3>Продолжите начатый разговор</h3><p>Проверьте session ID выше и подключите чат. Прежняя переписка TodoGraph сохранена отдельно.</p></div>` : nothing}
      </div>${!this.following ? html`<button type="button" class="latest" aria-label="К последним сообщениям OpenCode" @click=${() => { this.following = true; this.toLatest(); }}>${icon('south')}</button>` : nothing}</div>
      ${this.linkId ? html`<form class="composer" @submit=${event => { event.preventDefault(); void this.send(); }} @keydown=${event => { if ((event.ctrlKey || event.metaKey) && event.key === 'Enter') { event.preventDefault(); void this.send(); } }}>
        <label class="sr-only" for="external-message">Сообщение в OpenCode</label><textarea id="external-message" rows="2" maxlength="8000" placeholder="Сообщение в существующий чат OpenCode…" .value=${this.draft} ?disabled=${inputDisabled} @input=${event => this.editDraft(event.target.value)}></textarea>
        <div class="composer-footer"><span class="hint">${session?.model ?? 'Модель и права — из OpenCode'} · Ctrl+Enter</span><button type="submit" class="primary" ?disabled=${inputDisabled || !this.draft.trim()}>${this.busy ? html`<span class="preloader" role="status" aria-label="Отправка сообщения"></span>` : icon('send')}Отправить в OpenCode</button></div>
      </form>` : nothing}
    </div>`;
  }
}
customElements.define('tg-external-chat', ExternalChat);
