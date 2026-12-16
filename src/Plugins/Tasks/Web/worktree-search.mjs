import { PluginWidget, html, nothing, icon, uiButton } from 'todograph:ui/sdk.mjs';
import 'todograph:ui/ai-profile.mjs';
import { css, unsafeCSS } from 'lit';
import styles from './styles.scss';

const terminal = new Set(['Completed', 'Failed', 'Canceled', 'Rejected']);
export const searchIsActive = job => !!job && !terminal.has(job.state);
const labels = { Queued: 'Поиск в очереди', Running: 'ИИ ищет совпадения', CancelRequested: 'Останавливаем поиск', WaitingDecision: 'Поиск ждёт решения', Deferred: 'Поиск отложен', Completed: 'Результат поиска', Failed: 'Поиск не выполнен', Canceled: 'Поиск отменён' };
export const searchStateLabel = job => job.state === 'Submitting' ? 'Подтверждаем запуск поиска…' : job.state === 'Unknown' ? 'Запуск поиска не подтверждён' : job.state === 'Rejected' ? 'Поиск не запущен' : labels[job.state] ?? 'Состояние поиска';
export function searchDecisionView(job, project, blocked, reply, publish) {
  const problem = job?.problem; if (!problem) return nothing;
  return html`<section class="monitor-decision" aria-label="Решение по поиску worktree"><h3>Как продолжить поиск</h3><p>${problem.message}</p><p class="hint">Продолжение относится только к исходному поиску с той же моделью. Оно не даёт доступа к файлам, не создаёт worktree, не меняет связь и не разрешает повторный prompt или другой чат.</p><a href=${`/projects/${project}/settings#plugins`}>Плагины и настройки проекта</a>
    <div class="actions">${[['retry', 'Условия исправлены — продолжить'], ['defer', 'Отложить'], ['cancel', 'Отменить поиск']].map(([id, label]) => uiButton({ label, variant: id === 'retry' ? 'fill' : 'outlined', color: id === 'retry' ? 'green' : 'gray', disabled: blocked || !problem.decisionId, onClick: () => reply(id) }))}</div>
    <p class="hint">${problem.decisionId ? `Обращение AInbox №${problem.decisionId} · ${problem.delivery}` : 'Обращение ещё не доставлено. Восстановите AInbox; локальный ответ не принят.'}</p>${problem.deliveryError ? html`<p class="hint">${problem.deliveryError}</p>` : nothing}
    ${!problem.decisionId || problem.deliveryError ? uiButton({ label: 'Повторить доставку обращения', variant: 'outlined', color: 'gray', disabled: blocked, onClick: publish }) : nothing}
  </section>`;
}
class WorktreeSearch extends PluginWidget {
  static styles = [PluginWidget.styles, css`${unsafeCSS(styles)}`];
  static properties = { ...PluginWidget.properties, project: { attribute: false }, row: { attribute: false }, terminal: { type: Boolean }, blocked: { type: Boolean }, background: { type: Boolean }, form: { type: Boolean },
    result: { state: true }, loaded: { state: true }, reading: { state: true }, readError: { state: true }, profile: { state: true } };
  constructor() { super(); this.pluginId = 'tasks'; this.project = ''; this.row = null; this.result = null; this.loaded = false; this.reading = false; this.readError = ''; this.profile = null; this.epoch = 0; this.form = true; }
  get projectId() { return this.project; }
  get key() { return super.key + ':search:' + (this.row?.issue.id ?? ''); }
  get path() { return `jira/issues/${encodeURIComponent(this.row?.issue.id ?? '')}/search`; }
  get active() { return searchIsActive(this.result); }
  updated(changed = new Map()) {
    const scope = this.project + ':' + this.row?.issue.id;
    if (!this.project || !this.row) return;
    if (this.scope === scope) { if (changed.has('background') && !this.background) void this.load(); return; }
    this.stop(); this.scope = scope; this.result = null; this.loaded = false; this.reading = false; this.profile = null; this.readError = ''; this.error = '';
    try {
      this.pending = JSON.parse(sessionStorage.getItem(this.key) ?? 'null');
      if (this.pending && (!this.pending.path?.startsWith(this.url(this.path)) || !['start', 'command', 'reply'].includes(this.pending.kind) || !/^[0-9a-f-]{36}$/i.test(this.pending.body?.requestId ?? ''))) throw new Error('Invalid intent');
    } catch { this.pending = { invalid: true }; this.error = 'Исходный запрос не прочитан. Восстановите хранилище вкладки; новый поиск не отправлен.'; }
    void this.load();
  }
  stop() { this.epoch++; clearTimeout(this.timer); this.controller?.abort(); }
  disconnectedCallback() { this.stop(); super.disconnectedCallback(); }
  progress(search, extra = {}) {
    this.dispatchEvent(new CustomEvent('worktree-search-state', { detail: { projectId: this.project, issueId: this.row.issue.id,
      busy: this.busy, ...(search !== undefined ? { search } : {}), ...extra }, bubbles: true, composed: true }));
  }
  clearPending(key, id, confirmed = true) {
    const stored = JSON.parse(sessionStorage.getItem(key) ?? 'null');
    // A late ACK from an unmounted form must not retire a newer intent in this tab.
    if (stored?.body?.requestId !== id) return;
    sessionStorage.removeItem(key);
    if (this.key === key && this.pending?.body?.requestId === id) { this.pending = null; if (confirmed) this.confirmedRequestId = id; this.error = ''; }
  }
  async load() {
    if (!this.project || !this.row || this.reading || !this.isConnected) return;
    if (this.background && !this.pending) return; // Normal background progress comes with the bounded board page.
    clearTimeout(this.timer); this.reading = true;
    const epoch = this.epoch, key = this.key, current = () => this.isConnected && this.epoch === epoch && this.key === key;
    const controller = new AbortController(); this.controller = controller;
    try {
      const pending = this.pending;
      if (pending && !pending.invalid) {
        const path = pending.kind === 'start' ? this.path + '/' + pending.body.requestId : 'receipts/' + pending.body.requestId;
        try {
          const receipt = await this.request(this.url(path), { signal: controller.signal });
          if (current() && (pending.kind === 'start' ? receipt.search?.requestId === pending.body.requestId : receipt.requestId === pending.body.requestId && receipt.state === 'Completed')) this.clearPending(key, pending.body.requestId);
        } catch (error) { if (error.status !== 404) throw error; }
      }
      const value = await this.request(this.url(this.path), { signal: controller.signal });
      if (!current()) return;
      if (!('search' in value) || value.search && (value.search.projectId !== this.project || value.search.issueId !== this.row.issue.id)) throw new Error('Исходный поиск не подтверждён.');
      this.result = value.search; this.loaded = true; this.readError = '';
      if ((!this.error || this.pending) && (this.pending?.kind !== 'start' || value.search?.requestId === this.pending.body.requestId)) this.progress(value.search);
    } catch (error) { if (current() && error.name !== 'AbortError') this.readError = error.message; }
    finally { if (current()) { this.reading = false; this.controller = null; if (this.pending || this.active && !this.background) this.timer = setTimeout(() => void this.load(), 3000); } }
  }
  async send(kind, path, body, replay = false) {
    if (this.busy || this.blocked || this.pending?.invalid || this.pending && !replay) return;
    this.stop(); this.reading = false;
    const intent = replay ? this.pending : { kind, path: this.url(path), body: { ...body, requestId: crypto.randomUUID() } };
    const key = this.key, epoch = this.epoch, project = this.project, issueId = this.row.issue.id;
    const current = () => this.isConnected && this.key === key && this.epoch === epoch;
    try { sessionStorage.setItem(key, JSON.stringify(intent)); } catch { this.error = 'RequestId не сохранился. Поиск/решение не отправлены.'; return; }
    this.pending = intent; this.busy = true; this.error = '';
    if (intent.kind === 'start') {
      this.progress({ requestId: intent.body.requestId, projectId: project, issueId, state: 'Submitting', candidateCount: 0, pending: true }, { background: true });
      // Reconcile the original ID even if the POST acknowledgement is delayed.
      // The form stays mounted in its closed dialog; navigation stops these reads,
      // never the independently persisted server operation.
      this.timer = setTimeout(() => void this.load(), 1000);
    } else this.progress(undefined);
    try {
      const value = await this.request(intent.path, { method: 'POST', body: JSON.stringify(intent.body), signal: AbortSignal.timeout(15000) });
      if (!value.search || value.search.projectId !== project || value.search.issueId !== issueId || intent.kind === 'start' && value.search.requestId !== intent.body.requestId) throw new Error('Операция поиска не подтверждена.');
      this.clearPending(key, intent.body.requestId); if (current()) { this.result = value.search; this.progress(value.search); }
    } catch (error) {
      // Start's validation/admission rejects precede enqueue. A known rejection is
      // not an unknown submission and must allow correcting the saved profile.
      if (intent.kind === 'start' && [400, 403, 404, 409].includes(error.status)) this.clearPending(key, intent.body.requestId, false);
      if (current() && this.confirmedRequestId !== intent.body.requestId) {
        this.error = error.message + (this.pending ? ' Проверьте исходное состояние; новый RequestId не создаётся.' : ' Исправьте условия и запустите поиск явно.');
        if (intent.kind === 'start') this.progress({ requestId: intent.body.requestId, projectId: project, issueId, state: this.pending ? 'Unknown' : 'Rejected', candidateCount: 0, pending: !!this.pending, message: this.error });
      }
    }
    finally { if (current()) { this.busy = false; this.progress(undefined); await this.load(); } }
  }
  start() {
    if (!this.profile?.ready || !this.loaded || this.active || this.pending || this.blocked) return;
    return this.send('start', this.path, { expectedRevision: this.row.worktreeRevision ?? 0, model: this.profile.model, variant: this.profile.variant });
  }
  command(action) { return this.send('command', `${this.path}/${this.result.requestId}/command`, { action }); }
  reply(optionId) { return this.send('reply', `${this.path}/${this.result.requestId}/reply`, { decisionId: this.result.problem.decisionId, optionId }); }
  commandOriginal(original, action) { return this.send('command', `${this.path}/${original}/command`, { action }); }
  replyOriginal(original, decisionId, optionId) { return this.send('reply', `${this.path}/${original}/reply`, { decisionId, optionId }); }
  render() {
    if (!this.row || !this.project) return nothing;
    const job = this.result, problem = job?.problem, blocked = this.busy || !!this.pending || this.blocked;
    const changed = job && job.expectedRevision !== (this.row.worktreeRevision ?? 0);
    return html`<section class="worktree-search" aria-label="ИИ-поиск существующего worktree" aria-busy=${!this.loaded && this.reading}>
      ${this.terminal ? html`<p class="hint">Завершающий статус: прежний поиск не возобновляется автоматически. Новый ручной запуск или явное продолжение доступны; после перезапуска приложения снова потребуется ваше действие.</p>` : nothing}
      ${this.form ? html`<p class="hint">ИИ сопоставит задачу с ветками и папками выбранного проекта. Без чтения файлов и коммитов, создания и автоматической привязки.</p>
        <tg-ai-profile .address=${{ projectId: this.project, pluginId: 'tasks', purpose: 'find-worktree' }} .disabled=${blocked || !!this.active}
          .pinned=${this.active ? { model: job.model, variant: job.variant ?? '' } : null} @profilechange=${event => this.profile = event.detail}></tg-ai-profile>` : nothing}
      ${!this.loaded && this.reading ? html`<span class="preloader" role="status" aria-label="Чтение сохранённого поиска"></span>` : nothing}
      ${this.readError ? html`<tg-alert tone="error" heading="Поиск не прочитан" .message=${this.readError} action-label="Перечитать" .busy=${this.reading} @alertaction=${this.load}></tg-alert>` : nothing}
      ${this.error ? html`<tg-alert tone="warning" heading="Действие поиска не подтверждено" .message=${this.error}></tg-alert>` : nothing}
      ${this.pending ? this.busy ? html`<p class="hint" role="status">Подтверждаем приём запроса. Доска доступна; поиск продолжится в фоне.</p>` : html`<p class="hint">Сохранён исходный запрос <code>${this.pending.body?.requestId ?? 'не прочитан'}</code>.</p>${!this.pending.invalid ? html`<div class="actions">${uiButton({ label: 'Проверить состояние', variant: 'outlined', color: 'gray', disabled: this.busy, onClick: () => this.load() })}${uiButton({ label: 'Повторить исходный запрос', disabled: this.busy, onClick: () => this.send('', '', {}, true) })}</div>` : nothing}` : nothing}
      ${this.form && !this.active ? html`<div class="actions">${uiButton({ label: this.terminal ? 'Найти кандидатов вручную' : 'Найти кандидатов', icon: 'search', disabled: blocked || !this.loaded || !this.profile?.ready || !!this.readError, onClick: () => this.start() })}</div>` : nothing}
      ${!this.form && this.loaded && !job && !this.readError ? html`<p class="hint">Сохранённого поиска пока нет. Начните новый поиск.</p>` : nothing}
      ${job && (!this.form || this.active) ? html`${job.state !== 'Completed' || !job.candidates.length ? html`<div class="search-state" role="status"><strong>${icon(job.state === 'Completed' ? 'check_circle' : job.state === 'WaitingDecision' || job.state === 'Failed' ? 'warning' : 'search')}${labels[job.state] ?? job.state}</strong>${job.message ? html`<p class="hint">${job.message}</p>` : nothing}</div>` : job.message && job.message !== 'Кандидаты найдены. Для привязки выберите worktree явно.' ? html`<p class="hint">${job.message}</p>` : nothing}
        ${['Queued', 'Running', 'CancelRequested'].includes(job.state) ? html`<div class="actions">${job.state === 'Running' ? html`<span class="preloader" role="status" aria-label="ИИ ищет worktree"></span>` : nothing}${uiButton({ label: 'Отменить поиск', variant: 'outlined', color: 'gray', disabled: blocked || job.state === 'CancelRequested', onClick: () => this.command('cancel') })}</div>` : nothing}
        ${job.state === 'Deferred' ? uiButton({ label: this.terminal ? 'Продолжить поиск вручную' : 'Продолжить исходный поиск', disabled: blocked, onClick: () => this.command('resume') }) : nothing}
        ${changed ? html`<tg-alert tone="warning" heading="Связь задачи изменилась" message="Результат относится к прежней редакции. Новая связь не перезаписывается; для неё начните новый поиск или выберите worktree вручную."></tg-alert>` : nothing}
        ${job.state === 'Completed' && job.candidates.length ? html`<ul class="search-candidates">${job.candidates.map(item => html`<li><div><strong>${item.branch ?? 'Без ветки'}</strong><p class="worktree-path"><code>${item.directory}</code></p><p>${item.reason}</p></div>${uiButton({ label: 'Привязать', icon: 'link', disabled: blocked || changed, onClick: () => this.dispatchEvent(new CustomEvent('candidate-link', { detail: { projectId: job.projectId, expectedRevision: job.expectedRevision, worktree: { pluginId: job.pluginId, directory: item.directory, branch: item.branch, projectId: job.projectId } }, bubbles: true, composed: true })) })}</li>`)}</ul><p class="hint">Каталог: ${job.catalogAt ? new Date(job.catalogAt).toLocaleString('ru-RU') : 'Время не подтверждено'} · Доступность проверим при привязке.</p>` : nothing}` : nothing}
      ${!this.form || this.active ? searchDecisionView(job, this.project, blocked, id => this.reply(id), () => this.command('publish')) : nothing}
    </section>`;
  }
}
customElements.define('tg-worktree-search', WorktreeSearch);
