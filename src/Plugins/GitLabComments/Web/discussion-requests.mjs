import { html, nothing, icon } from '../../UI/sdk.mjs';
const guid = value => /^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(value ?? '');
const sameDirectory = (a, b) => String(a ?? '').replaceAll('\\', '/').replace(/\/$/, '').toLowerCase() === String(b ?? '').replaceAll('\\', '/').replace(/\/$/, '').toLowerCase();
const matches = (job, request) => job.id === request.requestId && job.discussionId === request.discussionId && job.version === request.expectedVersion && job.binding === request.expectedBinding && job.model === request.model && job.variant === request.variant && (job.parentReviewId ?? null) === (request.parentReviewId ?? null) && (job.text ?? null) === (request.text ?? null);

// One intent per discussion, not one global UI lock. Storage precedes every
// request; a lost receipt reuses exactly the same ID after reload/navigation.
export class ReviewRequests {
  constructor(host) { this.host = host; this.pending = {}; this.inFlight = new Set(); this.errors = {}; this.generation = 0; }
  get storage() { return `todograph:gitlab-review-intents:v3:${this.host.scopeAddress}`; }
  key(item, discussion) { return item.id + ':' + discussion.id; }
  reset() {
    this.generation++; this.inFlight = new Set(); this.errors = {}; this.invalid = false;
    try {
      this.pending = JSON.parse(sessionStorage.getItem(this.storage) ?? '{}');
      if (!this.pending || Array.isArray(this.pending) || Object.values(this.pending).some(p => !guid(p?.subscriptionId) || !guid(p.request?.requestId) || !p.request.discussionId || !sameDirectory(p.request.directory, this.host.worktreeDirectory))) throw new Error('Invalid addressed intents');
      const legacy = [this.host.reviewPending, this.host.analysis.pending?.kind === 'reply' ? this.host.analysis.pending : null].filter(Boolean);
      for (const intent of legacy) {
        if (intent.invalid) throw new Error('Unaddressed legacy intent');
        const key = intent.subscriptionId + ':' + intent.request.discussionId;
        if (this.pending[key] && this.pending[key].request.requestId !== intent.request.requestId) throw new Error('Conflicting legacy intent');
        this.pending[key] = { subscriptionId: intent.subscriptionId, request: intent.request };
      }
      if (legacy.length) {
        this.save();
        sessionStorage.removeItem(this.host.pendingStorageKey ?? this.host.intentKey); this.host.reviewPending = null;
        if (this.host.analysis.pending?.kind === 'reply') { this.host.analysis.pending = null; this.host.analysis.save(); }
      }
    } catch { this.invalid = true; this.pending = {}; this.host.error = 'Хранилище запросов разбора недоступно или не совпало с адресом. Проверьте исходные сессии; повторных input нет.'; }
  }
  save() { sessionStorage.setItem(this.storage, JSON.stringify(this.pending)); }
  busy(item, discussion) { return this.inFlight.has(this.key(item, discussion)); }
  blocked(item, discussion) { return this.invalid || !!this.pending[this.key(item, discussion)]; }
  observe() {
    let changed = false;
    for (const [key, pending] of Object.entries(this.pending)) {
      const item = [...(this.host.subscriptions ?? []), ...this.host.previousSubscriptions].find(i => i.id === pending.subscriptionId);
      const job = item?.reviews?.find(j => j.id === pending.request.requestId);
      if (!job) continue;
      if (!matches(job, pending.request)) {
        this.errors[key] = 'Квитанция относится к другому исходному анализу. Новый запрос не отправляется.'; continue;
      }
      const draft = this.host.analysis.drafts[key];
      if (pending.request.parentReviewId && draft?.reviewId === pending.request.parentReviewId && draft.text === pending.request.text) {
        delete this.host.analysis.drafts[key]; this.host.analysis.open[key] = false; this.host.analysis.save();
      }
      delete this.pending[key]; changed = true;
    }
    if (changed) try { this.save(); } catch { this.invalid = true; }
  }
  async enqueue(item, discussion, follow = null) {
    const host = this.host, key = this.key(item, discussion);
    if (host.loading || this.blocked(item, discussion) || !host.model || !host.fresh(item)) return;
    const pending = { subscriptionId: item.id, request: { requestId: crypto.randomUUID(), discussionId: discussion.id,
      expectedVersion: follow?.version ?? discussion.version, expectedBinding: follow?.binding ?? item.reviewBinding, model: host.model, variant: host.variant || null,
      directory: host.worktree.directory, expectedWorktreeRevision: host.worktree.revision,
      ...(follow ? { parentReviewId: follow.parentReviewId, text: follow.text } : {}) } };
    this.pending[key] = pending;
    try { this.save(); } catch { delete this.pending[key]; this.errors[key] = 'Не удалось сохранить RequestId. Отправка не выполнялась.'; host.requestUpdate(); return; }
    await this.send(key);
  }
  async send(key) {
    const host = this.host, pending = this.pending[key];
    if (!pending || this.invalid || this.inFlight.has(key)) return;
    const generation = this.generation, address = host.scopeAddress; this.inFlight.add(key); delete this.errors[key]; host.requestUpdate();
    try {
      const job = await host.request(`subscriptions/${pending.subscriptionId}/reviews`, { method: 'POST', body: JSON.stringify(pending.request) });
      if (generation !== this.generation || address !== host.scopeAddress || !host.isConnected) return;
      if (!matches(job, pending.request)) throw new Error('Квитанция не совпала с исходным запросом. Новый запуск не создаётся.');
      this.merge(pending.subscriptionId, job); this.observe();
    } catch (error) {
      if (generation === this.generation && address === host.scopeAddress && host.isConnected) {
        if (!this.pending[key]) return; // Polling may already have verified the durable receipt.
        this.errors[key] = error.message;
        if ([400, 403, 404, 409].includes(error.status)) { delete this.pending[key]; try { this.save(); } catch { this.invalid = true; } }
      }
    } finally { if (generation === this.generation && address === host.scopeAddress) { this.inFlight.delete(key); host.requestUpdate(); } }
  }
  merge(subscriptionId, job) {
    const merge = item => item.id !== subscriptionId ? item : { ...item, reviews: item.reviews.some(j => j.id === job.id) ? item.reviews.map(j => j.id === job.id ? job : j) : [...item.reviews, job] };
    this.host.subscriptions = this.host.subscriptions?.map(merge); this.host.previousSubscriptions = this.host.previousSubscriptions.map(merge);
    this.host.requestUpdate();
  }
  async check(item, job) {
    const host = this.host, key = item.id + ':' + job.discussionId; if (this.inFlight.has(key)) return;
    const generation = this.generation; this.inFlight.add(key); host.requestUpdate();
    try {
      const result = await host.request(`subscriptions/${item.id}/reviews/${job.id}/check`, { method: 'POST' });
      if (generation === this.generation) this.merge(item.id, result);
    } catch (error) { if (generation === this.generation) this.errors[key] = error.message; }
    finally { if (generation === this.generation) { this.inFlight.delete(key); host.requestUpdate(); } }
  }
  render(item, discussion) {
    const key = this.key(item, discussion), pending = this.pending[key], sending = this.inFlight.has(key);
    return html`${pending ? html`<div class="thread-request" aria-busy=${sending}>${sending ? html`<span class="preloader" role="status" aria-label="Сохранение запроса разбора">Сохраняем запрос</span>` : html`<span class="attention">Квитанция не получена. Исходный запрос сохранён.</span><button @click=${() => this.send(key)}>Проверить исходный запрос</button>`}</div>` : nothing}
      ${this.errors[key] ? html`<p class="error" role="alert">${this.errors[key]}</p>` : nothing}`;
  }
}

