import { html, nothing, icon } from '../../UI/sdk.mjs';
import { markdown } from '../../UI/markdown.mjs';

const reviewStates = { Queued: 'В очереди', Running: 'ИИ анализирует', Answered: 'Анализ готов', NeedsClarification: 'Нужно уточнение', Blocked: 'Недостаточно данных', Failed: 'Ошибка', Unknown: 'Исход не подтверждён', Stale: 'Версия устарела до запуска' };
const executionStates = { Queued: 'Поручение в очереди', CreatingChat: 'Подготовка исполнителя', Running: 'Исполнитель работает', Completed: 'Исполнитель вернул результат', Blocked: 'Исправление требует уточнения', Interrupted: 'Исполнение прервано', Failed: 'Исправление остановилось с ошибкой', Cancelled: 'Поручение остановлено', Uncertain: 'Исход исполнения не подтверждён' };
const activeExecution = job => ['Queued', 'CreatingChat', 'Running', 'Uncertain'].includes(job?.status);
const answered = job => ['Answered', 'NeedsClarification', 'Blocked'].includes(job?.status) && !!job.reply;
const guid = value => /^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(value ?? '');
const same = (a, b) => String(a ?? '').replaceAll('\\', '/').replace(/\/$/, '').toLowerCase() === String(b ?? '').replaceAll('\\', '/').replace(/\/$/, '').toLowerCase();

