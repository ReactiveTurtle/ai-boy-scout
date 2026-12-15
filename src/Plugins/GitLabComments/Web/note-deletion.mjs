import { html, nothing, icon } from '../../UI/sdk.mjs';

export class NoteDeletion {
  constructor(view) { this.view = view; this.account = null; this.loading = false; this.error = ''; this.pending = null; this.ticket = 0; }
  get key() { return `todograph:gitlab-delete:v1:${this.view.scopeAddress}`; }
  reset() {
    this.ticket++; this.account = null; this.loading = false; this.error = '';
    try {
      this.pending = JSON.parse(sessionStorage.getItem(this.key) ?? 'null');
      if (this.pending && (!/^[0-9a-f-]{36}$/i.test(this.pending.subscriptionId ?? '') || !/^[0-9a-f-]{36}$/i.test(this.pending.request?.requestId ?? '') || !Number.isSafeInteger(this.pending.request?.noteId))) throw new Error('Invalid delete intent');
    } catch { this.pending = { invalid: true }; this.error = 'Запись удаления повреждена или недоступна. Новое удаление заблокировано; проверьте историю GitLab.'; }
  }
  save() {
    try { if (this.pending) sessionStorage.setItem(this.key, JSON.stringify(this.pending)); else sessionStorage.removeItem(this.key); return true; }
    catch { this.error = 'Не удалось сохранить RequestId удаления. Действие не отправлено.'; this.view.requestUpdate(); return false; }
  }
  async loadAccount(force = false) {
    const view = this.view, revision = view.connection?.revision, address = view.scopeAddress;
    if (!view.connection?.allowDeleteOwnNotes) { this.account = null; this.loading = false; this.ticket++; return; }
    if (this.loading || !force && this.account?.revision === revision) return;
    const ticket = ++this.ticket; this.loading = true; this.error = ''; view.requestUpdate();
    try {
      const account = await view.request('account');
      if (ticket !== this.ticket || address !== view.scopeAddress || !view.isConnected) return;
      if (!Number.isSafeInteger(account.id) || account.id <= 0 || account.revision !== revision) throw new Error('Аккаунт GitLab не подтверждён для текущего подключения.');
      this.account = account;
    } catch (error) { if (ticket === this.ticket) { this.account = null; this.error = error.message; } }
    finally { if (ticket === this.ticket) { this.loading = false; view.requestUpdate(); } }
  }
  get records() { return [...(this.view.subscriptions ?? []), ...this.view.previousSubscriptions].flatMap(item => (item.deletions ?? []).map(receipt => ({ item, receipt }))); }
  get unresolved() { return this.records.filter(({ receipt }) => ['Started', 'Unknown'].includes(receipt.state) && !receipt.acknowledgedAt); }
  observe() {
    if (this.pending && !this.pending.invalid) {
      const found = this.records.find(({ item, receipt }) => item.id === this.pending.subscriptionId && receipt.requestId === this.pending.request.requestId);
      if (found && JSON.stringify(found.receipt.request) === JSON.stringify(this.pending.request) && (['Completed', 'Rejected'].includes(found.receipt.state) || found.receipt.acknowledgedAt)) { this.pending = null; this.save(); }
    }
    void this.loadAccount();
  }
  menu(item, discussion, note, historical) {
    const view = this.view;
    if (historical || !view.connection?.allowDeleteOwnNotes || this.account?.revision !== view.connection.revision || note.authorId !== this.account?.id) return nothing;
    return html`<span class="badge own-note">Вы</span><details class="note-menu" @keydown=${event => { if (event.key === 'Escape') { event.currentTarget.open = false; event.currentTarget.querySelector('summary').focus(); } }}>
      <summary aria-label=${`Действия с комментарием ${note.id}`} title="Действия с вашим комментарием">${icon('more_horiz')}</summary>
      <div class="note-menu-items"><button class="danger" @click=${event => { event.currentTarget.closest('details').open = false; return this.remove(item, discussion, note); }} ?disabled=${view.busy || view.loading || view.stale || !view.fresh(item) || !!this.pending || this.unresolved.some(({ receipt }) => receipt.request.noteId === note.id)}>${icon('delete')}Удалить свой комментарий</button></div>
    </details>`;
  }
  async remove(item, discussion, note) {
    const view = this.view;
    if (view.busy || view.loading || this.pending || !view.connection?.allowDeleteOwnNotes || this.account?.id !== note.authorId || !view.worktree?.isCurrent) return;
    if (!confirm(`Удалить свой комментарий из GitLab? Это необратимо. Остальные ответы и локальная история сохранятся.\n\n${note.body.slice(0, 160)}`)) return;
    this.pending = { subscriptionId: item.id, request: { requestId: crypto.randomUUID(), discussionId: discussion.id, noteId: note.id,
      expectedVersion: discussion.version, expectedBinding: item.reviewBinding, directory: view.worktree.directory,
      expectedWorktreeRevision: view.worktree.revision, expectedConnectionRevision: view.connection.revision } };
    if (!this.save()) { this.pending = null; return; }
    await this.send();
  }
  async send() {
    const view = this.view, pending = this.pending;
    if (!pending || pending.invalid || view.busy || view.loading) return;
    const address = view.scopeAddress; view.busy = true; this.error = ''; view.notice = ''; view.requestUpdate();
    try {
      const receipt = await view.request(`subscriptions/${pending.subscriptionId}/deletions`, { method: 'POST', body: JSON.stringify(pending.request) });
      if (address !== view.scopeAddress || !view.isConnected) return;
      if (receipt.requestId !== pending.request.requestId) throw new Error('Квитанция удаления не совпала с исходным запросом.');
      this.error = receipt.state === 'Rejected' ? receipt.error : '';
      view.notice = receipt.state === 'Completed' ? 'Комментарий удалён в GitLab. Локальная история сохранена.' : '';
      if (receipt.state === 'Completed') await view.request(`subscriptions/${pending.subscriptionId}/sync`, { method: 'POST' });
      if (address === view.scopeAddress && view.isConnected) await view.load();
    } catch (error) {
      if (address === view.scopeAddress && view.isConnected) {
        this.error = error.message; await view.load();
        if ([400, 403, 404, 409].includes(error.status) && !this.records.some(({ receipt }) => receipt.requestId === pending.request.requestId)) { this.pending = null; this.save(); }
      }
    } finally { if (address === view.scopeAddress) { view.busy = false; view.requestUpdate(); } }
  }
  async check(item, receipt) {
    if (this.view.busy || this.pending?.invalid) return;
    if (this.pending && this.pending.request.requestId !== receipt.requestId) { this.error = 'Сначала проверьте другой исходный запрос удаления.'; this.view.requestUpdate(); return; }
    this.pending = { subscriptionId: item.id, request: receipt.request }; if (this.save()) await this.send();
  }
  async acknowledge(item, receipt) {
    const view = this.view;
    if (view.busy || view.loading || !confirm('Вы проверили в GitLab, отсутствует ли комментарий? Закрыть ожидание без повторного удаления? Исходная квитанция останется неподтверждённой.')) return;
    const address = view.scopeAddress; view.busy = true;
    try {
      await view.request(`subscriptions/${item.id}/deletions/${receipt.requestId}/acknowledge`, { method: 'POST', body: JSON.stringify({ directory: view.worktree.directory, expectedWorktreeRevision: view.worktree.revision, checkedInGitLab: true }) });
      if (address === view.scopeAddress && view.isConnected) { view.notice = 'Ожидание удаления закрыто после ручной проверки. Повторного DELETE не было.'; await view.load(); }
    } catch (error) { if (address === view.scopeAddress) this.error = error.message; }
    finally { if (address === view.scopeAddress) { view.busy = false; view.requestUpdate(); } }
  }
  panel() {
    const view = this.view, unknown = this.unresolved;
    return html`<section class="delete-status" aria-label="Удаление комментариев" aria-busy=${this.loading || view.busy && !!this.pending}>
      ${this.loading ? html`<div class="preloader" role="status" aria-label="Проверка аккаунта GitLab">Проверяем ваши комментарии</div>` : nothing}
      ${view.busy && this.pending ? html`<div class="preloader" role="status" aria-label="Удаление комментария">Проверяем исходное удаление комментария</div>` : nothing}
      ${this.error ? html`<p class="error" role="alert">${this.error}</p>${!this.account && view.connection?.allowDeleteOwnNotes ? html`<button @click=${() => this.loadAccount(true)} ?disabled=${view.busy || this.loading}>Повторить проверку аккаунта</button>` : nothing}` : nothing}
      ${unknown.map(({ item, receipt }) => html`<div class="attention" role="status"><p>${receipt.error ?? 'Исход удаления ещё не подтверждён. Повторного удаления нет.'}</p><p>Комментарий ${receipt.request.noteId} · RequestId: <code>${receipt.requestId}</code></p><div class="actions">
        <a href=${`${item.url}#note_${receipt.request.noteId}`} target="_blank" rel="noopener noreferrer">Проверить в GitLab</a><button @click=${() => this.check(item, receipt)} ?disabled=${view.busy || view.loading}>Проверить исходное удаление</button>
        ${receipt.state === 'Unknown' && view.worktree?.subscription?.id === item.id && view.worktree.isCurrent ? html`<button @click=${() => this.acknowledge(item, receipt)} ?disabled=${view.busy || view.loading}>Проверено в GitLab — закрыть ожидание удаления</button>` : nothing}</div></div>`)}
      ${this.pending && !this.pending.invalid && !unknown.some(({ receipt }) => receipt.requestId === this.pending.request.requestId) ? html`<div class="attention" role="status"><p>Ожидается квитанция удаления. Новый RequestId не создаётся.</p><button @click=${() => this.send()} ?disabled=${view.busy || view.loading}>Проверить исходное удаление</button></div>` : nothing}
    </section>`;
  }
}
