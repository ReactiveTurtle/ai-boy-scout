import { PluginWidget, html, nothing, icon, uiButton } from 'todograph:ui/sdk.mjs';
import { css, unsafeCSS } from 'lit';
import styles from './styles.scss';
import './jira-mr-recovery.mjs';

const date = value => new Date(value).toLocaleString('ru-RU');
const states = { opened: 'Открыт', merged: 'Влит', closed: 'Закрыт', locked: 'Заблокирован' };
class JiraMrWorktree extends PluginWidget {
  static styles = [PluginWidget.styles, css`${unsafeCSS(styles)}`];
  static properties = { ...PluginWidget.properties, project: { attribute: false }, projectName: { attribute: false }, row: { attribute: false }, blocked: { type: Boolean },
    links: { state: true }, entries: { state: true }, reading: { state: true }, readError: { state: true }, recoveryTarget: { state: true }, recoveryReason: { state: true } };
  constructor() { super(); this.pluginId = 'tasks'; this.entries = new Map(); this.generation = 0; this.readError = ''; }
  get projectId() { return this.project; }
  get path() { return `jira/issues/${encodeURIComponent(this.row.issue.id)}`; }
  updated() {
    const scope = `${this.project}:${this.row?.issue.id}`;
    if (scope === this.scope || !this.project || !this.row) return;
    this.stop(); this.scope = scope; this.links = null; this.entries = new Map(); this.recoveryTarget = null; this.recoveryReason = ''; this.resumeTarget = null; void this.loadLinks();
  }
  stop() { this.generation++; this.controller?.abort(); this.reading = false; }
  disconnectedCallback() { this.stop(); super.disconnectedCallback(); }
  setEntry(url, entry) { this.entries = new Map(this.entries).set(url, entry); }
  needRecovery(target, error) {
    if ([400, 404, 429].includes(error.status)) return;
    this.recoveryTarget = target; this.recoveryReason = error.message;
  }
  resume(event) {
    if (event) this.resumeTarget = event.detail;
    const queued = this.resumeTarget;
    if (!queued || this.reading || queued.expectedRevision !== (this.row.worktreeRevision ?? 0)) return;
    this.resumeTarget = null; this.recoveryTarget = null; this.recoveryReason = '';
    if (queued.target.stage === 'links') void this.loadLinks();
    else if (queued.target.stage === 'verify') void this.verifyOnly(queued.target, queued.expectedRevision);
    else void this.find(queued.target.url);
  }
  async loadLinks() {
    if (this.reading) return;
    const generation = this.generation; this.controller = new AbortController(); this.reading = true; this.readError = '';
    try {
      const links = await this.request(this.url(this.path + '/mr-links'), { signal: this.controller.signal });
      if (generation !== this.generation || !this.isConnected) return;
      this.links = links;
      // Retain results only for remote links still confirmed by this read.
      this.entries = new Map([...this.entries].filter(([url]) => links.urls.includes(url)));
    } catch (error) { if (generation === this.generation && error.name !== 'AbortError') { this.readError = error.message; this.needRecovery({ stage: 'links' }, error); } }
    finally { if (generation === this.generation) { this.reading = false; this.resume(); } }
  }
  async find(url) {
    if (this.reading) return;
    const generation = this.generation, current = () => generation === this.generation && this.isConnected;
    this.controller = new AbortController(); const signal = this.controller.signal; this.reading = true;
    const previous = this.entries.get(url); this.setEntry(url, { ...previous, loading: true, error: '' });
    try {
      const mr = await this.request(this.url(this.path + '/mr-worktrees') + `?url=${encodeURIComponent(url)}`, { signal });
      if (!current()) return;
      let entry = { mr, loading: false, error: mr.error ?? '', choices: mr.items.map(item => {
        const old = previous?.choices?.find(choice => choice.item.directory === item.directory && choice.item.branch === item.branch);
        return old?.verified ? { ...old, item, refreshing: true } : { item, state: 'pending' };
      }) };
      this.setEntry(url, entry);
      if (mr.error) { this.needRecovery({ stage: 'candidates', url }, { message: mr.error }); return; }
      // One worktree at a time, publish each result immediately. Leaving the surface aborts reads.
      for (let i = 0; i < entry.choices.length; i++) {
        entry = { ...entry, choices: entry.choices.map((choice, index) => index === i ? { ...choice, state: choice.verified ? choice.state : 'reading' } : choice) };
        this.setEntry(url, entry);
        try {
          const verified = await this.request(this.url(this.path + '/mr-worktrees/verify') + `?url=${encodeURIComponent(url)}&directory=${encodeURIComponent(entry.choices[i].item.directory)}`, { signal });
          if (!current()) return;
          entry = { ...entry, choices: entry.choices.map((choice, index) => index === i ? { ...choice, state: verified.matches ? 'matched' : 'different', verified, refreshing: false, error: '' } : choice) };
        } catch (error) {
          if (!current() || error.name === 'AbortError') return;
          this.needRecovery({ stage: 'verify', url, directory: entry.choices[i].item.directory }, error);
          entry = { ...entry, choices: entry.choices.map((choice, index) => index === i ? { ...choice, state: 'error', refreshing: false, error: error.message } : choice) };
        }
        this.setEntry(url, entry);
      }
    } catch (error) { if (current() && error.name !== 'AbortError') { this.setEntry(url, { ...previous, loading: false, error: error.message }); this.needRecovery({ stage: 'candidates', url }, error); } }
    finally { if (current()) { this.reading = false; this.resume(); } }
  }
  async verifyOnly(target, expectedRevision) {
    if (this.reading) return;
    const { url, directory } = target, generation = this.generation;
    let entry = this.entries.get(url) ?? { loading: false, choices: [] };
    let index = entry.choices?.findIndex(choice => choice.item.directory === directory) ?? -1;
    if (index < 0) { index = (entry.choices ?? []).length; entry = { ...entry, choices: [...entry.choices ?? [], { item: { directory, branch: null }, state: 'reading' }] }; }
    this.setEntry(url, entry); this.reading = true; this.controller = new AbortController();
    try {
      const verified = await this.request(this.url(this.path + '/mr-worktrees/verify') + `?url=${encodeURIComponent(url)}&directory=${encodeURIComponent(directory)}`, { signal: this.controller.signal });
      if (generation !== this.generation || !this.isConnected) return;
      if (verified.expectedRevision !== expectedRevision) throw new Error('Связь изменилась во время восстановления. Начните новый поиск по текущей карточке.');
      entry = { ...entry, error: '', choices: entry.choices.map((choice, i) => i === index ? { ...choice, item: { ...choice.item, branch: verified.worktree?.branch ?? choice.item.branch }, state: verified.matches ? 'matched' : 'different', verified, refreshing: false, error: '' } : choice) };
      this.setEntry(url, entry);
    } catch (error) {
      if (generation === this.generation && error.name !== 'AbortError') {
        this.setEntry(url, { ...entry, error: error.message }); this.needRecovery(target, error);
      }
    } finally { if (generation === this.generation) { this.reading = false; this.resume(); } }
  }
  link(choice) {
    const result = choice.verified;
    if (this.blocked || !result?.matches || result.expectedRevision !== (this.row.worktreeRevision ?? 0)) return;
    this.dispatchEvent(new CustomEvent('candidate-link', { detail: { projectId: this.project, expectedRevision: result.expectedRevision, worktree: result.worktree }, bubbles: true, composed: true }));
  }
  choiceView(choice, unavailable) {
    const saved = this.row.worktree, verified = choice.verified;
    const same = saved?.projectId === this.project && saved?.directory === choice.item.directory && saved?.branch === choice.item.branch;
    const stale = verified && verified.expectedRevision !== (this.row.worktreeRevision ?? 0);
    return html`<li class="mr-worktree-choice"><div><strong>${choice.item.branch ?? 'Worktree'}</strong><p class="worktree-path"><code>${choice.item.directory}</code></p>
      <p class="hint" role="status">${choice.state === 'reading' ? html`<span class="preloader" role="status" aria-label="Проверка репозитория worktree"></span>Проверяем репозиторий` : choice.state === 'pending' ? 'Ожидает проверки репозитория' : choice.state === 'matched' ? html`${icon('check_circle')}Проверено по репозиторию и ветке` : choice.state === 'different' ? 'Другой репозиторий — не подходит' : html`${icon('warning')}${choice.error}`}</p>
      ${verified?.observedAt ? html`<p class="hint">Проверено: ${date(verified.observedAt)}</p>` : nothing}</div>
      ${choice.state === 'matched' ? same ? html`<span class="hint">Уже привязан</span>` : html`<div>${uiButton({ label: saved ? 'Заменить связь' : 'Привязать', icon: 'link', disabled: this.blocked || stale || unavailable || choice.refreshing, onClick: () => this.link(choice) })}${stale ? html`<p class="hint">Связь изменилась. Повторите поиск этого MR.</p>` : unavailable ? html`<p class="hint">Перед привязкой повторите неподтверждённое чтение.</p>` : nothing}</div>` : nothing}</li>`;
  }
  render() {
    return html`<section aria-label="MR задачи и подходящие worktree" aria-busy=${!this.links && this.reading}>
      <div class="toolbar"><p class="hint">Читаем ссылки только этой задачи. Связь меняется лишь по вашей кнопке.</p>${uiButton({ label: 'Перечитать ссылки MR', variant: 'outlined', color: 'gray', compact: true, disabled: this.reading, onClick: () => this.loadLinks() })}</div>
      ${!this.links && this.reading ? html`<span class="preloader" role="status" aria-label="Чтение ссылок Jira"></span>` : nothing}
      ${this.readError ? html`<tg-alert tone="warning" heading="Ссылки Jira не подтверждены" .message=${this.readError} action-label="Повторить чтение" .busy=${this.reading} @alertaction=${() => this.loadLinks()}></tg-alert>` : nothing}
      <tg-jira-mr-recovery .project=${this.project} .projectName=${this.projectName} .row=${this.row} .target=${this.recoveryTarget} .reason=${this.recoveryReason} .blocked=${this.blocked} @mr-read-resume=${event => this.resume(event)}></tg-jira-mr-recovery>
      ${this.links ? html`<p class="hint">Ссылки проверены: ${date(this.links.observedAt)}</p>${!this.links.urls.length ? html`<p>В обычных ссылках Jira не найдено MR. Это не проверка скрытой development-интеграции. Можно выбрать worktree вручную или воспользоваться поиском с ИИ.</p>` : this.links.urls.map(url => {
        const entry = this.entries.get(url), mr = entry?.mr;
        return html`<section class="mr-result" aria-busy=${!!entry?.loading}><div class="toolbar"><a href=${url} target="_blank" rel="noopener noreferrer">${icon('merge')}${mr ? `MR !${mr.iid}` : url}${icon('open_in_new')}</a>
          ${uiButton({ label: mr ? 'Повторить поиск этого MR' : 'Найти worktree', variant: 'outlined', color: 'gray', compact: true, busy: !!entry?.loading, busyLabel: 'Читаем MR', disabled: this.reading, onClick: () => this.find(url) })}</div>
          ${entry?.loading && !mr ? html`<span class="preloader" role="status" aria-label="Чтение MR"></span>` : nothing}
          ${mr ? html`<p class="hint">${states[mr.state] ?? mr.state}${mr.draft === true ? ' · Черновик' : mr.draft === null ? ' · Признак черновика не подтверждён' : ''} · ${mr.sourceProject ?? 'Source-репозиторий не подтверждён'} · ${mr.sourceBranch}</p><p class="hint">MR проверен: ${date(mr.observedAt)}</p>` : nothing}
          ${entry?.error ? html`<tg-alert tone="warning" heading="Поиск этого MR не завершён" .message=${entry.error}></tg-alert>` : nothing}
          ${entry?.choices ? html`<ul class="mr-worktree-choices">${entry.choices.map(choice => this.choiceView(choice, !!entry.error || entry.loading || !!this.readError))}</ul>${!entry.error && !entry.choices.length ? html`<p>В выбранном проекте нет зарегистрированных worktree с точной source-веткой.</p>` : nothing}` : nothing}
        </section>`;
      })}` : nothing}
      <a href=${`/projects/${this.project}/settings#plugins`}>Плагины выбранного проекта</a>
    </section>`;
  }
}
customElements.define('tg-jira-mr-worktree', JiraMrWorktree);
