import { html, nothing, icon } from '../../UI/sdk.mjs';
const states = { Preview: 'Состав подготовлен', Queued: 'В очереди', Running: 'ИИ разбирает обсуждения', Completed: 'Прогон завершён', Stopped: 'Оставшаяся очередь остановлена', Stale: 'Контекст изменился — нужен новый состав' };
export class ReviewBatches {
  constructor(host) { this.host = host; this.mode = 'WithoutCurrent'; this.busy = false; this.error = ''; this.pending = null; this.generation = 0; this.opened = false; }
  get key() { return `todograph:gitlab-batch:v1:${this.host.scopeAddress}`; }
  reset() {
    this.generation++; this.busy = false; this.error = ''; this.opened = false;
    try { this.pending = JSON.parse(sessionStorage.getItem(this.key) ?? 'null'); if (this.pending && !/^[0-9a-f-]{36}$/i.test(this.pending.request?.requestId ?? '')) throw new Error('Invalid preview'); }
    catch { this.pending = { invalid: true }; this.error = 'Запись состава недоступна. Проверьте сохранённые прогоны; новый запуск не создаётся.'; }
  }
  async open() {
    this.opened = true; this.host.requestUpdate(); await this.host.updateComplete;
    this.host.renderRoot.querySelector('.batch-review h3')?.focus();
  }
  summary(item) {
    const batch = (item.batches ?? []).at(-1);
    if (!batch) return nothing;
    return html`<span class="hint" role="status">${states[batch.state] ?? batch.state} · ${batch.items.filter(i => ['Completed', 'Failed', 'Skipped'].includes(i.state)).length} из ${batch.items.length}</span>`;
  }
  async preview(item) {
    const host = this.host; if (this.busy || this.pending || !host.model || host.loading || !host.fresh(item)) return;
    this.pending = { subscriptionId: item.id, request: { requestId: crypto.randomUUID(), directory: host.worktree.directory, expectedWorktreeRevision: host.worktree.revision,
      expectedBinding: item.reviewBinding, model: host.model, variant: host.variant || null, mode: this.mode } };
    try { sessionStorage.setItem(this.key, JSON.stringify(this.pending)); } catch { this.pending = null; this.error = 'Не удалось сохранить RequestId состава. Ничего не запущено.'; host.requestUpdate(); return; }
    await this.checkPreview();
  }
  async checkPreview() {
    if (!this.pending || this.pending.invalid) return;
    const pending = this.pending;
    await this.perform(`subscriptions/${pending.subscriptionId}/batches/preview`, pending.request);
  }
  async control(item, batch, action) {
    if (action === 'start' && !confirm(`Запустить ${batch.items.length} отдельных ИИ-разборов моделью ${batch.request.model}${batch.request.variant ? ' · ' + batch.request.variant : ''}? Возможна оплата каждого обращения провайдеру. Код, ответы и resolve автоматически не выполняются.`)) return;
    if (action === 'stop' && !confirm('Остановить оставшуюся очередь? Уже начатый разбор может завершиться; его сессия и результат сохранятся.')) return;
    this.opened = true; // Keep the addressed result visible after a recovered active run stops.
    await this.perform(`subscriptions/${item.id}/batches/${batch.id}/control`, { action });
  }
  async perform(path, body) {
    const host = this.host; if (this.busy || host.loading) return;
    const generation = this.generation, address = host.scopeAddress; this.busy = true; this.error = ''; host.requestUpdate();
    try {
      const result = await host.request(path, { method: 'POST', body: JSON.stringify(body) });
      if (generation !== this.generation || address !== host.scopeAddress || !host.isConnected) return;
      if (this.pending && result.id === this.pending.request.requestId) { this.pending = null; sessionStorage.removeItem(this.key); }
      await host.load();
    } catch (error) {
      if (generation === this.generation && address === host.scopeAddress) {
        this.error = error.message;
        if (this.pending && [400, 403, 404, 409].includes(error.status)) {
          await host.load();
          const item = [...(host.subscriptions ?? []), ...host.previousSubscriptions].find(i => i.id === this.pending?.subscriptionId);
          if (item && !(item.batches ?? []).some(b => b.id === this.pending?.request?.requestId)) { this.pending = null; sessionStorage.removeItem(this.key); }
        }
      }
    }
    finally { if (generation === this.generation && address === host.scopeAddress) { this.busy = false; host.requestUpdate(); } }
  }
  render(item) {
    const host = this.host, batch = (item.batches ?? []).at(-1), active = (item.batches ?? []).some(b => ['Queued', 'Running'].includes(b.state));
    const mustShow = this.busy || this.pending || this.error || active || batch?.state === 'Preview' || batch?.error;
    if (!this.opened && !mustShow) return nothing;
    const done = batch?.items.filter(i => ['Completed', 'Failed', 'Skipped'].includes(i.state)).length ?? 0;
    const errors = batch?.items.filter(i => i.state === 'Failed').length ?? 0;
    return html`<section class="batch-review" aria-label="Массовый разбор MR" aria-busy=${this.busy}>
      <div class="batch-heading"><h3 tabindex="-1">Массовый разбор</h3>${!mustShow ? html`<button @click=${() => { this.opened = false; host.requestUpdate(); host.renderRoot.querySelector('.review-primary-actions button')?.focus(); }}>Закрыть подготовку</button>` : nothing}</div>
      <div class="batch-toolbar"><label>Состав<select aria-label="Состав массового разбора" .value=${this.mode} @change=${event => { this.mode = event.target.value; host.requestUpdate(); }} ?disabled=${this.busy || active}><option value="WithoutCurrent">Без актуального разбора</option><option value="All">Все обсуждения</option></select></label>
        <button @click=${() => this.preview(item)} ?disabled=${this.busy || active || !!this.pending || !host.model || !host.fresh(item)}>Посмотреть состав</button></div>
      <p class="hint">${host.model ? `${host.model}${host.variant ? ' · ' + host.variant : ''}` : 'Выберите модель в настройке выше.'} · Каждый разбор может оплачиваться провайдеру. Просмотр состава ничего не запускает.</p>
      ${this.busy ? html`<div class="preloader" role="status" aria-label="Подготовка массового разбора">Проверяем исходный состав</div>` : nothing}
      ${this.error ? html`<p class="error" role="alert">${this.error}</p>` : nothing}
      ${this.pending && !this.pending.invalid ? html`<button @click=${() => this.checkPreview()} ?disabled=${this.busy}>Проверить исходный состав</button>` : nothing}
      ${batch ? html`<div class="batch-progress" role="status"><strong>${states[batch.state] ?? batch.state}</strong><span>${batch.state === 'Preview' ? `${batch.items.length} к запуску · ${batch.skipped} пропущено из ${batch.total}` : `${done} из ${batch.items.length} завершено${errors ? ` · ошибок: ${errors}` : ''}`}</span></div>
        ${batch.error ? html`<p class="attention">${batch.error}</p>` : nothing}
        ${batch.state === 'Preview' ? html`<p class="hint">Зафиксированная модель: ${batch.request.model}${batch.request.variant ? ' · ' + batch.request.variant : ''}. Уже выполняющиеся и неподтверждённые разборы не дублируются.</p><button class="primary" @click=${() => this.control(item, batch, 'start')} ?disabled=${this.busy || !!batch.error || !batch.items.length}>Запустить ${batch.items.length} разборов…</button><button @click=${() => this.control(item, batch, 'stop')} ?disabled=${this.busy}>Отменить состав</button>` : nothing}
        ${['Queued', 'Running'].includes(batch.state) ? html`<button @click=${() => this.control(item, batch, 'stop')} ?disabled=${this.busy}>Остановить оставшуюся очередь…</button>` : nothing}
        <section class="batch-items" aria-label="Состав и результаты прогона"><h4>Состав и результаты прогона</h4><ul>${batch.items.map(i => {
          const job = item.reviews.find(j => j.id === i.request.requestId);
          return html`<li><a href=${`${item.url}#note_${item.snapshot.discussions.find(d => d.id === i.request.discussionId)?.notes[0]?.id ?? ''}`} target="_blank" rel="noopener noreferrer">${i.request.discussionId}</a> · ${{ Queued: 'ожидает', Submitting: 'регистрируется', Admitted: 'разбирается', Completed: 'разобрано', Failed: 'ошибка', Skipped: 'пропущено' }[i.state] ?? i.state}${job ? ` · ${job.recommendation?.reason ?? job.status}` : ''}${i.error ? html`<p class="error">${i.error}</p>` : nothing}</li>`;
        })}</ul></section>` : nothing}
    </section>`;
  }
}
