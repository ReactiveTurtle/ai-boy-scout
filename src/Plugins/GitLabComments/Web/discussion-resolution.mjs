import { html, nothing, icon } from '../../UI/sdk.mjs';

const waiting = state => ['Preparing', 'Started', 'Unknown', 'AwaitingDecision', 'AwaitingDelivery', 'ReadyToRetry', 'Deferred'].includes(state);
const labels = { Preparing: 'Подготовка прервана — проверьте исход', Started: 'Исход ещё не подтверждён', Unknown: 'Исход не подтверждён', AwaitingDelivery: 'Запрос решения не доставлен', AwaitingDecision: 'Ожидается решение в AInbox', ReadyToRetry: 'Настройте доступ и подтвердите продолжение', Deferred: 'Отложено', Canceled: 'Дальнейшее действие отменено', Completed: 'GitLab подтвердил действие', Observed: 'Требуемый статус наблюдается в GitLab', Rejected: 'GitLab отклонил действие' };
export class DiscussionResolution {
  constructor(host) { this.host = host; this.pending = null; this.error = ''; this.errorKey = ''; this.running = false; this.runningKey = ''; this.generation = 0; }
  get key() { return `todograph:gitlab-resolution:v1:${this.host.scopeAddress}`; }
  reset() {
    this.error = ''; this.errorKey = ''; this.running = false; this.runningKey = ''; this.generation++;
    try {
      this.pending = JSON.parse(sessionStorage.getItem(this.key) ?? 'null');
      if (this.pending && (!/^[0-9a-f-]{36}$/i.test(this.pending.subscriptionId ?? '') || !/^[0-9a-f-]{36}$/i.test(this.pending.request?.requestId ?? '') || typeof this.pending.request.discussionId !== 'string')) throw new Error('Invalid intent');
    } catch { this.pending = { invalid: true }; this.error = 'Запись действия недоступна. Проверьте серверную историю; новое действие заблокировано.'; }
  }
  save() {
    try { if (this.pending) sessionStorage.setItem(this.key, JSON.stringify(this.pending)); else sessionStorage.removeItem(this.key); return true; }
    catch { this.error = 'Не удалось сохранить исходный RequestId. Новое действие не отправлено.'; this.host.requestUpdate(); return false; }
  }
  observe() {
    if (!this.pending || this.pending.invalid) return;
    const item = [...(this.host.subscriptions ?? []), ...this.host.previousSubscriptions].find(item => item.id === this.pending.subscriptionId);
    const receipt = item?.resolutions?.find(r => r.requestId === this.pending.request.requestId);
    if (receipt && JSON.stringify(receipt.request) === JSON.stringify(this.pending.request)) { this.pending = null; this.save(); }
  }
  async start(item, discussion, resolved) {
    const host = this.host;
    if (this.running || host.busy || host.loading || this.pending || !host.worktree?.isCurrent || !host.fresh(item) || discussion.resolved === null || discussion.resolved === resolved) return;
    if ((item.resolutions ?? []).some(r => r.request.discussionId === discussion.id && waiting(r.state))) { this.errorKey = item.id + ':' + discussion.id; this.error = 'Продолжите исходное ожидающее действие в этой карточке.'; host.requestUpdate(); return; }
    if (!confirm(`${resolved ? 'Закрыть' : 'Переоткрыть'} только это обсуждение в GitLab? Локальная отметка не изменится; ответ не публикуется. ${!host.connection?.allowResolveDiscussions ? 'Сейчас разрешение не включено: будет сохранено ожидание настройки через AInbox, без PUT.' : 'Будет выполнен один запрос от аккаунта настроенного токена.'}`)) return;
    this.errorKey = item.id + ':' + discussion.id;
    this.pending = { subscriptionId: item.id, request: { requestId: crypto.randomUUID(), discussionId: discussion.id, expectedVersion: discussion.version,
      expectedBinding: item.reviewBinding, directory: host.worktree.directory, expectedWorktreeRevision: host.worktree.revision,
      expectedConnectionRevision: host.connection.revision, expectedResolved: discussion.resolved, resolved } };
    if (this.save()) await this.send(); else this.pending = null;
  }
  async send() {
    const host = this.host, pending = this.pending;
    if (!pending || pending.invalid || host.busy || host.loading) return;
    await this.perform(`subscriptions/${pending.subscriptionId}/resolutions`, pending.request, pending.subscriptionId + ':' + pending.request.discussionId);
  }
  async control(item, receipt, action, optionId) {
    if (action === 'resume' && !confirm(`Подтвердить продолжение: ${receipt.request.resolved ? 'закрыть' : 'переоткрыть'} это обсуждение в GitLab с текущей настройкой подключения? MR и редакция обсуждения будут проверены заново.`)) return;
    if (action === 'cancel' && !confirm('Отменить дальнейшее действие? Уже выполненное изменение в GitLab не отменяется. Неподтверждённый PUT не повторится.')) return;
    await this.perform(`subscriptions/${item.id}/resolutions/${receipt.requestId}/control`, { action, optionId: optionId ?? null, expectedConnectionRevision: action === 'resume' ? this.host.connection.revision : null }, item.id + ':' + receipt.request.discussionId);
  }
  async perform(path, body, key) {
    const host = this.host; if (this.running || host.busy || host.loading) return;
    const address = host.scopeAddress, generation = this.generation; this.running = true; this.runningKey = key; this.errorKey = key; this.error = ''; host.requestUpdate();
    try {
      const receipt = await host.request(path, { method: 'POST', body: JSON.stringify(body) });
      if (address !== host.scopeAddress || generation !== this.generation || !host.isConnected) return;
      if (['Completed', 'Observed'].includes(receipt.state)) {
        const open = { ...host.resolvedOpen }; delete open[key]; host.resolvedOpen = open;
        await host.request(`subscriptions/${path.split('/')[1]}/sync`, { method: 'POST' });
      }
      await host.load();
    } catch (error) {
      if (address === host.scopeAddress && generation === this.generation && host.isConnected) {
        this.error = error.message; await host.load();
        if (this.pending && [400, 403, 404, 409].includes(error.status)) {
          const exists = [...(host.subscriptions ?? []), ...host.previousSubscriptions].some(item => item.resolutions?.some(r => r.requestId === this.pending.request.requestId));
          if (!exists) { this.pending = null; this.save(); }
        }
      }
    } finally { if (address === host.scopeAddress && generation === this.generation) { this.running = false; this.runningKey = ''; host.requestUpdate(); } }
  }
  action(item, discussion, historical = false) {
    if (historical || discussion.resolved === null) return nothing;
    const blocked = (item.resolutions ?? []).some(r => r.request.discussionId === discussion.id && waiting(r.state));
    return html`<button title="Меняет статус только в GitLab; локальная отметка сохранится" @click=${() => this.start(item, discussion, !discussion.resolved)} ?disabled=${this.running || this.host.busy || this.host.loading || blocked || !!this.pending || !this.host.fresh(item)}>${icon(discussion.resolved ? 'restart_alt' : 'task_alt')}${discussion.resolved ? 'Переоткрыть в GitLab…' : 'Закрыть в GitLab…'}</button>`;
  }
  render(item, discussion, historical, showAction = true) {
    if (historical) return nothing;
    const host = this.host, records = (item.resolutions ?? []).filter(r => r.request.discussionId === discussion.id), latest = records.at(-1);
    const pending = this.pending?.subscriptionId === item.id && this.pending?.request?.discussionId === discussion.id;
    const key = item.id + ':' + discussion.id, ownError = this.errorKey === key && this.error, ownRunning = this.runningKey === key;
    const disabled = this.running || host.busy || host.loading;
    if (!showAction && !latest && !pending && !ownError) return nothing;
    return html`<section class="discussion-resolution" aria-label=${`Закрытие обсуждения ${discussion.id}`} aria-busy=${ownRunning}>
      ${ownRunning ? html`<div class="preloader" role="status" aria-label="Действие с обсуждением GitLab">Проверяем исходное действие</div>` : nothing}
      ${showAction ? this.action(item, discussion) : nothing}
      ${latest ? html`<div class=${waiting(latest.state) ? 'attention' : 'hint'} role="status"><strong>${labels[latest.state] ?? latest.state}</strong><span> · ${new Date(latest.createdAt).toLocaleString('ru-RU')}</span>${latest.error ? html`<p>${latest.error}</p>` : nothing}${latest.deliveryError ? html`<p>${latest.deliveryError}</p>` : nothing}
        ${latest.inboxId ? html`<p>Запрос AInbox №${latest.inboxId}</p>` : nothing}
        ${['AwaitingDecision', 'AwaitingDelivery'].includes(latest.state) ? html`<div class="actions"><button @click=${() => this.control(item, latest, 'check')} ?disabled=${disabled}>Проверить доставку и решение</button>
          <button @click=${() => host.editConnection()} ?disabled=${disabled}>Настроить доступ проекта</button>
          ${latest.state === 'AwaitingDecision' ? html`<button @click=${() => this.control(item, latest, 'choice', 'configure')} ?disabled=${disabled}>Настроить и продолжить</button><button @click=${() => this.control(item, latest, 'choice', 'defer')} ?disabled=${disabled}>Отложить</button><button @click=${() => this.control(item, latest, 'choice', 'cancel')} ?disabled=${disabled}>Отменить</button>` : nothing}</div>` : nothing}
        ${['ReadyToRetry', 'Deferred'].includes(latest.state) ? html`<div class="actions"><button @click=${() => host.editConnection()} ?disabled=${disabled}>Настроить доступ проекта</button><button @click=${() => this.control(item, latest, 'resume')} ?disabled=${disabled}>Подтвердить продолжение…</button></div>` : nothing}
        ${['Preparing', 'Started', 'Unknown'].includes(latest.state) ? html`<button @click=${() => this.control(item, latest, 'check')} ?disabled=${disabled}>Проверить статус без повтора PUT</button>` : nothing}
        ${waiting(latest.state) ? html`<button @click=${() => this.control(item, latest, 'cancel')} ?disabled=${disabled}>Отменить дальнейшее действие…</button>` : nothing}
        <details><summary>Адрес исходного действия</summary><code>${latest.requestId}</code><p>${latest.request.resolved ? 'Закрытие' : 'Переоткрытие'} · локальный статус не меняется</p></details></div>` : nothing}
      ${pending ? html`<p class="attention">Исходная отправка сохранена; новый RequestId не создаётся.</p><button @click=${() => this.send()} ?disabled=${disabled}>Проверить исходное действие обсуждения</button>` : nothing}
      ${ownError ? html`<p class="error" role="alert">${ownError}</p>` : nothing}
    </section>`;
  }
  history(item, discussion) {
    const records = (item.resolutions ?? []).filter(r => r.request.discussionId === discussion.id);
    return records.length ? html`<details><summary>История действий в GitLab · ${records.length}</summary>${records.map(receipt => html`<p class="hint">${receipt.request.resolved ? 'Закрытие' : 'Переоткрытие'} · ${labels[receipt.state] ?? receipt.state} · ${new Date(receipt.createdAt).toLocaleString('ru-RU')}<br><code>${receipt.requestId}</code></p>`)}</details>` : nothing;
  }
  panel() {
    const host = this.host;
    const previous = host.previousSubscriptions.flatMap(item => (item.resolutions ?? []).filter(r => waiting(r.state)).map(receipt => ({ item, receipt })));
    return html`${this.pending?.invalid ? html`<p class="error" role="alert">${this.error} Проверьте сохранённые действия обсуждений; повреждённая запись вкладки не была отправлена повторно.</p>` : nothing}
      ${previous.length ? html`<section class="attention" aria-label="Ожидающие действия прежних MR"><strong>Есть ожидающие действия прежнего MR</strong><p>История сохранена. Для продолжения откройте исходный worktree с прежней привязкой; действия не переносятся в другую ветку.</p>
        ${previous.map(({ item, receipt }) => html`<p><a href=${`${item.url}#note_${item.snapshot?.discussions.find(d => d.id === receipt.request.discussionId)?.notes[0]?.id ?? ''}`} target="_blank" rel="noopener noreferrer">!${item.snapshot?.iid} · ${receipt.request.discussionId}</a> — ${labels[receipt.state]} · <code>${receipt.requestId}</code></p><div class="actions"><button @click=${() => this.control(item, receipt, 'check')} ?disabled=${this.running}>Проверить исходный статус</button><button @click=${() => this.control(item, receipt, 'cancel')} ?disabled=${this.running}>Отменить дальнейшее действие…</button></div>`)}</section>` : nothing}`;
  }
}
