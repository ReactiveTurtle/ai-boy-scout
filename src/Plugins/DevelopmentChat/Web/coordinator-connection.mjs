import { PluginWidget, html, nothing, icon } from '../../UI/sdk.mjs';
import { css, unsafeCSS } from 'lit';
import styles from './external-chat.scss';

const labels = { Preparing: 'Подтверждаем переход роли', Waiting: 'Нужно решение о подключении', Ready: 'Чат координатора подключён', Deferred: 'Подключение отложено', Cancelled: 'Подключение отменено' };
class CoordinatorConnection extends PluginWidget {
  static properties = { ...PluginWidget.properties, candidate: { state: true }, preview: { state: true }, operation: { state: true }, pending: { state: true }, legacy: { state: true }, legacyDraft: { state: true } };
  static styles = [PluginWidget.styles, css`${unsafeCSS(styles)}`, css`:host { display: block; flex: none; width: 100%; } .connect-form { box-sizing: border-box; padding: .8rem .9rem; max-width: 64rem; margin-inline: auto; }`];
  constructor() { super(); this.pluginId = 'development-chat'; this.candidate = ''; this.preview = null; this.operation = null; this.pending = null; this.generation = 0; }
  get identity() { return `${this.projectId}:${this.context.storageKey}`; }
  get storage() { return this.context.storageKey + ':coordinator-connect'; }
  connectedCallback() { super.connectedCallback(); this.timer = setInterval(() => { if (!this.busy && ['Waiting', 'Preparing'].includes(this.operation?.state)) void this.check(); }, 3000); }
  updated(changed) {
    if (changed.has('context')) {
      if (this.address !== this.identity) {
        this.address = this.identity; this.generation++; this.preview = null; this.error = ''; this.busy = false;
        this.candidate = ''; this.pending = null; this.legacyLink = null; this.legacy = null; this.legacyDraft = ''; this.operation = null;
        try {
          this.candidate = localStorage.getItem(this.storage + ':candidate') ?? localStorage.getItem(this.context.storageKey + ':external:candidate') ?? '';
          this.pending = JSON.parse(localStorage.getItem(this.storage + ':pending') ?? 'null');
          this.legacyLink = localStorage.getItem(this.context.storageKey + ':external:link');
          this.legacy = this.legacyLink ? JSON.parse(localStorage.getItem(this.context.storageKey + ':external:pending:' + this.legacyLink) ?? 'null') : null;
          this.legacyDraft = this.legacyLink ? localStorage.getItem(this.context.storageKey + ':external:draft:' + this.legacyLink) ?? '' : '';
        }
        catch { this.error = 'Локальная запись подключения повреждена. Сверьте серверное состояние; новая операция не создаётся.'; this.pending = { invalid: true }; }
      }
      this.operation = this.context.connection ?? null;
    }
  }
  disconnectedCallback() { clearInterval(this.timer); this.generation++; super.disconnectedCallback(); }
  current(generation) { return this.isConnected && this.generation === generation; }
  edit(value) { this.candidate = value; this.preview = null; try { localStorage.setItem(this.storage + ':candidate', value); } catch { this.error = 'Не удалось сохранить ID. Разрешите локальное хранилище.'; } }
  async inspect() {
    if (this.busy || !this.candidate.trim()) return;
    const generation = this.generation, candidate = this.candidate.trim(); this.busy = true; this.error = '';
    try { const preview = await this.request(this.url('external/preview?') + new URLSearchParams({ directory: this.directory, sessionId: candidate })); if (this.current(generation) && candidate === this.candidate.trim()) this.preview = preview; }
    catch (error) { if (this.current(generation)) this.error = error.message; }
    finally { if (this.current(generation)) this.busy = false; }
  }
  accept(value) {
    this.operation = value;
    this.dispatchEvent(new CustomEvent('coordinatorstatechanged', { detail: value, bubbles: true, composed: true }));
    if (value.state === 'Ready') {
      localStorage.removeItem(this.storage + ':pending'); this.pending = null;
      this.dispatchEvent(new CustomEvent('coordinatorconnected', { detail: value, bubbles: true, composed: true }));
    }
  }
  async attach() {
    if (this.busy || !this.preview || this.pending || this.operation) return;
    const generation = this.generation; this.busy = true; this.error = '';
    try {
      const request = { requestId: crypto.randomUUID(), ownerId: this.context.ownerId ?? null, directory: this.context.ownerId ? null : this.directory, sessionId: this.preview.sessionId, acceptCoordinatorRole: true };
      localStorage.setItem(this.storage + ':pending', JSON.stringify(request)); this.pending = request;
      const value = await this.request('coordinator/connection', { method: 'POST', body: JSON.stringify(request) });
      if (this.current(generation)) this.accept(value);
    } catch (error) { if (this.current(generation)) this.error = error.message + ' Исходный RequestId сохранён; проверьте подключение, не создавая новое.'; }
    finally { if (this.current(generation)) this.busy = false; }
  }
  async check(option = 'check') {
    if (this.busy || this.pending?.invalid) return;
    const operation = this.operation, pending = this.pending, generation = this.generation;
    if (!operation && !pending) return;
    this.busy = true; this.error = '';
    try {
      const query = new URLSearchParams(this.context.ownerId ? { ownerId: this.context.ownerId } : { directory: this.directory });
      const state = await this.request(this.url('dialog?') + query);
      let value = state.coordinator;
      if (!value && pending) value = await this.request('coordinator/connection', { method: 'POST', body: JSON.stringify(pending) }); // Exact original admission, never a fresh ID.
      if (value && (value.state !== 'Ready' || option === 'repair')) value = await this.request('coordinator/connection/check', { method: 'POST', body: JSON.stringify({ requestId: value.requestId, ownerId: value.ownerId, directory: null, option, decisionId: value.decisionId }) });
      if (this.current(generation) && value) this.accept(value);
    } catch (error) { if (this.current(generation)) this.error = error.message; }
    finally { if (this.current(generation)) this.busy = false; }
  }
  async checkLegacy(option = null) {
    if (this.busy || !this.legacy?.requestId || !this.legacyLink) return;
    const generation = this.generation; this.busy = true; this.error = '';
    try {
      const path = `external/links/${this.legacyLink}/sends/${this.legacy.requestId}`;
      const receipt = option
        ? await this.request(path + '/decision', { method: 'POST', body: JSON.stringify({ decisionId: this.legacy.decisionId, option }) })
        : await this.request(path + '/check', { method: 'POST' });
      if (!this.current(generation)) return;
      if (receipt && ['Sent', 'Deferred', 'Cancelled'].includes(receipt.state)) {
        localStorage.removeItem(this.context.storageKey + ':external:pending:' + this.legacyLink); this.legacy = null;
      } else if (receipt) this.legacy = receipt;
      else this.error = 'Прежняя отправка на сервере не найдена. Новый prompt здесь не отправляется; подключение повторно проверит отсутствие незавершённых отправок.';
    } catch (error) { if (this.current(generation)) this.error = error.message; }
    finally { if (this.current(generation)) this.busy = false; }
  }
  render() {
    const operation = this.operation;
    return html`<section class="connect-form" aria-label="Подключение чата координатора" aria-busy=${this.busy}>
      <div class="heading"><strong>${icon('hub')}Чат координатора</strong>${!['Waiting', 'Preparing'].includes(operation?.state) ? html`<button type="button" @click=${() => this.dispatchEvent(new CustomEvent('closeconnection', { bubbles: true, composed: true }))}>Закрыть подключение</button>` : nothing}</div>
      <p class="hint">Выбранный разговор станет чатом координатора. История сохранится и будет его контекстом; новые поручения выполняются через TodoGraph.</p>
      <p class="role-warning attention">${icon('warning')}<span>Прямые команды, доступ к файлам и другим инструментам в этой сессии будут запрещены, в том числе при открытии из OpenCode. Работу выполняют отдельные исполнители. Подключение само не отправляет сообщение и не запускает модель.</span></p>
      ${this.legacyDraft ? html`<section class="receipt" aria-label="Черновик прежнего режима"><label>Сохранённый черновик OpenCode<textarea readonly rows="2" .value=${this.legacyDraft}></textarea></label><p class="hint">Текст сохранён до обновления. Он не отправляется и не переносится в другой разговор автоматически; проверьте адресата.</p><button type="button" @click=${() => this.dispatchEvent(new CustomEvent('restorelegacydraft', { detail: this.legacyDraft, bubbles: true, composed: true }))}>Добавить в черновик координатора</button></section>` : nothing}
      ${this.legacy ? html`<section class="receipt attention" aria-label="Прежняя отправка OpenCode"><strong>Сохранена прежняя отправка OpenCode</strong><p>Перед переходом роли сверим её исход. Исходный ID и черновик сохранены; новая прямая отправка здесь не выполняется.</p><button type="button" ?disabled=${this.busy} @click=${() => this.checkLegacy()}>Сверить прежнюю отправку</button>${this.legacy.decisionId ? html`<p>Обращение AInbox №${this.legacy.decisionId}. ${this.legacy.error ?? ''}</p><div class="actions"><button type="button" ?disabled=${this.busy || this.legacy.decisionUndelivered} @click=${() => this.checkLegacy('defer')}>Отложить прежний повтор</button><button type="button" ?disabled=${this.busy || this.legacy.decisionUndelivered} @click=${() => this.checkLegacy('cancel')}>Отменить прежний повтор</button></div>` : nothing}</section>` : nothing}
      ${!operation ? html`<form class="connect-fields" @submit=${event => { event.preventDefault(); void this.inspect(); }}><label>Session ID OpenCode<input autocomplete="off" spellcheck="false" maxlength="200" placeholder="ses_…" .value=${this.candidate} ?disabled=${this.busy || !!this.pending} @input=${event => this.edit(event.target.value)}></label><button type="submit" ?disabled=${this.busy || !!this.pending || !this.candidate.trim()}>${icon('search')}Проверить ID</button></form>` : nothing}
      ${this.preview && !operation ? html`<div class="preview coordinator-preview"><strong>${this.preview.title}</strong>
        <dl class="session-facts">
          <dt>${icon('link')}<span>Сессия</span></dt><dd><code>${this.preview.sessionId}</code></dd>
          <dt>${icon('folder')}<span>Worktree</span></dt><dd class="path">${this.preview.directory}</dd>
          <dt>${icon('smart_toy')}<span>Модель</span></dt><dd>${this.preview.model ?? 'Модель задана в OpenCode'}</dd>
        </dl>
        <button type="button" class="primary adopt-coordinator" ?disabled=${this.busy || !!this.pending || this.preview.state !== 'Idle'} @click=${() => this.attach()}>${icon('hub')}Сделать чатом координатора</button>${this.preview.state !== 'Idle' ? html`<p class="hint">Завершите текущую работу или восстановите сессию из архива в OpenCode, затем повторите проверку ID.</p>` : nothing}</div>` : nothing}
      ${this.busy ? html`<span class="preloader" role="status" aria-label="Подключение координатора"></span>` : nothing}
      ${this.error ? html`<p class="error" role="alert">${this.error}</p>` : nothing}
      ${operation ? html`<div class=${'receipt ' + (operation.state === 'Waiting' ? 'attention' : '')} role="status"><strong>${labels[operation.state] ?? operation.state}</strong><code>${operation.sessionId}</code>${operation.error ? html`<p>${operation.error}</p>` : nothing}
        ${['Waiting', 'Deferred', 'Cancelled'].includes(operation.state) ? html`<p>Проверить ту же сессию и продолжить ограниченный переход роли, отложить или отменить дальнейшие попытки. Отмена не восстанавливает уже ограниченные права.</p><p>${operation.decisionId ? `Обращение AInbox №${operation.decisionId}` : 'Обращение не доставлено. Восстановите AInbox и проверьте исходное подключение.'}${operation.decisionUndelivered ? ' Доставка не подтверждена.' : ''}</p>` : nothing}
        ${operation.state === 'Waiting' ? html`<div class="actions">${[['retry', 'Проверить и продолжить'], ['defer', 'Отложить'], ['cancel', 'Отменить подключение']].map(([option, label]) => html`<button type="button" ?disabled=${this.busy || !operation.decisionId || operation.decisionUndelivered} @click=${() => this.check(option)}>${label}</button>`)}</div>` : nothing}</div>` : nothing}
      ${operation && ['Deferred', 'Cancelled'].includes(operation.state) ? html`<p class="hint">Прежний диалог TodoGraph доступен. Для возвращения к этому подключению нужно новое адресное решение.</p><button type="button" ?disabled=${this.busy || !operation.decisionId} @click=${() => this.check('resume')}>Вернуться к подключению</button>` : nothing}
      ${operation?.state === 'Ready' ? html`<button type="button" ?disabled=${this.busy} @click=${() => this.check('repair')}>Проверить роль координатора</button>` : nothing}
      ${this.pending || operation && operation.state !== 'Ready' ? html`<button type="button" ?disabled=${this.busy || this.pending?.invalid} @click=${() => this.check()}>Проверить исходное подключение</button>` : nothing}
    </section>`;
  }
}
customElements.define('tg-coordinator-connection', CoordinatorConnection);
