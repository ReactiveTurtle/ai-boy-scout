import { PluginWidget, html, nothing, icon } from '../../UI/sdk.mjs';
import { css, unsafeCSS } from 'lit';
import styles from './styles.scss';
import './push.mjs';
import { fitEditor, watchEditor } from './editor-layout.mjs';
import '../../UI/ai-profile.mjs';
class Commit extends PluginWidget {
  static properties = { ...PluginWidget.properties, state: { state: true }, stale: { state: true }, loading: { state: true }, message: { state: true }, models: { state: true }, model: { state: true }, variant: { state: true }, suggesting: { state: true }, committed: { state: true }, aiPending: { state: true }, expanded: { state: true }, pushBusy: { state: true } };
  static styles = [PluginWidget.styles, css`${unsafeCSS(styles)}`];
  constructor() { super(); this.pluginId = 'git-commit'; this.state = null; this.loading = false; this.message = ''; this.models = []; this.model = ''; this.variant = ''; this.suggesting = false; this.committed = null; this.aiPending = null; this.editRevision = 0; this.address = ''; this.expanded = false; }
  connectedCallback() { super.connectedCallback(); this.stopWatchingEditor = watchEditor(this); }
  disconnectedCallback() { this.stopWatchingEditor?.(); super.disconnectedCallback(); }
  updated(changed) { super.updated(changed); if ((changed.has('pending') && this.pending || changed.has('error') && this.error || changed.has('aiPending') && this.aiPending) && !this.expanded) this.expanded = true; if (changed.has('expanded') && this.expanded) { const push = this.renderRoot.querySelector('tg-git-push'); if (push) push.expanded = false; } fitEditor(this); }
  closeEditor() { this.expanded = false; void this.updateComplete.then(() => this.renderRoot.querySelector('summary')?.focus()); }
  get draftKey() { return `todograph:commit-message:v1:${this.projectId}:${this.directory}`; }
  profileChanged(event) { this.model = event.detail.ready ? event.detail.model : ''; this.variant = event.detail.variant; this.models = event.detail.models; }
  readAiIntent() {
    try {
      const pending = JSON.parse(sessionStorage.getItem(this.draftKey + ':ai') ?? 'null');
      if (pending && (!/^[0-9a-f-]{36}$/i.test(pending.requestId ?? '') || pending.directory !== this.directory || typeof pending.model !== 'string' || typeof pending.expectedToken !== 'string')) throw new Error('Invalid AI intent');
      return pending;
    } catch { this.error = 'Повреждена запись ожидания ИИ. Новый input заблокирован; проверьте прежний чат.'; return { invalid: true }; }
  }
  resetInvalidAi() {
    if (!this.aiPending?.invalid || this.suggesting || !confirm('Прежний чат ИИ и его состояние проверены? Сбросить только повреждённую запись вкладки, без отправки нового input и без коммита?')) return;
    try { sessionStorage.removeItem(this.draftKey + ':ai'); this.aiPending = null; this.error = ''; } catch { this.error = 'Не удалось сбросить запись ожидания ИИ.'; }
  }
  async load() {
    if (!this.directory) return; const revision = this.revision, address = this.directory;
    const profileAddress = JSON.stringify([this.projectId, address]);
    if (this.profileAddress !== profileAddress) { this.profileAddress = profileAddress; this.model = ''; this.variant = ''; }
    this.loading = true;
    let observed = false;
    try {
      if (this.address !== address) { this.address = address; this.state = null; this.stale = true; this.committed = null; this.editRevision++; this.message = sessionStorage.getItem(this.draftKey) ?? ''; this.aiPending = this.readAiIntent(); }
      const state = await this.request('state?' + new URLSearchParams({ directory: address }));
      if (revision === this.revision && address === this.directory) { this.state = state; this.stale = false; observed = true; if (!this.pending && !this.aiPending) this.error = ''; }
    } catch (error) { if (revision === this.revision) { if (!observed) this.stale = true; this.error = error.message; } } finally { if (revision === this.revision) this.loading = false; }
  }
  edit(message) { this.message = message; this.editRevision++; try { sessionStorage.setItem(this.draftKey, message); } catch { this.error = 'Не удалось сохранить черновик сообщения в этой вкладке.'; } }
  async suggest() {
    if (this.stale || this.loading || this.suggesting || !this.aiPending && !this.model || !this.state?.token || !this.state?.staged?.files?.length) return;
    const address = this.directory, revision = this.editRevision, aiKey = this.draftKey + ':ai';
    if (this.aiPending?.invalid) { this.error = 'Повреждена запись ожидания ИИ. Новый input не отправляется; проверьте прежний чат перед сбросом записи.'; return; }
    const body = this.aiPending ?? { requestId: crypto.randomUUID(), directory: address, expectedToken: this.state.token, model: this.model, variant: this.variant || null };
    if (body.directory !== address) { this.error = 'Сначала проверьте исход предложения для прежнего worktree.'; return; }
    try { sessionStorage.setItem(aiKey, JSON.stringify(body)); } catch { this.error = 'RequestId предложения не сохранён; ИИ не запущен.'; return; }
    this.aiPending = body; this.suggesting = true; this.error = '';
    try {
      const result = await this.request('suggest', { method: 'POST', body: JSON.stringify(body) });
      if (result.requestId !== body.requestId || result.token !== body.expectedToken || !result.proposalOnly || typeof result.message !== 'string') throw new Error('Предложение не подтверждено.');
      sessionStorage.removeItem(aiKey); if (address === this.directory) this.aiPending = null;
      if (address !== this.directory || revision !== this.editRevision || this.state?.token !== body.expectedToken) { this.error = 'Черновик или snapshot изменился. Поздний ответ ИИ не перезаписывает текст.'; return; }
      this.edit(result.message);
      this.notice = 'ИИ предложил сообщение. Проверьте и отредактируйте; коммит не выполнялся.';
    } catch (error) {
      if (error.receipt?.proposalFailed === true && error.receipt.requestId === body.requestId) { sessionStorage.removeItem(aiKey); if (address === this.directory) this.aiPending = null; }
      if (address === this.directory) this.error = error.message + ' Коммит не создаётся. Новое предложение запускается только отдельным нажатием.';
    }
    finally { this.suggesting = false; }
  }
  async commit() {
    if (this.pushBusy) return;
    if (!this.message.trim() || !this.state?.staged?.files?.length || this.loading || this.stale) return;
    const address = this.directory, key = this.draftKey;
    const result = await this.mutate('commit', { directory: this.directory, expectedToken: this.state.token, message: this.message.trim() });
    if (result) { sessionStorage.removeItem(key); if (address === this.directory) { this.committed = result; this.edit(''); this.notice = 'Локальный коммит создан. Push не выполнялся.'; } }
  }
  async commitAll() {
    if (this.pushBusy) return;
    if (this.stale || this.loading || this.busy || this.pending || this.suggesting || this.aiPending || !this.model || !this.state?.allToken || !this.allFiles.length) return;
    const key = this.key;
    const result = await this.mutate('commit-all', { directory: this.directory, expectedToken: this.state.allToken, model: this.model, variant: this.variant || null });
    if (result && this.key === key) { this.committed = result; this.notice = 'ИИ-коммит всех изменений создан локально. Push не выполнялся.'; }
  }
  get allFiles() {
    return [...new Map([...(this.state?.staged?.files ?? []), ...(this.state?.unstaged?.files ?? [])].map(file => [file.path, file])).values()];
  }
  renderCommitGroup(key, label) {
    const files = this.state?.[key]?.files ?? [];
    return html`<section class="commit-group" aria-label=${label}><h3>${label} · ${files.length}</h3>${files.length ? files.map(file => html`<p class="path">${file.status} · ${file.path}</p>`) : html`<p class="hint">Нет изменений.</p>`}</section>`;
  }
  render() {
    const staged = this.state?.staged;
    const ready = staged?.state === 'Ready' && this.state?.unstaged?.state === 'Ready' && !this.stale;
    const fileCountLabel = ready ? `Изменённых файлов: ${this.allFiles.length}` : nothing;
    return html`<details class="commit-panel" ?open=${this.expanded} @toggle=${event => this.expanded = event.target.open}><summary aria-label="Создать коммит" aria-description=${fileCountLabel}>${icon('commit')}Создать коммит ${ready ? html`<span class="badge" title=${fileCountLabel} aria-label=${fileCountLabel}>${this.allFiles.length}</span>` : nothing}${this.busy || this.suggesting || this.loading ? html`<span class="preloader" role="status" aria-label="Подготовка коммита">${this.busy ? 'ИИ-коммит…' : this.suggesting ? 'ИИ предлагает…' : 'Читаем состав'}</span>` : this.pending || this.error || this.aiPending ? html`<span class="attention">Требует внимания</span>` : icon(this.expanded ? 'expand_less' : 'expand_more')}</summary><section class="editor" aria-label="Локальный коммит" aria-busy=${this.loading || this.busy || this.suggesting} @keydown=${event => { if(event.key === 'Escape') { event.stopPropagation(); this.closeEditor(); } }}><div class="toolbar"><h2>Локальный коммит</h2><div class="actions"><button @click=${this.load} ?disabled=${this.busy || this.loading || this.suggesting}>Обновить состав</button><button @click=${this.closeEditor}>Закрыть</button></div></div>
      <p class="hint">ИИ создаст коммит всех изменений текущего worktree: staged, unstaged и новых неигнорируемых файлов. Сам составит сообщение и закоммитит. Без push и amend; настроенные Git hooks и signing сохраняются.</p>
      ${this.state?.allUnavailable ? html`<p class="error">${this.state.allUnavailable}</p>` : nothing}
      ${ready ? html`<div class="commit-counts" aria-label="Учитываются обе группы"><span class="badge">Staged · ${staged.files.length}</span><span class="badge">Unstaged · ${this.state.unstaged.files.length}</span></div>
        <details><summary>Состав ИИ-коммита · файлов: ${this.allFiles.length}</summary>${this.renderCommitGroup('staged', 'Staged · В индексе')}${this.renderCommitGroup('unstaged', 'Unstaged · В рабочем дереве')}<p class="hint">Файл может быть в обеих группах. В общий счётчик он входит один раз; коммит включает итоговое содержимое после всех изменений.</p></details>${!this.allFiles.length ? html`<p class="hint">Нет изменений для коммита.</p>` : nothing}` : nothing}
      <tg-ai-profile .address=${{ projectId: this.projectId, pluginId: this.pluginId, purpose: 'commit', directory: this.directory, legacyPurpose: 'commit' }} modelLabel="Модель сообщения коммита" variantLabel="Режим модели сообщения" .disabled=${this.suggesting || this.busy || !!this.pending || !!this.aiPending} @profilechange=${this.profileChanged}></tg-ai-profile>
      <div class="actions"><button class="primary" @click=${this.commitAll} ?disabled=${!ready || this.loading || this.busy || this.pushBusy || this.suggesting || !!this.pending || !!this.aiPending || !this.model || !this.state?.allToken || !this.allFiles.length}>${this.busy ? 'Создаём коммит…' : 'Закоммитить с ИИ'}</button></div>
      <details class="manual" ?open=${!!this.aiPending || !!this.message}><summary>Вручную: сообщение и коммит только staged</summary>
        <p class="hint">Этот дополнительный режим коммитит только staged. Основная кнопка выше включает все изменения.</p>
        <label>Сообщение коммита<textarea aria-label="Сообщение коммита" maxlength="4000" rows="3" .value=${this.message} @input=${event => this.edit(event.target.value)} ?disabled=${this.busy}></textarea></label>
        <div class="actions"><button @click=${this.suggest} ?disabled=${this.aiPending?.invalid || this.stale || this.loading || this.suggesting || this.busy || !!this.pending || !this.aiPending && !this.model || !staged?.files?.length || staged?.state !== 'Ready'}>${this.suggesting ? 'ИИ предлагает…' : this.aiPending ? 'Проверить предложение ИИ' : 'Предложить сообщение ИИ'}</button>
         <button @click=${this.commit} ?disabled=${this.stale || this.busy || this.pushBusy || this.suggesting || !!this.pending || !!this.aiPending || this.loading || !this.message.trim() || !staged?.files?.length || staged?.state !== 'Ready'}>Закоммитить</button></div>
      ${this.aiPending?.invalid ? html`<p class="error">Запись ожидания ИИ повреждена; новые обращения не отправляются.</p><button @click=${this.resetInvalidAi}>Прежний чат проверен — сбросить запись ИИ</button>` : nothing}
      </details>${this.messages()}${this.committed ? html`<p class="notice">Коммит <code>${this.committed.head}</code> · только локально${this.committed.message ? html`<br>${this.committed.message}` : nothing}</p>` : nothing}
    </section></details><tg-git-push .context=${this.context} .blocked=${this.busy || this.suggesting || !!this.pending} @pushopen=${() => this.expanded = false} @pushbusy=${event => this.pushBusy = event.detail}></tg-git-push>${!this.expanded && this.notice ? html`<p class="notice outcome" role="status">${this.notice}</p>` : nothing}`;
  }
}
customElements.define('tg-git-commit', Commit);
