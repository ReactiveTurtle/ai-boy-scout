import { PluginWidget, html, nothing, uiButton } from 'todograph:ui/sdk.mjs';
import { css, unsafeCSS } from 'lit';
import styles from './styles.scss';

const labels = { WaitingDecision: 'Нужно решение для поиска по MR', Ready: 'Чтение восстановлено', Deferred: 'Поиск по MR отложен', Canceled: 'Поиск по MR отменён', Blocked: 'Условия ещё не подтверждены' };
const stages = { links: 'ссылки выбранной задачи Jira', candidates: 'worktree для выбранного MR', verify: 'репозиторий выбранного worktree' };
class JiraMrRecovery extends PluginWidget {
  static styles = [PluginWidget.styles, css`${unsafeCSS(styles)}`];
  static properties = { ...PluginWidget.properties, project: { attribute: false }, projectName: { attribute: false }, row: { attribute: false }, target: { attribute: false }, reason: { attribute: false }, blocked: { type: Boolean },
    result: { state: true }, loaded: { state: true }, reading: { state: true }, readError: { state: true } };
  constructor() { super(); this.pluginId = 'tasks'; this.result = null; this.loaded = false; this.readError = ''; this.epoch = 0; this.resumed = new Set(); }
  get projectId() { return this.project; }
  get key() { return super.key + ':mr-recovery:' + this.row?.issue.id; }
  get path() { return `jira/issues/${encodeURIComponent(this.row.issue.id)}/mr-recovery`; }
  updated() {
    if (!this.project || !this.row) return;
    const scope = `${this.project}:${this.row.issue.id}`; if (scope === this.scope) return;
    this.stop(); this.scope = scope; this.result = null; this.loaded = false; this.readError = ''; this.error = ''; this.busy = false; this.resumed = new Set();
    try {
      this.pending = JSON.parse(sessionStorage.getItem(this.key) ?? 'null');
      if (this.pending && (!this.pending.path?.startsWith(this.url(this.path)) || !['start', 'command', 'reply'].includes(this.pending.kind) || !/^[0-9a-f-]{36}$/i.test(this.pending.body?.requestId ?? ''))) throw new Error('Invalid intent');
    } catch { this.pending = { invalid: true }; this.error = 'Исходный запрос не прочитан. Восстановите хранилище вкладки; новое обращение не отправлено.'; }
    void this.load();
  }
  stop() { this.epoch++; clearTimeout(this.timer); this.controller?.abort(); this.reading = false; }
  disconnectedCallback() { this.stop(); super.disconnectedCallback(); }
  retire(key, id) {
    const saved = JSON.parse(sessionStorage.getItem(key) ?? 'null');
    if (saved?.body?.requestId !== id) return;
    sessionStorage.removeItem(key); if (this.key === key) { this.pending = null; this.error = ''; }
  }
  adopt(result) {
    this.result = result.recovery; this.loaded = true; this.readError = '';
    const job = this.result;
    if (job?.state === 'Ready' && job.expectedRevision === (this.row.worktreeRevision ?? 0) && !this.resumed.has(job.requestId)) {
      this.resumed.add(job.requestId);
      this.dispatchEvent(new CustomEvent('mr-read-resume', { detail: { target: job.target, expectedRevision: job.expectedRevision }, bubbles: true, composed: true }));
    }
  }
  async load() {
    if (this.reading || !this.isConnected || !this.project || !this.row) return;
    clearTimeout(this.timer); this.reading = true; const epoch = this.epoch, key = this.key;
    this.controller = new AbortController(); const current = () => this.isConnected && this.epoch === epoch && this.key === key;
    try {
      const value = await this.request(this.url(this.path), { signal: this.controller.signal });
      if (!current()) return;
      if (!('recovery' in value) || value.recovery && (value.recovery.projectId !== this.project || value.recovery.issueId !== this.row.issue.id)) throw new Error('Адрес исходного обращения не подтверждён.');
      this.adopt(value);
      const pending = this.pending;
      if (pending && !pending.invalid) {
        if (pending.kind === 'start' && value.recovery?.expectedRevision === pending.body.expectedRevision && JSON.stringify(value.recovery.target) === JSON.stringify(pending.body.target)) this.retire(key, pending.body.requestId);
        else if (pending.kind === 'reply' && value.recovery?.requestId === pending.original && value.recovery.state !== 'WaitingDecision') this.retire(key, pending.body.requestId);
        else if (pending.kind !== 'start') {
          try { const receipt = await this.request(this.url('receipts/' + pending.body.requestId), { signal: this.controller.signal }); if (current() && receipt.requestId === pending.body.requestId && receipt.state === 'Completed') this.retire(key, pending.body.requestId); }
          catch (error) { if (error.status !== 404) throw error; }
        }
      }
    } catch (error) { if (current() && error.name !== 'AbortError') this.readError = error.message; }
    finally { if (current()) { this.reading = false; if (this.pending || this.result?.state === 'WaitingDecision') this.timer = setTimeout(() => void this.load(), 3000); } }
  }
  async send(kind, path, body, replay = false) {
    if (this.busy || this.blocked || this.pending?.invalid || this.pending && !replay) return;
    const intent = replay ? this.pending : { kind, path: this.url(path), original: this.result?.requestId, body: { ...body, requestId: crypto.randomUUID() } };
    const key = this.key, scope = this.scope; const current = () => this.isConnected && this.key === key && this.scope === scope;
    try { sessionStorage.setItem(key, JSON.stringify(intent)); } catch { this.error = 'RequestId не сохранился. Обращение/ответ не отправлены.'; return; }
    this.pending = intent; this.busy = true; this.error = '';
    try {
      const value = await this.request(intent.path, { method: 'POST', body: JSON.stringify(intent.body), signal: AbortSignal.timeout(20000) });
      if (!value.recovery || value.recovery.projectId !== this.project || value.recovery.issueId !== this.row.issue.id) throw new Error('Обращение не подтверждено.');
      this.retire(key, intent.body.requestId); if (current()) this.adopt(value);
    } catch (error) {
      if ([400, 403, 404, 409].includes(error.status)) this.retire(key, intent.body.requestId);
      if (current()) this.error = error.message + (this.pending ? ' Сохранён исходный RequestId. Проверьте состояние перед повтором.' : ' Перечитайте исходное обращение.');
    } finally { if (current()) { this.busy = false; void this.load(); } }
  }
  start() { return this.send('start', this.path, { expectedRevision: this.row.worktreeRevision ?? 0, target: this.target }); }
  command(action) { return this.send('command', `${this.path}/${this.result.requestId}/command`, { action }); }
  reply(optionId) { return this.send('reply', `${this.path}/${this.result.requestId}/reply`, { decisionId: this.result.problem.decisionId, optionId }); }
  render() {
    const pendingStart = this.pending?.kind === 'start', job = pendingStart ? null : this.result, waiting = job?.state === 'WaitingDecision' || pendingStart;
    const target = pendingStart ? this.pending.body.target : job?.target ?? this.target, reason = job?.problem?.message ?? this.reason;
    const blocked = this.busy || !!this.pending || this.blocked;
    const stale = job && job.expectedRevision !== (this.row?.worktreeRevision ?? 0);
    if (!target && !job && !this.pending && !this.readError) return nothing;
    return html`<section class=${waiting || this.target || job?.state === 'Blocked' ? 'monitor-decision' : 'mr-recovery-summary'} aria-label="Восстановление поиска по MR" aria-busy=${this.busy}>
      <h3>${labels[job?.state] ?? 'Как продолжить поиск по MR'}</h3>
      ${job?.message || reason ? html`<p>${job?.message ?? reason}</p>` : nothing}
      ${target ? html`<p>Проект: ${this.projectName ?? this.project} · Задача ${this.row.issue.key}: ${stages[target.stage]}.</p>${target.url ? html`<p class="worktree-path"><a href=${target.url} target="_blank" rel="noopener noreferrer">${target.url}</a></p>` : nothing}${target.directory ? html`<p class="worktree-path"><code>${target.directory}</code></p>` : nothing}` : nothing}
      ${waiting || this.target && !job ? html`<p class="hint">Предлагается восстановить подключение/доступ или явно включить совместимый источник в настройках выбранного проекта. Ответ «Продолжить» перепроверит только это чтение. Он не устанавливает и не включает код, не выдаёт права, не создаёт worktree и не меняет связь.</p><a href=${`/projects/${this.project}/settings#plugins`}>Плагины и настройки проекта</a>` : nothing}
      ${waiting ? html`<div class="actions">${[['retry', 'Подключение исправлено — продолжить'], ['defer', 'Отложить'], ['cancel', 'Отменить поиск по MR']].map(([id, label]) => uiButton({ label, variant: id === 'retry' ? 'fill' : 'outlined', color: id === 'retry' ? 'green' : 'gray', disabled: blocked || !job?.problem?.decisionId || job.replyPending, onClick: () => this.reply(id) }))}</div>
        ${job?.replyPending ? html`<p class="hint">Адресный ответ сохранён; подтверждаем его применение. Другое решение не отправляется.</p>` : nothing}
        <p class="hint">${job?.problem?.decisionId ? `Обращение AInbox №${job.problem.decisionId} · ${job.problem.delivery}` : 'Обращение ещё не доставлено. Восстановите AInbox; локальный ответ не принят.'}</p>
        ${job?.problem?.deliveryError ? html`<p class="hint">${job.problem.deliveryError}</p>` : nothing}
        ${job && (!job.problem?.decisionId || job.problem?.deliveryError) ? uiButton({ label: 'Повторить доставку обращения', variant: 'outlined', color: 'gray', disabled: blocked, onClick: () => this.command('publish') }) : nothing}` : nothing}
      ${!waiting && this.target && this.loaded ? uiButton({ label: 'Создать обращение для этого чтения', variant: 'outlined', color: 'gray', disabled: blocked, onClick: () => this.start() }) : nothing}
      ${['Deferred', 'Blocked'].includes(job?.state) ? uiButton({ label: 'Повторить исходное чтение', variant: 'outlined', color: 'gray', disabled: blocked || stale, onClick: () => this.command('resume') }) : nothing}
      ${stale ? html`<p class="hint">Связь задачи изменилась. Исходное чтение автоматически не возобновляется; начните новый поиск по текущей карточке.</p>` : nothing}
      ${this.error ? html`<tg-alert tone="warning" heading="Ответ не подтверждён" .message=${this.error}></tg-alert>` : nothing}
      ${this.readError ? html`<tg-alert tone="warning" heading="Обращение не прочитано" .message=${this.readError} action-label="Перечитать обращение" @alertaction=${() => this.load()}></tg-alert>` : nothing}
      ${this.pending && !this.pending.invalid ? html`<p class="hint">Исходный RequestId: <code>${this.pending.body.requestId}</code></p><div class="actions">${uiButton({ label: 'Проверить состояние обращения', variant: 'outlined', color: 'gray', disabled: this.busy, onClick: () => this.load() })}${uiButton({ label: 'Повторить исходный запрос обращения', variant: 'outlined', color: 'gray', disabled: this.busy, onClick: () => this.send('', '', {}, true) })}</div>` : nothing}
    </section>`;
  }
}
customElements.define('tg-jira-mr-recovery', JiraMrRecovery);