export class LocalStatusActions {
  constructor(host) { this.host = host; this.pending = {}; this.running = new Set(); this.errors = {}; this.generation = 0; }
  get storage() { return `todograph:gitlab-local-status:v1:${this.host.scopeAddress}`; }
  reset() { this.generation++; this.running = new Set(); this.errors = {}; this.invalid = false; try { this.pending = JSON.parse(sessionStorage.getItem(this.storage) ?? '{}'); if (!this.pending || Array.isArray(this.pending)) throw new Error('Invalid local status state'); } catch { this.pending = {}; this.invalid = true; } }
  async set(item, discussion, state) {
    const host = this.host, key = item.id + ':' + discussion.id;
    if (this.running.has(key) || this.invalid || !host.fresh(item)) return;
    const existing = this.pending[key];
    if (existing && existing.request.state !== state) { this.errors[key] = 'Проверьте исходное локальное действие перед другим изменением.'; host.requestUpdate(); return; }
    this.pending[key] = existing ?? { subscriptionId: item.id, request: { requestId: crypto.randomUUID(), discussionId: discussion.id, expectedVersion: discussion.version, expectedBinding: item.reviewBinding, expectedMarkRevision: item.marks[discussion.id]?.revision ?? 'none', state } };
    try { sessionStorage.setItem(this.storage, JSON.stringify(this.pending)); } catch { this.errors[key] = 'Локальное действие не отправлено: не удалось сохранить RequestId.'; host.requestUpdate(); return; }
    await this.send(key);
  }
  async send(key) {
    const host = this.host, pending = this.pending[key]; if (!pending || this.running.has(key)) return;
    const generation = this.generation; this.running.add(key); delete this.errors[key]; host.requestUpdate();
    try {
      const mark = await host.request(`subscriptions/${pending.subscriptionId}/local-status`, { method: 'PUT', body: JSON.stringify(pending.request) });
      if (generation !== this.generation) return;
      host.subscriptions = host.subscriptions?.map(item => item.id !== pending.subscriptionId ? item : { ...item, marks: { ...item.marks, [pending.request.discussionId]: mark } });
      delete this.pending[key]; sessionStorage.setItem(this.storage, JSON.stringify(this.pending));
    } catch (error) {
      if (generation === this.generation) { this.errors[key] = error.message; if ([400, 403, 404, 409].includes(error.status)) { delete this.pending[key]; sessionStorage.setItem(this.storage, JSON.stringify(this.pending)); void host.load(); } }
    } finally { if (generation === this.generation) { this.running.delete(key); host.requestUpdate(); } }
  }
  render(item, discussion, showButton = true) {
    const key = item.id + ':' + discussion.id, closed = item.marks[discussion.id]?.state === 'Done';
    return html`${showButton || this.pending[key] ? html`<button @click=${() => this.pending[key] ? this.send(key) : this.set(item, discussion, closed ? 'New' : 'Done')} ?disabled=${this.running.has(key) || !this.host.fresh(item)}>${icon(closed ? 'undo' : 'check_circle')}${this.running.has(key) ? 'Сохраняем…' : this.pending[key] ? 'Проверить локальное действие' : closed ? 'Вернуть в открытые' : 'Закрыть у нас'}</button>` : nothing}
      ${this.errors[key] ? html`<p class="error" role="alert">${this.errors[key]}</p>` : nothing}`;
  }
}
