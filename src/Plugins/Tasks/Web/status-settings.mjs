import { PluginWidget, html, nothing, icon, uiButton } from 'todograph:ui/sdk.mjs';
import { css, unsafeCSS } from 'lit';
import { repeat } from 'lit/directives/repeat.js';
import { styleMap } from 'lit/directives/style-map.js';
import { rebaseStatuses, statusBadge, validStatusColor } from './statuses.mjs';
import { importBoardIntent } from './board-intents.mjs';
import styles from './styles.scss';

const input = rows => rows.map(({ id, color, terminal }) => ({ id, color, ...(typeof terminal === 'boolean' ? { terminal } : {}) }));
const plural = new Intl.PluralRules('ru');
const taskCount = count => `${count} ${{ one: 'задача', few: 'задачи', many: 'задач', other: 'задачи' }[plural.select(count)]}`;
class JiraStatusSettings extends PluginWidget {
  static styles = [PluginWidget.styles, css`${unsafeCSS(styles)}`];
  static properties = { ...PluginWidget.properties, project: { attribute: false }, global: { type: Boolean }, legacyProject: { attribute: false }, snapshot: { state: true }, draft: { state: true }, reading: { state: true },
    readError: { state: true }, dirty: { state: true }, expectedRevision: { state: true }, page: { state: true } };
  constructor() {
    super(); this.pluginId = 'tasks'; this.project = ''; this.scope = ''; this.snapshot = null; this.draft = []; this.reading = false;
    this.readError = ''; this.dirty = false; this.expectedRevision = 0; this.epoch = 0; this.page = 0;
  }
  get projectId() { return this.project; }
  get key() { return super.key + (this.global ? ':board' : ''); }
  url(path) { return this.global ? `/api/plugins/tasks/board/${path}` : super.url(path); }
  get draftKey() { return this.key + ':draft'; }
  get conflict() { return this.dirty && this.snapshot && this.expectedRevision !== this.snapshot.revision; }
  updated() {
    const scope = this.global ? 'board' : this.project;
    if (this.scope === scope) return;
    this.cancelRead(); this.scope = scope; this.snapshot = null; this.draft = []; this.dirty = false; this.reading = false; this.busy = false; this.page = 0; this.error = ''; this.notice = ''; this.readError = '';
    try {
      if (this.global && this.legacyProject) importBoardIntent(this.key, `todograph:plugin-intent:v1:tasks:tg-jira-status-settings:${this.legacyProject}:`, new Map([[`/api/plugins/tasks/projects/${this.legacyProject}/jira/statuses`, this.url('jira/statuses')]]));
      this.pending = JSON.parse(sessionStorage.getItem(this.key) ?? 'null');
      if (this.pending && (this.pending.path !== this.url('jira/statuses') || !/^[0-9a-f-]{36}$/i.test(this.pending.body?.requestId ?? '') || !Array.isArray(this.pending.body?.rules))) throw new Error('Invalid request');
      const saved = JSON.parse(sessionStorage.getItem(this.draftKey) ?? 'null');
      if (saved) {
        if (!Number.isInteger(saved.revision) || !Array.isArray(saved.rules) || saved.rules.length > 4096 || saved.rules.some(row => typeof row.id !== 'string' || !validStatusColor(row.color) || row.terminal !== undefined && typeof row.terminal !== 'boolean')) throw new Error('Invalid draft');
        this.draft = saved.rules; this.expectedRevision = saved.revision; this.dirty = true;
      }
    } catch { this.pending = { invalid: true }; this.error = 'Не удалось прочитать черновик или исходный RequestId. Восстановите хранилище вкладки; новый запрос не отправлен.'; }
    if (this.project || this.global) { void this.load(); if (this.pending && !this.pending.invalid) void this.reconcile(); }
  }
  cancelRead() { this.epoch++; this.controller?.abort(); }
  disconnectedCallback() { this.cancelRead(); super.disconnectedCallback(); }
  async load() {
    if ((!this.project && !this.global) || !this.isConnected || this.reading) return;
    const project = this.project, epoch = this.epoch;
    const current = () => this.isConnected && this.project === project && this.epoch === epoch;
    this.controller = new AbortController(); this.reading = true;
    try {
      const result = await this.request(this.url('jira/statuses'), { signal: this.controller.signal });
      if (!current()) return;
      if (!this.global && result.projectId !== project || !Array.isArray(result.items) || !Number.isInteger(result.revision)) throw new Error('Настройки статусов не подтверждены.');
      this.snapshot = result; this.readError = '';
      if (!this.dirty) { this.draft = result.items.map(row => ({ ...row })); this.expectedRevision = result.revision; }
      else { const names = new Map(result.items.map(row => [row.id, row])); this.draft = this.draft.map(row => ({ ...row, ...names.get(row.id), color: row.color, ...(typeof row.terminal === 'boolean' ? { terminal: row.terminal } : {}) })); }
    } catch (error) { if (current() && error.name !== 'AbortError') this.readError = error.message; }
    finally { if (current()) { this.reading = false; this.controller = null; } }
  }
  remember() {
    this.dirty = true; this.notice = '';
    try { sessionStorage.setItem(this.draftKey, JSON.stringify({ revision: this.expectedRevision, rules: input(this.draft) })); }
    catch { this.error = 'Черновик не сохранился. Не закрывайте вкладку до подтверждения сохранения.'; }
  }
  move(id, direction) {
    if (this.busy || this.pending) return;
    const index = this.draft.findIndex(row => row.id === id), target = index + direction;
    if (index < 0 || target < 0 || target >= this.draft.length) return;
    const copy = [...this.draft]; [copy[index], copy[target]] = [copy[target], copy[index]]; this.draft = copy; this.page = Math.floor(target / 50); this.remember();
  }
  color(id, value) {
    if (this.busy || this.pending || !validStatusColor(value)) return;
    this.draft = this.draft.map(row => row.id === id ? { ...row, color: value.toLowerCase() } : row); this.remember();
  }
  terminal(id, value) {
    if (this.busy || this.pending) return;
    this.draft = this.draft.map(row => row.id === id ? { ...row, terminal: value } : row); this.remember();
  }
  rebase() { if (this.snapshot && !this.busy && !this.pending) { this.draft = rebaseStatuses(this.draft, this.snapshot.items); this.expectedRevision = this.snapshot.revision; this.remember(); } }
  discard() {
    if (!this.snapshot || this.busy || this.pending) return;
    try { sessionStorage.removeItem(this.draftKey); } catch { this.error = 'Не удалось убрать сохранённый черновик. Ввод не сброшен; восстановите хранилище вкладки.'; return; }
    this.draft = this.snapshot.items.map(row => ({ ...row })); this.expectedRevision = this.snapshot.revision; this.dirty = false; this.error = ''; this.notice = '';
  }
  async save(replay = false) {
    if (this.busy || this.pending?.invalid || !replay && (this.pending || !this.dirty || this.conflict)) return;
    const pending = replay ? this.pending : { path: this.url('jira/statuses'), body: { requestId: crypto.randomUUID(), expectedRevision: this.expectedRevision, rules: input(this.draft) } };
    if (!pending) return;
    const key = this.key, project = this.project;
    const current = () => this.key === key && this.project === project && this.isConnected;
    try { sessionStorage.setItem(key, JSON.stringify(pending)); } catch { this.error = 'RequestId не сохранился. Настройки не отправлены.'; return; }
    this.cancelRead(); this.reading = false; this.pending = pending; this.busy = true; this.error = ''; this.notice = '';
    try { const receipt = await this.request(pending.path, { method: 'POST', body: JSON.stringify(pending.body) }); await this.complete(pending, receipt, key, current); }
    catch (error) {
      if ([400, 403, 404, 409].includes(error.status)) { sessionStorage.removeItem(key); if (current()) this.pending = null; }
      if (current()) { this.error = error.message + (this.pending ? ' Исход не подтверждён: проверьте исходную квитанцию, новый RequestId не создаётся.' : ''); await this.load(); }
    }
    finally { if (current()) this.busy = false; }
  }
  async complete(pending, receipt, key, current) {
    if (receipt.requestId !== pending.body.requestId || receipt.state !== 'Completed' || !Number.isInteger(receipt.statusRevision)) throw new Error('Квитанция настроек статусов не подтверждена.');
    sessionStorage.removeItem(key);
    const draftKey = key + ':draft'; let unchanged = false;
    try { const saved = JSON.parse(sessionStorage.getItem(draftKey) ?? 'null'); unchanged = !saved || JSON.stringify(saved.rules) === JSON.stringify(pending.body.rules); if (unchanged) sessionStorage.removeItem(draftKey); } catch { /* Do not discard an unreadable draft. */ }
    if (!current()) return;
    this.cancelRead(); this.reading = false;
    this.pending = null; if (unchanged) this.dirty = false; this.expectedRevision = receipt.statusRevision; this.notice = 'Настройки статусов сохранены.'; this.error = ''; await this.load();
  }
  async reconcile() {
    const pending = this.pending; if (!pending || pending.invalid || this.busy) return;
    const key = this.key; this.busy = true;
    const current = () => this.key === key && this.isConnected;
    try { const receipt = await this.request(this.url(`receipts/${pending.body.requestId}`)); await this.complete(pending, receipt, key, current); }
    catch (error) { if (current()) this.error = error.status === 404 ? 'Квитанция пока не найдена. Повторить можно только тот же исходный запрос.' : error.message; }
    finally { if (current()) this.busy = false; }
  }
  render() {
    const disabled = this.busy || !!this.pending, page = Math.min(this.page, Math.max(0, Math.ceil(this.draft.length / 50) - 1));
    return html`<section class="status-settings" aria-label="Порядок и цвета статусов" aria-busy=${this.reading && !this.snapshot ? 'true' : 'false'}>
      <div class="toolbar"><div><h2>${icon('palette')}Порядок и цвета статусов</h2><p class="hint">Статусы выше в этом списке показываются раньше в задачах. Впервые замеченные статусы автоматически добавляются в начало; уже известные сохраняют порядок и цвет.</p></div><button @click=${this.load} ?disabled=${this.reading || this.busy}>${icon('refresh')}Перечитать</button></div>
      <p class="status-terminal-explanation">Отметьте завершающие статусы: новые задачи с ними не загружаются, а сохранённые не обновляются автоматически. История и связи остаются. Прежние поиски не возобновляются сами; новый ручной поиск MR/ИИ и привязка доступны.</p>
      ${!this.snapshot && this.reading ? html`<span class="preloader" role="status" aria-label="Загрузка статусов">Загрузка статусов</span>` : nothing}
      ${this.readError ? html`<tg-alert tone="error" heading="Настройки статусов не прочитаны" .message=${this.readError + ' Черновик и последние данные не заменены пустым списком.'} action-label="Повторить чтение" .busy=${this.reading} @alertaction=${this.load}></tg-alert>` : nothing}
      ${this.error ? html`<tg-alert tone="error" heading="Настройки не сохранены" .message=${this.error}></tg-alert>` : nothing}
      ${this.notice ? html`<p class="notice" role="status">${icon('check_circle')}${this.notice}</p>` : nothing}
      ${this.conflict ? html`<tg-alert tone="warning" heading="Статусы или настройки изменились" message="Ваш черновик сохранён. Примените порядок, цвета и завершающие статусы к новой редакции: новые статусы будут добавлены перед ними." action-label="Применить мой черновик к новой редакции" .disabled=${disabled} @alertaction=${this.rebase}></tg-alert>` : nothing}
      ${this.pending && !this.pending.invalid ? html`<div class="pending"><p>Исходный запрос: <code>${this.pending.body.requestId}</code>.</p><div class="actions"><button @click=${this.reconcile} ?disabled=${this.busy}>Проверить квитанцию</button><button @click=${() => this.save(true)} ?disabled=${this.busy}>Повторить тот же запрос</button></div></div>` : nothing}
      ${this.snapshot ? this.draft.length ? html`<ol class="status-rules" start=${page * 50 + 1}>${repeat(this.draft.slice(page * 50, page * 50 + 50), row => row.id, (row, index) => html`<li data-status-id=${row.id}><div class="status-name"><span class="badge" style=${styleMap(statusBadge(row.color))}>${row.name ?? row.id}</span><span class="hint">${taskCount(row.count ?? 0)} · ID ${row.id}</span></div>
        <div class="status-edit-actions"><label class="status-terminal-choice"><input type="checkbox" aria-label=${`Завершающий статус ${row.name ?? row.id}`} .checked=${!!row.terminal} ?disabled=${disabled} @change=${event => this.terminal(row.id, event.target.checked)} />Завершающий</label><label>Цвет<input type="color" aria-label=${`Цвет статуса ${row.name ?? row.id}`} .value=${row.color} ?disabled=${disabled} @input=${event => this.color(row.id, event.target.value)} /></label><code>${row.color}</code>
          <button type="button" aria-label=${`Выше: ${row.name ?? row.id}`} ?disabled=${disabled || page * 50 + index === 0} @click=${() => this.move(row.id, -1)}>${icon('arrow_upward')}Выше</button><button type="button" aria-label=${`Ниже: ${row.name ?? row.id}`} ?disabled=${disabled || page * 50 + index === this.draft.length - 1} @click=${() => this.move(row.id, 1)}>${icon('arrow_downward')}Ниже</button></div></li>`)}</ol>
        ${this.draft.length > 50 ? html`<nav class="actions" aria-label="Страницы статусов"><button @click=${() => this.page = page - 1} ?disabled=${page === 0}>Предыдущие</button><span>Страница ${page + 1}</span><button @click=${() => this.page = page + 1} ?disabled=${(page + 1) * 50 >= this.draft.length}>Следующие</button></nav>` : nothing}
         <div class="actions">${uiButton({ label: 'Сохранить настройки статусов', icon: 'save', busy: this.busy, busyLabel: 'Сохраняем…', disabled: !!this.pending || !this.dirty || !!this.conflict, onClick: () => this.save() })}${uiButton({ label: 'Отменить изменения', variant: 'outlined', color: 'gray', disabled: disabled || !this.dirty, onClick: () => this.discard() })}</div>` : html`<p class="monitor-intro">Статусы появятся после первого чтения задач Jira. Наблюдение доступно во вкладке «Задачи».</p>` : nothing}
    </section>`;
  }
}
customElements.define('tg-jira-status-settings', JiraStatusSettings);