export class ReviewDialogue {
  constructor(host) { this.host = host; this.reset(); }
  get storage() { return `todograph:gitlab-analysis:v1:${this.host.scopeAddress}`; }
  update() { this.host.requestUpdate(); }
  reset() {
    this.generation = (this.generation ?? 0) + 1; this.submitting = false;
    this.ticket = (this.ticket ?? 0) + 1; this.items = []; this.available = null; this.reason = ''; this.loading = false; this.error = ''; this.open = {};
    this.runId = null; this.drafts = {}; this.pending = null; this.historyOpen = {};
    try {
      const saved = JSON.parse(sessionStorage.getItem(this.storage) ?? '{"drafts":{}}');
      if (!saved || typeof saved.drafts !== 'object' || Array.isArray(saved.drafts) || Object.values(saved.drafts).some(draft => !guid(draft.reviewId) || typeof draft.text !== 'string' || draft.text.length > 8000) ||
          saved.pending && (!['reply', 'fix', 'control'].includes(saved.pending.kind) || !guid(saved.pending.subscriptionId) || !guid(saved.pending.request?.requestId) ||
            saved.pending.kind !== 'control' && !same(saved.pending.request.directory, this.host.worktreeDirectory))) throw new Error('Invalid analysis draft');
      this.drafts = saved.drafts; this.pending = saved.pending ?? null;
    } catch { this.error = 'Хранилище обсуждения анализа недоступно или повреждено. Новые отправки заблокированы; проверьте историю.'; this.pending = { invalid: true }; }
  }
  save() {
    try { sessionStorage.setItem(this.storage, JSON.stringify({ drafts: this.drafts, pending: this.pending })); return true; }
    catch { this.error = 'Не удалось сохранить черновик и RequestId. Отправка не выполняется.'; this.update(); return false; }
  }
  key(item, discussion) { return item.id + ':' + discussion.id; }
  edit(item, discussion, job, text) {
    const key = this.key(item, discussion), draft = this.drafts[key];
    this.drafts = { ...this.drafts, [key]: { reviewId: draft?.reviewId ?? job.id, text } }; this.save(); this.update();
  }
  observe() {
    const pending = this.pending; if (!pending || pending.invalid || pending.kind === 'control') return;
    const item = [...(this.host.subscriptions ?? []), ...this.host.previousSubscriptions].find(item => item.id === pending.subscriptionId);
    const receipt = pending.kind === 'reply' ? item?.reviews.find(job => job.id === pending.request.requestId) : this.items.find(entry => entry.request.requestId === pending.request.requestId && entry.receipt);
    if (!receipt) return;
    if (pending.kind === 'reply' && (receipt.parentReviewId !== pending.request.parentReviewId || receipt.text !== pending.request.text || receipt.version !== pending.request.expectedVersion || receipt.binding !== pending.request.expectedBinding || receipt.model !== pending.request.model || receipt.variant !== pending.request.variant)) {
      this.error = 'Квитанция уточнения не совпала с исходным текстом/анализом. Новая отправка заблокирована.'; return;
    }
    const key = pending.subscriptionId + ':' + pending.discussionId;
    if (this.drafts[key]?.text === pending.request.text) { const drafts = { ...this.drafts }; delete drafts[key]; this.drafts = drafts; }
    this.pending = null; this.open[key] = false; this.save();
  }
  async load() {
    const host = this.host, item = host.subscriptions?.[0];
    const subscriptions = [...(host.subscriptions ?? []), ...host.previousSubscriptions];
    if (!host.worktree || !subscriptions.length) { this.items = []; this.available = null; this.observe(); return; }
    const ticket = ++this.ticket, address = host.scopeAddress; this.loading = true; this.update();
    try {
      const results = await Promise.all(subscriptions.map(async subscription => ({ subscriptionId: subscription.id,
        data: await host.request(`subscriptions/${subscription.id}/implementations?` + new URLSearchParams({ directory: host.worktree.directory, revision: host.worktree.revision })) })));
      if (ticket !== this.ticket || address !== host.scopeAddress || !host.isConnected) return;
      if (results.some(({ data }) => !Array.isArray(data.items) || typeof data.available !== 'boolean')) throw new Error('Состояние исправлений не подтверждено.');
      const data = results.find(result => result.subscriptionId === item?.id)?.data;
      this.items = results.flatMap(result => result.data.items.map(entry => ({ ...entry, subscriptionId: result.subscriptionId })));
      this.available = data?.available ?? false; this.reason = data?.reason ?? ''; this.runId = data?.runId ?? null; this.observe();
    } catch (error) { if (ticket === this.ticket && address === host.scopeAddress) { this.available = null; this.reason = error.message; } }
    finally { if (ticket === this.ticket && address === host.scopeAddress) { this.loading = false; this.update(); } }
  }
  ready(item, discussion) {
    const own = this.pending && (!item || this.pending.invalid || this.pending.subscriptionId === item.id && this.pending.discussionId === discussion.id);
    return !this.host.loading && !this.host.stale && !own && (!item || !this.host.reviewRequests.blocked(item, discussion));
  }
  async reply(item, discussion, latest) {
    if (!this.ready(item, discussion) || !this.host.model || !this.host.fresh(item)) return;
    const draft = this.drafts[this.key(item, discussion)], parent = item.reviews.find(job => job.id === (draft?.reviewId ?? latest.id));
    if (!draft?.text.trim() || !answered(parent) || !parent.isCurrent) return;
    return this.host.reviewRequests.enqueue(item, discussion, { parentReviewId: parent.id, text: draft.text, version: parent.version, binding: parent.binding });
  }
  async accept(item, discussion, latest) {
    if (this.host.codeContexts?.pendingKeys.has(this.key(item, discussion))) return;
    if (!this.ready(item, discussion) || this.available !== true || this.loading || !this.host.model || !latest.isCurrent || latest.codeContext?.isCurrent === false || latest.status !== 'Answered' || latest.recommendation?.action !== 'Fix' || !this.host.fresh(item) || this.items.some(entry => activeExecution(entry.execution))) return;
    const draft = this.drafts[this.key(item, discussion)];
    if (draft && draft.reviewId !== latest.id) { this.error = 'Черновик адресован прежнему анализу. Сначала отправьте уточнение; исправление по другому предложению не запускается.'; this.update(); return; }
    if (!confirm('Принять именно этот анализ и поручить исправление одного замечания в текущем worktree? Исполнитель может менять код и выполнять проверки. Commit, push, ответы в GitLab и resolve не разрешаются.')) return;
    this.pending = { kind: 'fix', subscriptionId: item.id, discussionId: discussion.id, request: {
      requestId: crypto.randomUUID(), reviewId: latest.id, directory: this.host.worktree.directory, expectedWorktreeRevision: this.host.worktree.revision,
      expectedWorktreeToken: this.host.worktree.token, expectedRunId: this.runId, model: this.host.model, variant: this.host.variant || null, text: draft?.text ?? '' } };
    if (this.save()) await this.submit(); else this.pending = null;
  }
  async submit() {
    const pending = this.pending, host = this.host; if (!pending || pending.invalid || this.submitting || host.loading) return;
    const address = host.scopeAddress, generation = this.generation; this.submitting = true; this.error = ''; this.update();
    try {
      const path = pending.kind === 'reply' ? 'reviews' : pending.kind === 'fix' ? 'implementations' : `implementations/${pending.assignmentId}/control`;
      const receipt = await host.request(`subscriptions/${pending.subscriptionId}/${path}`, { method: 'POST', body: JSON.stringify(pending.request) });
      if (address !== host.scopeAddress || generation !== this.generation || !host.isConnected) return;
      if (pending.kind === 'control') { if (receipt.id !== pending.assignmentId) throw new Error('Адрес управления поручением не подтверждён.'); this.pending = null; this.save(); }
      await host.load(); this.observe();
    } catch (error) {
      if (address === host.scopeAddress && generation === this.generation && host.isConnected) {
        this.error = error.message;
        // Re-read receipts before treating a validation response as a non-admission.
        await host.load();
        if ([400, 403, 404, 409].includes(error.status) && this.pending && !this.items.some(entry => entry.request.requestId === pending.request.requestId && !entry.error)) { this.pending = null; this.save(); }
      }
    } finally { if (address === host.scopeAddress && generation === this.generation) { this.submitting = false; this.update(); } }
  }
  recover(item, entry) {
    if (!this.ready()) return;
    this.pending = { kind: 'fix', subscriptionId: item.id, discussionId: entry.proposal.discussionId, request: entry.request };
    if (this.save()) void this.submit();
  }
  async control(item, discussion, job, action) {
    if (!this.ready() || action === 'stop' && !confirm('Остановить только это исправление? Уже сделанные изменения сохранятся; повтор не запускается.')) return;
    this.pending = { kind: 'control', subscriptionId: item.id, discussionId: discussion.id, assignmentId: job.id,
      request: { requestId: crypto.randomUUID(), action, expectedRevision: job.revision } };
    if (this.save()) await this.submit();
  }
  turn(job, inline = false) {
    const title = job.researchWait && job.status === 'Unknown' ? 'исследование приостановлено' : { Fix: 'нужна правка', Respond: 'есть ответ ревьюеру', Resolve: 'можно закрыть у нас', Clarify: 'нужно уточнение', Verify: 'нужна проверка' }[job.recommendation?.action];
    return html`<div class="analysis-turn" data-review-id=${job.id}>
      ${job.text ? html`<article class="analysis-human"><strong>${icon('person')}Ваше уточнение</strong>${markdown(job.text)}</article>` : nothing}
      <article class="analysis-answer"><div class="analysis-meta"><strong>${icon('auto_awesome')}ИИ · ${title ?? (job.phase === 'PreparingContext' ? 'Готовим контекст' : reviewStates[job.status] ?? job.status)}</strong></div>
         ${job.error ? html`<p class="error" role="alert">${job.error}</p>` : nothing}
          ${job.reply ? html`<div class="review-reply">${markdown(job.reply)}</div>` : nothing}
          ${job.researchWait && job.researchWait.state !== 'Completed' ? html`<p class="attention" role="status">${{ PendingDelivery: 'Нужно восстановить инструменты исследования. Обращение AInbox не подтверждено.', Waiting: 'Исследование ожидает решения в AInbox.', Deferred: 'Продолжение исследования отложено.', Cancelled: 'Продолжение исследования отменено.', Resuming: 'Проверяем исходную сессию после решения.', RetryFailed: 'После решения инструменты всё ещё недоступны. Восстановите подключение и явно продолжите исходное исследование.' }[job.researchWait.state] ?? job.researchWait.state}${job.researchWait.requestId ? html` <a href="/inbox">Обращение AInbox №${job.researchWait.requestId}</a>` : nothing}</p>${job.researchWait.deliveryError ? html`<p class="error" role="alert">${job.researchWait.deliveryError}</p>` : nothing}` : nothing}
        ${job.contextWarning ? inline ? html`<p class="hint"><strong>Ограничения анализа.</strong> ${job.contextWarning}</p>` : html`<details class="analysis-limits"><summary>Ограничения анализа</summary><p class="hint">${job.contextWarning}</p></details>` : nothing}</article>
      ${job.codeContext?.isCurrent === false ? html`<p class="attention">Код изменился после этого разбора. Его вывод относится к сохранённому контексту; перечитайте код и запустите новый анализ перед исправлением.</p>` : nothing}
    </div>`;
  }
  render(item, discussion, reviews, historical, inline = false, area = 'all') {
    if (!reviews.length) return nothing;
    const host = this.host, latest = reviews.at(-1), key = this.key(item, discussion), draft = this.drafts[key];
    const pending = this.pending?.subscriptionId === item.id && this.pending?.discussionId === discussion.id ? this.pending : null;
    const entries = this.items.filter(entry => entry.subscriptionId === item.id && entry.proposal.discussionId === discussion.id);
    const alreadyAccepted = entries.some(entry => entry.request.reviewId === latest.id && !entry.error);
    const busy = ['Queued', 'Running', 'Unknown'].includes(latest.status), editable = answered(latest) && latest.isCurrent && !historical;
    const chain = []; const seen = new Set(); let parent = latest.parentReviewId;
    while (parent && !seen.has(parent)) { seen.add(parent); const job = reviews.find(job => job.id === parent); if (!job) break; chain.unshift(job); parent = job.parentReviewId; }
    const technical = host.threadDetails[key] ? reviews.map(job => html`<div class="review-history"><p>${reviewStates[job.status] ?? job.status} · ${job.model}${job.variant ? ` · ${job.variant}` : ''} · ${new Date(job.createdAt).toLocaleString('ru-RU')}</p><p class="hint">RequestId: <code>${job.id}</code>${job.chatId ? html` · ChatId: <code>${job.chatId}</code>` : nothing} · ${job.isCurrent ? 'текущая редакция' : 'прежняя редакция'}</p>${job.id !== latest.id && !chain.some(parent => parent.id === job.id) ? this.turn(job, inline) : nothing}</div>`) : nothing;
    return html`<section class="review analysis-thread" aria-label=${`${area === 'actions' ? 'Действия ИИ' : 'Ревью ИИ'} ${discussion.id}`} aria-busy=${['Queued', 'Running'].includes(latest.status)}>
      ${area !== 'actions' ? html`
      ${!latest.isCurrent ? html`<p class="attention">Это прежняя редакция обсуждения или MR. Анализ сохранён; для текущего кода запустите новый разбор.</p>` : nothing}
      ${chain.length ? inline ? html`<button type="button" aria-expanded=${!!this.historyOpen[key]} @click=${() => { this.historyOpen[key] = !this.historyOpen[key]; this.update(); }}>Предыдущие сообщения диалога · ${chain.length}</button>${this.historyOpen[key] ? chain.map(job => this.turn(job, true)) : nothing}` : html`<details class="analysis-history" @toggle=${event => { this.historyOpen[key] = event.currentTarget.open; this.update(); }}><summary>Предыдущие сообщения диалога · ${chain.length}</summary>${this.historyOpen[key] ? chain.map(job => this.turn(job)) : nothing}</details>` : nothing}
      ${this.turn(latest, inline)}
      ${['Queued', 'Running'].includes(latest.status) ? html`<div class="preloader" role="status" aria-label="Выполняется ревью">${latest.phase === 'PreparingContext' ? 'Готовим контекст в фоне' : reviewStates[latest.status]}</div>` : nothing}
      ` : nothing}
      ${area !== 'answer' && (!historical || entries.length || pending) ? html`
        ${latest.status === 'Unknown' && latest.chatId && latest.researchWait?.state !== 'Waiting' || latest.phase === 'PreparationFailed' ? html`<button @click=${() => host.reviewRequests.check(item, latest)} ?disabled=${host.reviewRequests.busy(item, discussion)}>${latest.phase === 'PreparationFailed' ? 'Повторить подготовку' : latest.researchWait ? 'Продолжить исходное исследование' : 'Проверить исходную сессию'}</button>` : nothing}
        ${this.error ? html`<p class="error" role="alert">${this.error}</p>` : nothing}
        ${this.loading && entries.length ? html`<div class="preloader" role="status" aria-label="Загрузка исправлений">Проверяем поручение</div>` : nothing}
        ${this.reason && latest.recommendation?.action === 'Fix' ? html`<p class="hint">${this.reason}</p>` : nothing}
        ${pending ? html`<p class="attention" role="status">Исходное поручение сохранено.</p><button ?disabled=${this.submitting || host.loading || pending.invalid} @click=${() => this.submit()}>Проверить исходное действие анализа</button>` : nothing}
        ${editable ? html`<div class="analysis-actions">
             ${latest.recommendation?.action === 'Fix' ? html`<button class="primary" title="После подтверждения исполнитель исправит принятое замечание в текущем worktree. Без commit, push и GitLab write." @click=${() => this.accept(item, discussion, latest)} ?disabled=${!this.ready(item, discussion) || this.loading || host.codeContexts?.pendingKeys.has(key) || this.available !== true || !host.model || latest.status !== 'Answered' || latest.codeContext?.isCurrent === false || alreadyAccepted || entries.some(entry => activeExecution(entry.execution))}>${icon('build')}Исправить с ИИ</button>` : nothing}
             ${latest.recommendation?.replyDraft && (latest.recommendation.action === 'Respond' || host.threadDetails[key]) ? html`<button class=${latest.recommendation.action === 'Respond' ? 'primary' : ''} @click=${() => host.prepareReply(item, discussion, latest)} ?disabled=${host.loading || !!host.replyPending || latest.codeContext?.isCurrent === false}>${icon('edit_note')}Подготовить ответ в GitLab</button>` : nothing}
              ${latest.recommendation?.action === 'Resolve' && latest.codeContext?.isCurrent !== false && item.marks[discussion.id]?.state !== 'Done' ? html`<button class="primary" @click=${() => host.localStatus.set(item, discussion, 'Done')} ?disabled=${host.localStatus.running.has(key) || !host.fresh(item)}>${icon('check_circle')}Закрыть у нас</button>` : nothing}
             <button aria-label="Ответить ИИ" @click=${() => { this.open[key] = !this.open[key]; this.update(); }} aria-expanded=${!!this.open[key] || !!draft?.text}>${icon('chat')}Уточнить</button>
          ${!host.model ? html`<button @click=${() => { host.reviewConfigKey = key; }}>Выбрать модель для продолжения</button>` : nothing}
           ${latest.status !== 'Answered' ? html`<span class="hint">Сначала уточните анализ: готового предложения для принятия ещё нет.</span>` : alreadyAccepted ? html`<span class="hint">Предложение уже принято — исполнение ниже.</span>` : nothing}</div>` : nothing}
        ${latest.recommendation?.action === 'Fix' && latest.status === 'Answered' && (!latest.isCurrent || latest.codeContext?.isCurrent === false) && !historical ? html`<p class="hint">Для исправления нужен разбор текущей версии кода.</p><button @click=${() => host.reviewAction(item, discussion)} ?disabled=${busy || host.loading || host.reviewRequests.blocked(item, discussion) || !host.fresh(item)}>Обновить разбор для исправления</button>` : nothing}
        ${latest.recommendation?.action === 'Fix' && this.reason && !this.loading ? html`<button @click=${() => this.load()} ?disabled=${this.loading}>Перепроверить доступность исправления</button>` : nothing}
        ${editable && (this.open[key] || draft?.text) ? html`<section class="analysis-composer" aria-label=${`Уточнить анализ ${discussion.id}`}>
           <label>Уточнение для ИИ<textarea aria-label=${`Уточнение анализа ${discussion.id}`} maxlength="8000" rows="3" .value=${draft?.text ?? ''} @input=${event => this.edit(item, discussion, latest, event.target.value)} ?disabled=${host.reviewRequests.busy(item, discussion)}></textarea></label>
          <p class="hint">Не публикуется в GitLab и не запускает исправление кода.${draft && draft.reviewId !== latest.id ? ' Черновик адресован прежнему анализу; его адрес сохранён.' : ''}</p>
          ${draft && draft.reviewId !== latest.id ? html`<button @click=${() => { if (confirm('Сохранить текст, но явно адресовать его текущему анализу?')) { this.drafts = { ...this.drafts, [key]: { ...draft, reviewId: latest.id } }; this.save(); this.update(); } }} ?disabled=${!this.ready()}>Адресовать черновик текущему анализу</button>` : nothing}
           <button @click=${() => this.reply(item, discussion, latest)} ?disabled=${!this.ready(item, discussion) || !host.model || busy || !draft?.text.trim()}>Отправить уточнение ИИ</button></section>` : nothing}
        ${entries.map(entry => html`<section class="analysis-execution" aria-label=${`Исправление по анализу ${entry.proposal.reviewId}`}>
          <strong>${executionStates[entry.execution?.status] ?? (entry.error ? 'Исправление не запущено' : 'Принятие ещё не подтверждено')}</strong>
          ${entry.error || entry.execution?.error ? html`<p class="error" role="alert">${entry.error ?? entry.execution.error}</p>` : nothing}
           ${entry.execution?.result ? html`${markdown(entry.execution.result.summary)}${inline ? html`<section><strong>Проверки и ограничения</strong>${markdown(entry.execution.result.evidence)}</section>` : html`<details><summary>Проверки и ограничения</summary>${markdown(entry.execution.result.evidence)}</details>`}<p class="hint">Результат исполнителя не закрывает обсуждение и не меняет локальную отметку.</p>` : nothing}
          ${entry.execution && activeExecution(entry.execution) ? html`<div class="actions"><button @click=${() => this.control(item, discussion, entry.execution, 'stop')} ?disabled=${!this.ready()}>Остановить исправление</button>
            ${entry.execution.status === 'Uncertain' ? html`<button @click=${() => this.control(item, discussion, entry.execution, 'reconcile')} ?disabled=${!this.ready()}>Проверить исполнение без повтора</button>` : nothing}</div><p class="hint">Вопросы и permissions исполнителя — в штатных Входящих; принятие не отвечает на них автоматически.</p>` : nothing}
          ${!entry.receipt && !entry.error ? html`<button @click=${() => this.recover(item, entry)} ?disabled=${!this.ready()}>Проверить исходное принятие</button>` : nothing}
        </section>`)}
      ` : nothing}
      ${area !== 'answer' && host.threadDetails[key] ? inline ? html`<section class="analysis-technical"><strong>Сессии и предыдущие результаты · ${reviews.length}</strong>${technical}</section>` : html`<details class="analysis-technical"><summary>Сессии и предыдущие результаты · ${reviews.length}</summary>${technical}</details>` : nothing}
    </section>`;
  }
}
