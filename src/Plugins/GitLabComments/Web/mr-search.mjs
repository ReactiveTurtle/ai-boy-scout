import { html, nothing, icon } from '../../UI/sdk.mjs';

export class MrSearch {
  constructor(view) { this.view = view; this.reset(); }
  reset() {
    this.controller?.abort(); this.sequence = (this.sequence ?? 0) + 1;
    this.running = false; this.connecting = false; this.result = null; this.error = ''; this.key = ''; this.checkedAt = 0;
  }
  address() {
    const v = this.view;
    return JSON.stringify([v.scopeAddress, v.worktree?.token, v.worktree?.revision, v.connection?.revision]);
  }
  observe() {
    const v = this.view;
    if (!v.isConnected || v.context?.active === false || !v.worktree || v.worktree.isCurrent || !v.worktree.branch || !v.connection?.configured ||
        v.stale || v.connectionError || v.connectionLoading || v.loading || v.busy || v.editingMr || this.running) return;
    const key = this.address();
    // Successful unbound searches are rechecked at most once a minute by the existing projection timer.
    if (key === this.key && (this.error || Date.now() - this.checkedAt < 60000)) return;
    void this.find();
  }
  async find() {
    const v = this.view, key = this.address(), sequence = ++this.sequence;
    this.controller?.abort(); this.controller = new AbortController(); this.running = true; this.connecting = false;
    this.key = key; this.result = null; this.error = ''; v.requestUpdate();
    const valid = () => sequence === this.sequence && key === this.address() && v.isConnected && !v.worktree?.isCurrent;
    try {
      const result = await v.request('merge-requests?directory=' + encodeURIComponent(v.worktreeDirectory), { signal: this.controller.signal });
      if (!valid()) return;
      if (result.token !== v.worktree.token || result.branch !== v.worktree.branch || !Array.isArray(result.candidates)) throw new Error('Ветка изменилась во время поиска. Перечитайте состояние.');
      this.result = result; this.checkedAt = Date.now();
      const opened = result.candidates.filter(item => item.state === 'opened');
      // Never replace an existing binding (including stale history), or interrupt a manually entered URL.
      if (opened.length === 1 && !v.worktree.subscription && !v.urlDraft.trim() && !v.editingMr && !v.renderRoot.querySelector('.manual-mr')?.open) {
        this.connecting = true; v.requestUpdate();
        await v.request('subscriptions', { method: 'POST', body: JSON.stringify({ mergeRequestUrl: opened[0].url, directory: v.worktree.directory,
          expectedWorktreeToken: v.worktree.token, expectedWorktreeRevision: v.worktree.revision,
          discovery: { projectId: opened[0].projectId, connectionRevision: result.connectionRevision, projects: result.projects } }) });
        if (!valid()) return;
        await v.load();
      }
    } catch (error) {
      if (valid() && error.name !== 'AbortError') {
        this.error = error.message;
        // Read the saved binding before another attempt: a lost response may follow a successful local connection.
        if (this.connecting) { await v.load(); if (v.worktree?.isCurrent) this.error = ''; }
      }
    } finally {
      if (sequence === this.sequence) { this.running = false; this.connecting = false; v.requestUpdate(); }
    }
  }
  select(item) {
    const v = this.view;
    if (this.running || this.address() !== this.key || v.stale) return;
    v.urlDraft = item.url; v.mrError = ''; v.editingMr = true;
    void v.updateComplete.then(() => v.renderRoot.querySelector('[aria-label="URL merge request"]')?.focus());
  }
  panel() {
    const v = this.view;
    if (v.worktree?.isCurrent || v.editingMr) return nothing;
    const result = this.address() === this.key ? this.result : null;
    return html`<section class="mr-search" aria-label="Автоматический поиск MR" aria-busy=${this.running}>
      ${this.running ? this.connecting ? html`<div class="mr-found" role="status" aria-label="Подключение найденного MR"><div class="mr-found-heading">${icon('check_circle')}<strong>MR найден</strong></div><p class="preloader">Загружаем обсуждения</p></div>` : html`<p class="preloader" role="status" aria-label="Поиск MR ветки">Ищем MR этой ветки в GitLab</p>` : nothing}
      ${this.error ? html`<p class="error" role="alert">${this.error}</p><div class="actions"><button type="button" @click=${() => this.find()} ?disabled=${this.running || v.stale}>Повторить поиск</button>${v.connection?.canSave ? html`<button type="button" @click=${() => v.editConnection()} ?disabled=${v.busy}>Настроить подключение</button>` : nothing}</div>` : nothing}
      ${!this.running && result ? html`
        ${result.warning ? html`<p class="hint">${result.warning}</p>${v.connection?.canSave ? html`<button type="button" @click=${() => v.editConnection()} ?disabled=${v.busy}>Настроить подключение</button>` : nothing}` : !result.candidates.length ? html`<p role="status">MR этой ветки пока нет.</p><p class="hint">Проверим снова в фоне. Для MR из fork можно указать ссылку вручную.</p>` : html`
          <p>${result.candidates.filter(item => item.state === 'opened').length > 1 ? 'У ветки несколько открытых MR — выберите нужный.' : 'Найденные MR ветки'}</p>
          <ul class="mr-candidates">${result.candidates.map(item => html`<li><div><a href=${item.url} target="_blank" rel="noopener noreferrer">!${item.iid} · ${item.title}${icon('open_in_new')}</a>
            <p class="hint"><code>${item.project}</code> → <code>${item.targetBranch}</code> · ${({ opened: 'Открыт', closed: 'Закрыт', merged: 'Влит', locked: 'Заблокирован' })[item.state]}</p></div>
            <button type="button" @click=${() => this.select(item)} ?disabled=${v.stale || v.busy}>Выбрать !${item.iid}</button></li>`)}</ul>`}` : nothing}
    </section>`;
  }
}
