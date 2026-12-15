import { PluginWidget, html, nothing, icon } from '../../UI/sdk.mjs';
import { css, unsafeCSS } from 'lit';
import styles from './styles.scss';
import { fitEditor, watchEditor } from './editor-layout.mjs';

class Push extends PluginWidget {
  static properties = { ...PluginWidget.properties, expanded: { state: true }, loading: { state: true }, options: { state: true }, remote: { state: true }, preview: { state: true }, technical: { state: true }, history: { state: true }, copyState: { state: true }, blocked: { type: Boolean }, counts: { state: true }, countsLoading: { state: true }, countsError: { state: true }, countsUpdatedAt: { state: true }, outgoing: { state: true }, outgoingLoading: { state: true }, outgoingError: { state: true }, outgoingUpdatedAt: { state: true } };
  static styles = [PluginWidget.styles, css`${unsafeCSS(styles)}`, css`:host { display:block; }`];
  constructor() { super(); this.pluginId = 'git-commit'; this.expanded = false; this.loading = false; this.options = null; this.remote = ''; this.preview = null; this.technical = false; this.history = false; this.copyState = ''; this.copySequence = 0; this.blocked = false; this.sequence = 0; this.counts = null; this.countsLoading = false; this.countsSequence = 0; this.outgoingSequence = 0; this.outgoing = null; this.outgoingLoading = false; this.countsError = ''; this.outgoingError = ''; this.countsUpdatedAt = null; this.outgoingUpdatedAt = null; }
  connectedCallback() { super.connectedCallback(); this.stopWatchingEditor = watchEditor(this); }
  disconnectedCallback() { this.stopWatchingEditor?.(); ++this.copySequence; ++this.countsSequence; ++this.outgoingSequence; this.countsAbort?.abort(); this.outgoingAbort?.abort(); super.disconnectedCallback(); }
  updated(changed) {
    super.updated(changed);
    if (changed.has('options') && changed.get('options')?.branch !== this.options?.branch) { ++this.copySequence; this.copyState = ''; }
    if (changed.has('busy')) this.dispatchEvent(new CustomEvent('pushbusy', { detail: this.busy, bubbles: true, composed: true }));
    if (changed.has('pending') && this.pending) this.expanded = true;
    fitEditor(this);
  }
  async load() {
    // Navigation/epoch changes invalidate an old confirmation; no automatic network contact.
    ++this.sequence; this.preview = null; this.options = null; this.loading = false;
    ++this.copySequence; this.copyState = '';
    if (this.countsAddress !== this.key) {
      this.countsAddress = this.key; this.remote = ''; this.counts = null; this.outgoing = null; this.history = false; this.technical = false;
      this.countsError = ''; this.outgoingError = ''; this.countsUpdatedAt = null; this.outgoingUpdatedAt = null;
    }
    void this.loadCounts();
    void this.loadOutgoing();
    if (this.expanded) await this.loadOptions();
  }
  get branchName() { return this.options?.branch?.replace(/^refs\/heads\//, '') ?? ''; }
  async copyBranch() {
    if (!this.branchName || this.copyState === 'copying') return;
    const key = this.key, branch = this.branchName, sequence = ++this.copySequence;
    const current = () => this.isConnected && this.key === key && this.branchName === branch && this.copySequence === sequence;
    this.copyState = 'copying';
    try { await navigator.clipboard.writeText(branch); if (current()) this.copyState = 'copied'; }
    catch { if (current()) this.copyState = 'failed'; }
  }
  async loadCounts() {
    const key = this.key, sequence = ++this.countsSequence;
    this.countsAbort?.abort(); this.countsAbort = new AbortController();
    this.countsLoading = true;
    try {
      const counts = await this.request('push-counts?' + new URLSearchParams({ directory: this.directory }), { signal: this.countsAbort.signal });
      if (key === this.key && sequence === this.countsSequence) { this.counts = counts; this.countsError = ''; this.countsUpdatedAt = counts.unavailable ? null : new Date().toISOString(); }
    } catch (error) { if (key === this.key && sequence === this.countsSequence) this.countsError = error.message; }
    finally { if (key === this.key && sequence === this.countsSequence) this.countsLoading = false; }
  }
  async loadOutgoing() {
    const key = this.key, sequence = ++this.outgoingSequence;
    this.outgoingAbort?.abort(); this.outgoingAbort = new AbortController();
    if (this.outgoing && this.outgoing.remote !== this.remote) { this.outgoing = null; this.outgoingUpdatedAt = null; this.outgoingError = ''; }
    this.outgoingLoading = true;
    try {
      const outgoing = await this.request('push-local-counts?' + new URLSearchParams({ directory: this.directory, ...(this.remote ? { remote: this.remote } : {}) }), { signal: this.outgoingAbort.signal });
      if (key === this.key && sequence === this.outgoingSequence) {
        this.outgoing = outgoing; this.outgoingError = ''; this.outgoingUpdatedAt = outgoing.unavailable ? null : new Date().toISOString();
        if (!this.remote && outgoing.remote) this.remote = outgoing.remote;
      }
    } catch (error) { if (key === this.key && sequence === this.outgoingSequence) this.outgoingError = error.message; }
    finally { if (key === this.key && sequence === this.outgoingSequence) this.outgoingLoading = false; }
  }
  time(value) { return value ? html`<time datetime=${value}>${new Date(value).toLocaleTimeString('ru-RU')}</time>` : nothing; }
  get outgoingTitle() { return this.outgoing?.unavailable ?? (this.outgoing ? `${this.outgoing.remote}: ${this.outgoing.verified ? 'проверено на сервере' : 'оценка по локальным refs, без fetch; сервер мог измениться'}. Точный состав проверяется перед отправкой.` : 'Откройте Push и проверьте коммиты и назначение.'); }
  async toggle() {
    const key = this.key;
    this.expanded = !this.expanded;
    if (this.expanded) this.dispatchEvent(new CustomEvent('pushopen', { bubbles: true, composed: true }));
    if (this.expanded && !this.options) await this.loadOptions();
    await this.updateComplete;
    if (this.expanded && this.isConnected && key === this.key) this.renderRoot.querySelector('select:not(:disabled), .push-editor button:not(:disabled)')?.focus();
  }
  close() { this.expanded = false; void this.updateComplete.then(() => this.renderRoot.querySelector('.push-toggle')?.focus()); }
  async loadOptions() {
    const key = this.key, sequence = ++this.sequence;
    this.loading = true; this.preview = null; this.error = '';
    try {
      const options = await this.request('push-options?' + new URLSearchParams({ directory: this.directory }));
      if (key !== this.key || sequence !== this.sequence) return;
      this.options = options;
      if (!options.remotes.includes(this.remote)) { this.remote = options.remotes.includes('origin') ? 'origin' : options.remotes.length === 1 ? options.remotes[0] : ''; void this.loadOutgoing(); }
    } catch (error) { if (key === this.key && sequence === this.sequence) { this.options = null; this.error = error.message; } }
    finally { if (key === this.key && sequence === this.sequence) this.loading = false; }
  }
  selectRemote(value) { ++this.sequence; this.remote = value; this.preview = null; this.error = ''; this.notice = ''; void this.loadOutgoing(); }
  async prepare() {
    if (!this.remote || this.loading || this.busy || this.pending || this.blocked) return;
    const key = this.key, sequence = ++this.sequence;
    this.loading = true; this.preview = null; this.error = ''; this.notice = '';
    try {
      const preview = await this.request('push-preview?' + new URLSearchParams({ directory: this.directory, remote: this.remote }));
      if (key === this.key && sequence === this.sequence) {
        this.preview = preview; this.options = { ...this.options, branch: preview.branch, head: preview.head };
        ++this.outgoingSequence; this.outgoingAbort?.abort(); this.outgoingLoading = false; this.outgoingError = '';
        this.outgoing = { remote: preview.remote, head: preview.head, commits: preview.commits.length, verified: true };
        this.outgoingUpdatedAt = new Date().toISOString();
      }
    } catch (error) { if (key === this.key && sequence === this.sequence) { this.error = error.message; this.outgoingError = 'Точный состав push не подтверждён: ' + error.message; } }
    finally { if (key === this.key && sequence === this.sequence) this.loading = false; }
  }
  async publish() {
    if (!this.preview || (!this.preview.commits.length && this.preview.remoteHead !== null) || this.loading || this.busy || this.pending || this.blocked) return;
    const key = this.key, preview = this.preview;
    const result = await this.mutate('push', { directory: this.directory, remote: preview.remote, expectedToken: preview.token, confirmed: true });
    if (key !== this.key) return;
    if (result) { this.preview = null; this.notice = `${preview.remoteHead === null ? 'Ветка создана. ' : ''}Отправлено коммитов: ${result.count}. ${result.remote} → ${result.branch.replace(/^refs\/heads\//, '')} · ${result.head.slice(0, 12)}. Upstream не изменён.`; }
  }
  commitLabel(count) { const last = count % 10, pair = count % 100; return `${count} ${last === 1 && pair !== 11 ? 'коммит' : last >= 2 && last <= 4 && (pair < 12 || pair > 14) ? 'коммита' : 'коммитов'}`; }
  render() {
    const disabled = this.loading || this.busy || this.blocked || !!this.pending;
    const ready = !!this.preview && (this.preview.commits.length > 0 || this.preview.remoteHead === null);
    return html`<div class="push-heading"><button class="push-toggle" aria-label="Push" aria-describedby="push-outgoing-count" @click=${this.toggle} aria-expanded=${this.expanded} aria-controls="push-editor">${icon('upload')}Push ${this.busy ? html`<span class="preloader" role="status" aria-label="Отправка push"></span>` : this.pending || this.error || this.outgoingError ? html`<span class="push-attention">Требует внимания</span>` : nothing}
      <span id="push-outgoing-count" class="outgoing-count" aria-busy=${this.outgoingLoading} title=${this.outgoingTitle}>
        ${this.outgoingLoading && !this.outgoing ? html`<span class="preloader" role="status" aria-label="Чтение коммитов к push"></span>` : html`<span class=${'badge outgoing-badge' + (this.outgoing?.commits === 0 ? ' zero-count' : '')}>К push <strong class="parent-count-value">${this.outgoing?.commits == null ? '—' : `${this.outgoing.verified ? '' : '≈'}${this.outgoing.commits}`}</strong></span>`}
      </span></button>
      </div>
       ${this.expanded ? html`<section id="push-editor" class="editor push-editor" aria-label="Отправить коммиты" aria-busy=${this.loading || this.busy} @keydown=${event => { if (event.key === 'Escape') { event.stopPropagation(); this.close(); } }}>
        <div class="toolbar"><h2>Отправить коммиты</h2><button @click=${this.close}>Закрыть</button></div>
        <div class="push-body">
          <section class="push-destination" aria-label="Куда отправляем">
            ${this.options ? html`<label>Сервер (remote)<select aria-label="Remote для push" .value=${this.remote} @change=${event => this.selectRemote(event.target.value)} ?disabled=${disabled}><option value="" ?selected=${!this.remote}>Выберите remote…</option>${this.options.remotes.map(remote => html`<option value=${remote} ?selected=${this.remote === remote}>${remote}</option>`)}</select></label>
              <p class="push-field-label">Ветка на сервере</p><div class="push-branch-row"><p class="push-branch">${this.branchName || 'Локальная ветка не выбрана'}</p>${this.branchName ? html`<button class="push-copy" aria-label="Скопировать имя ветки" @click=${this.copyBranch} ?disabled=${this.copyState === 'copying'}>${icon('content_copy')}Копировать</button>` : nothing}</div>
              ${this.copyState ? html`<p class=${this.copyState === 'failed' ? 'error branch-copy-status' : 'hint branch-copy-status'} role=${this.copyState === 'failed' ? 'alert' : 'status'}>${this.copyState === 'copying' ? 'Копируем имя ветки…' : this.copyState === 'copied' ? 'Имя ветки скопировано.' : 'Не удалось скопировать имя ветки. Повторите или выделите имя выше и скопируйте вручную.'}</p>` : nothing}` : nothing}
            ${this.preview ? html`<p class="path push-url">${this.preview.url}</p>` : nothing}
            ${this.options?.unavailable ? html`<p class="error" role="alert">${this.options.unavailable}</p>` : nothing}
          </section>
          <section class="push-content" aria-label="Что отправляем" aria-busy=${this.loading}>
            <div class=${this.preview ? 'push-result' : 'push-guidance'}>
            ${this.loading ? html`<p class="preloader" role="status" aria-label="Чтение назначения push">${this.options ? 'Проверяем сервер и коммиты…' : 'Читаем ветку и список серверов…'}</p>` : this.preview ? html`<div class="push-preview">
              <h3>${this.preview.commits.length ? `К отправке: ${this.commitLabel(this.preview.commits.length)}` : this.preview.remoteHead === null ? 'Создание ветки' : 'Всё отправлено'}</h3>
              ${this.preview.remoteHead === null ? html`<p class="hint">Будет создана новая ветка на remote.</p>` : nothing}
              ${this.preview.commits.length ? html`<ol class="push-commits">${this.preview.commits.map(commit => html`<li><code title=${commit.head}>${commit.head.slice(0, 8)}</code><span>${commit.subject}</span></li>`)}</ol>` : html`<p class="notice">${this.preview.remoteHead === null ? 'Все коммиты уже есть на remote. Будет создана только новая ветка с указанным HEAD.' : 'Ветка уже отправлена. Новых коммитов нет.'}</p>`}
              ${this.preview.remoteHead === null ? html`<p class="path">HEAD новой ветки: <code>${this.preview.head}</code></p>` : nothing}
              <p class="counts-updated">Проверено на сервере ${this.time(this.outgoingUpdatedAt)}</p>
            </div>` : !this.options?.unavailable ? html`<p class="push-next">Сначала проверьте, какие коммиты будут отправлены.</p><p class="hint">Проверка обратится к серверу, но ничего не отправит.</p>` : nothing}
            ${!this.preview && this.outgoingUpdatedAt ? html`<p class="counts-updated">Локальная оценка: ${this.outgoing.commits == null ? '—' : `≈${this.outgoing.commits}`} · ${this.time(this.outgoingUpdatedAt)}</p>` : nothing}
            ${this.outgoingError && !this.error ? html`<p class="error" role="alert">Локальная оценка ${this.outgoing ? 'устарела' : 'недоступна'}. Проверьте состав перед отправкой.</p>` : nothing}
            ${this.options && !this.options.unavailable && !this.remote ? html`<p class="hint">Выберите сервер для проверки и отправки.</p>` : nothing}
            <p class="hint push-safety">Незакоммиченные изменения не отправляются.</p>
            </div>
          </section>
          ${this.blocked ? html`<p class="hint" role="status">Дождитесь завершения действия с коммитом или решения его запроса.</p>` : nothing}
          ${this.pending && !this.busy ? html`<p class="hint" role="status">Результат предыдущей отправки не подтверждён. Проверьте исходный запрос ниже; новая отправка заблокирована.</p>` : nothing}
        ${this.messages()}
          <div class="push-secondary"><button @click=${() => this.history = !this.history} aria-pressed=${this.history}>Сравнить с родителем</button><button @click=${() => this.technical = !this.technical} aria-pressed=${this.technical}>Технические подробности</button></div>
          ${this.history ? html`<section class="push-history" aria-label="Сравнение с родителем" aria-busy=${this.countsLoading}>
            <h3>Сравнение с родителем</h3>
            ${this.countsLoading && !this.counts ? html`<p class="preloader" role="status" aria-label="Чтение коммитов относительно родителя">Читаем историю…</p>` : this.counts?.unavailable ? html`<p class="hint">${this.counts.unavailable}</p>` : this.counts ? html`<p class="path">${this.counts.parentRef.replace(/^refs\/heads\//, '')}</p><div class="parent-counts"><span class="badge parent-badge">У родителя <strong>+${this.counts.parentCommits}</strong></span><span class="badge branch-badge">В ветке <strong>${this.counts.branchCommits}</strong></span></div><p class="hint">Это сравнение историй, не состав Push. «В ветке» включает уже отправленные коммиты.</p>` : nothing}
            ${this.countsUpdatedAt ? html`<p class="counts-updated">История ${this.time(this.countsUpdatedAt)}</p>` : nothing}
            ${this.countsError ? html`<p class="error" role="alert">${this.counts ? 'История устарела' : 'История недоступна'}: ${this.countsError}</p>` : nothing}
            <button @click=${this.loadCounts} ?disabled=${this.countsLoading}>Обновить сравнение</button>
          </section>` : nothing}
          ${this.technical ? html`<section class="push-technical" aria-label="Технические подробности"><h3>Технические подробности</h3><p class="hint">Без force и тегов. Upstream не изменяется.</p><p class="hint">${this.outgoingTitle} ${!this.outgoing?.verified ? '≈ — локальная оценка, не проверка сервера.' : ''}</p>${this.outgoingUpdatedAt ? html`<p class="counts-updated">${this.outgoing?.verified ? 'Сервер' : 'Локальная оценка'} ${this.time(this.outgoingUpdatedAt)}</p>` : nothing}${this.preview ? html`<p class="path">HEAD: <code>${this.preview.head}</code></p>` : nothing}<button @click=${this.loadOptions} ?disabled=${disabled}>Перечитать список серверов</button></section>` : nothing}
        </div>
        <div class="push-footer">
          ${ready ? html`<p class="hint">Нажимая «${this.preview.commits.length ? `Отправить ${this.commitLabel(this.preview.commits.length)}` : 'Создать ветку на remote'}», вы подтверждаете указанные назначение и состав.</p><div class="actions"><button @click=${this.prepare} ?disabled=${disabled}>Проверить ещё раз</button><button class="primary" @click=${this.publish} ?disabled=${disabled}>${this.busy ? 'Отправляем…' : this.preview.commits.length ? `Отправить ${this.commitLabel(this.preview.commits.length)}` : 'Создать ветку на remote'}</button></div>` : html`<button class="primary" @click=${!this.options || this.options.unavailable ? this.loadOptions : this.prepare} ?disabled=${disabled || this.options && !this.options.unavailable && !this.remote}>${this.loading ? 'Проверяем…' : !this.options || this.options.unavailable ? 'Повторить проверку' : this.preview ? 'Проверить ещё раз' : 'Проверить перед отправкой'}</button>`}
        </div>
      </section>` : this.notice ? html`<p class="notice outcome" role="status">${this.notice}</p>` : nothing}`;
  }
}
customElements.define('tg-git-push', Push);
