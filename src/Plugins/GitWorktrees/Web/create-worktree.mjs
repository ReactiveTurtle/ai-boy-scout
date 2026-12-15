import { PluginWidget, html, nothing, icon } from '../../UI/sdk.mjs';
import { css, unsafeCSS } from 'lit';
import styles from './styles.scss';
import '../../UI/ai-profile.mjs';

export class CreateWorktree extends PluginWidget {
  static styles = [PluginWidget.styles, css`${unsafeCSS(styles)}`];
  static properties = { ...PluginWidget.properties, branches: { state: true }, mode: { state: true }, branch: { state: true }, folder: { state: true }, reference: { state: true }, created: { state: true }, loading: { state: true },
    models: { state: true }, model: { state: true }, variant: { state: true }, modelsLoading: { state: true }, modelsError: { state: true }, description: { state: true }, answer: { state: true }, clarification: { state: true }, dialogOpen: { state: true }, creationState: { state: true }, checkingCreation: { state: true }, recoveringCreation: { state: true } };
  constructor() {
    super(); this.pluginId = 'git-worktrees'; this.branches = []; this.mode = 'new'; this.branch = ''; this.folder = ''; this.reference = ''; this.created = null; this.loading = false;
    this.models = []; this.model = ''; this.variant = ''; this.modelsLoading = false; this.modelsError = ''; this.description = ''; this.answer = ''; this.clarification = null; this.lastOutcome = null; this.confirmedKind = null; this.dialogOpen = false; this.loadSequence = 0;
    this.creationState = null; this.checkingCreation = false; this.recoveringCreation = false;
    this.onCompletion = event => {
      if (event.detail.key !== this.key) return;
      try {
        const pending = JSON.parse(sessionStorage.getItem(this.key) ?? 'null');
        if (pending && pending.body?.requestId !== event.detail.requestId) return;
        const draft = JSON.parse(sessionStorage.getItem(this.draftKey) ?? '{}');
        if (!pending && draft.lastOutcome && draft.lastOutcome.requestId !== event.detail.requestId) return;
        this.pending = pending;
        if (!pending) { this.restoreDraft(); this.restoreProfile(); if (event.detail.error && !draft.lastOutcome) this.error = event.detail.error; void this.restoreDialog(); }
        else if (event.detail.error) this.error = event.detail.error;
      } catch { this.error = 'Не удалось восстановить исходный результат. Проверьте сохранённый RequestId.'; }
    };
  }
  connectedCallback() { super.connectedCallback(); window.addEventListener('todograph-worktree-completed', this.onCompletion); }
  disconnectedCallback() { window.removeEventListener('todograph-worktree-completed', this.onCompletion); super.disconnectedCallback(); }
  async restoreDialog() {
    const address = this.draftKey; await this.updateComplete;
    if (!this.isConnected || this.draftKey !== address) return;
    const dialog = this.renderRoot.querySelector('dialog');
    if (this.dialogOpen && !dialog.open) dialog.showModal(); else if (!this.dialogOpen && dialog.open) dialog.close();
  }
  get draftKey() { return this.key + ':ai-draft'; }
  get key() { return super.key + (this.context?.creationBinding?.bindingId ? ':binding:' + this.context.creationBinding.bindingId : ''); }
  // Public worktree-create-ui-v1. Input is data, never authority or an instruction to execute.
  async openWorktreeCreation(input) {
    if (!input || !/^[0-9a-f-]{36}$/i.test(input.bindingId ?? '') || !/^[a-z][a-z0-9-]{1,63}$/.test(input.consumerId ?? '') || typeof input.consumerContract !== 'string' || typeof input.description !== 'string' || input.description.length > 8000) throw new Error('Некорректный публичный контекст создания.');
    this.context = { ...this.context, creationBinding: { ...input } };
    await this.updateComplete;
    this.restoreDraft();
    if (!this.pending && input.nativeRequestId && !this.lastOutcome && !input.previousRequestId) {
      const state = await this.request(`creation-ui/results/${encodeURIComponent(input.nativeRequestId)}`);
      if (state.state !== 'Completed') {
        this.pending = { invalid: true, body: { requestId: input.nativeRequestId } };
        this.error = 'Исходная операция сохранена, но черновик этой вкладки недоступен. Новое создание не запускается. Проверьте исходный RequestId и результат у владельца.';
      }
    }
    if (!this.pending && !this.description && !this.lastOutcome) { this.description = input.description; this.storeDraft(); }
    if (!this.pending && !this.clarification && input.previousRequestId) {
      const state = await this.request(`creation-ui/results/${encodeURIComponent(input.previousRequestId)}`);
      if (state.requestId !== input.previousRequestId || state.state !== 'Completed' || state.result?.kind !== 'Question') throw new Error('Исходное уточнение владельца не подтверждено.');
      this.clarification = { requestId: state.requestId, result: state.result }; this.storeDraft();
    }
    await this.open();
  }
  restoreDraft() {
    this.description = ''; this.answer = ''; this.clarification = null; this.created = null; this.lastOutcome = null; this.dialogOpen = false;
    try {
      const draft = JSON.parse(sessionStorage.getItem(this.draftKey) ?? 'null');
      if (draft) {
        if (typeof draft.description !== 'string' || typeof draft.answer !== 'string' || draft.clarification && (!/^[0-9a-f-]{36}$/i.test(draft.clarification.requestId ?? '') || draft.clarification.result?.kind !== 'Question')) throw new Error('Invalid draft');
        this.description = draft.description; this.answer = draft.answer; this.clarification = draft.clarification;
        if (draft.created?.directory) this.created = draft.created;
        this.dialogOpen = draft.dialogOpen === true;
        this.lastOutcome = draft.lastOutcome ?? null;
        if (this.lastOutcome?.result?.kind === 'Failed') this.error = this.lastOutcome.result.error + ' Git-создание не запускалось.';
        else if (this.lastOutcome?.result?.kind === 'Question') this.notice = 'ИИ уточняет базу. Worktree ещё не создавался.';
        else if (this.lastOutcome?.result?.kind === 'Created') this.notice = 'Worktree создан. Новая ветка без upstream/tracking; push не выполнялся.';
        else if (this.lastOutcome?.result?.kind === 'CreatedManual') this.notice = this.lastOutcome.mode === 'existing'
          ? 'Worktree создан. Tracking существующей ветки сохранён; push не выполнялся.' : 'Worktree создан. Новая ветка без upstream/tracking; push не выполнялся.';
      }
    } catch { this.error = 'Не удалось восстановить описание/уточнение. Исходное действие не повторяется; проверьте сохранённый RequestId.'; }
  }
  storeDraft(key = this.draftKey, value = {}) {
    sessionStorage.setItem(key, JSON.stringify({ description: this.description, answer: this.answer, clarification: this.clarification, created: this.created, lastOutcome: this.lastOutcome, dialogOpen: this.dialogOpen, ...value }));
  }
  edit(field, value) { this[field] = value; try { this.storeDraft(); } catch { this.error = 'Черновик не сохранён в этой вкладке. Действие не отправлено.'; } }
  restoreProfile() {
    if (this.clarification) {
      const profile = { model: this.clarification.result.model, variant: this.clarification.result.variant ?? '' };
      Object.assign(this, profile);
      const available = this.models.find(model => model.id === profile.model);
      if (!available || profile.variant && !available.variants.includes(profile.variant)) this.modelsError = 'Исходная модель или режим уточнения недоступны. Они не подменены; повторите загрузку или начните заново.';
      return;
    }
    this.renderRoot.querySelector('tg-ai-profile')?.emit();
  }
  profileChanged(event) { this.models = event.detail.models; this.model = event.detail.ready ? event.detail.model : ''; this.variant = event.detail.variant; this.modelsLoading = event.detail.loading; this.modelsError = event.detail.error; }
  async load() {
    const revision = this.revision, sequence = ++this.loadSequence;
    if (this.draftAddress !== this.draftKey) {
      this.draftAddress = this.draftKey; this.creationState = null; this.restoreDraft(); this.branches = []; this.models = []; this.branch = ''; this.folder = ''; this.reference = '';
      void this.restoreDialog();
    }
    const current = () => revision === this.revision && sequence === this.loadSequence;
    this.loading = true;
    await Promise.allSettled([
      (async () => {
        try {
          const branches = await this.request('branches');
          if (current()) { this.branches = branches; if (!branches.some(row => row.reference === this.reference)) this.reference = branches.find(row => row.reference === 'refs/heads/main')?.reference ?? branches[0]?.reference ?? ''; }
        } catch (error) { if (current()) { this.branches = []; this.error = error.message; } }
        finally { if (current()) this.loading = false; }
      })(),
    ]);
  }
  async open() {
    this.dialogOpen = true;
    try { this.storeDraft(); } catch { this.error = 'Не удалось сохранить состояние диалога. Проверьте доступность хранилища вкладки.'; }
    await this.updateComplete; const dialog = this.renderRoot.querySelector('dialog'); if (!dialog.open) dialog.showModal(); void this.load();
  }
  closeDialog(event) {
    // A bound consumer persisted the original operation before submit. Closing only
    // this dialog must not block independent task navigation or cancel/replay Git.
    if (this.busy && !this.context.creationBinding) { event?.preventDefault(); return; }
    this.dialogOpen = false;
    try { this.storeDraft(); } catch { this.error = 'Не удалось сохранить закрытие диалога; Git-действий не было.'; }
    this.renderRoot.querySelector('dialog')?.close();
  }
  get selected() { return this.branches.find(row => row.reference === this.reference); }
  changed(kind = 'git') {
    // A question/known model failure changed no Git. Refreshing the catalog can remount its toolbar and close this dialog.
    if (['Question', 'Failed'].includes(this.confirmedKind)) return;
    super.changed(kind);
  }
  // Save a confirmed question/result BEFORE the generic SDK clears its pending intent.
  async request(path, init = {}) {
    const key = this.key, draftKey = this.draftKey, aiPath = this.url('create-ai'), manualPath = this.url('create');
    const body = init.method === 'POST' ? JSON.parse(init.body) : null;
    if (body?.requestId) this.completion = { key, requestId: body.requestId };
    if (body?.requestId && (path === aiPath || path === manualPath) && this.context.creationBinding) {
      const binding = this.context.creationBinding;
      const result = await super.request(this.url('creation-ui/track'), { method: 'POST', body: JSON.stringify({
        consumerId: binding.consumerId, consumerContract: binding.consumerContract,
        tracking: { requestId: body.requestId, bindingId: binding.bindingId, kind: path === aiPath ? 'ai' : 'manual', previousRequestId: body.previousRequestId ?? null, model: body.model ?? '', variant: body.variant ?? null }
      }) });
      if (result.statusCode !== 200 || result.body?.requestId !== body.requestId || result.body?.state !== 'Completed') throw new Error(result.body?.error ?? result.error ?? 'Адрес исходного действия не подтверждён. Git/ИИ не запущены; сохранён исходный RequestId.');
    }
    let receipt;
    try { receipt = await super.request(path, init); }
    catch (error) {
      if (body?.requestId && (path === aiPath || path === manualPath) && this.context.creationBinding) error.receipt = { requestId: body.requestId, state: 'Unknown' };
      throw error;
    }
    if (body?.requestId && (path === aiPath || path === manualPath) && this.context.creationBinding) {
      this.dispatchEvent(new CustomEvent('worktreecreationchange', { detail: { bindingId: this.context.creationBinding.bindingId, requestId: body.requestId, projectId: this.projectId }, bubbles: true, composed: true }));
    }
    if (init.method === 'POST' && path === aiPath) {
      if (receipt.requestId === body.requestId && receipt.state === 'Completed') {
        const result = receipt.result;
        if (!['Question', 'Created', 'Failed'].includes(result?.kind)) throw new Error('Неизвестный результат создания с ИИ. Проверьте исходный запрос.');
        const clarification = result.kind === 'Question' ? { requestId: body.requestId, result } : null;
        const lastOutcome = { requestId: body.requestId, result };
        const active = JSON.parse(sessionStorage.getItem(key) ?? 'null'), draft = JSON.parse(sessionStorage.getItem(draftKey) ?? '{}');
        // The original request can complete on a detached element after a host toolbar remount.
        // Persist ONLY to its captured address and only while that exact intent still owns the slot.
        if (active?.body?.requestId === body.requestId) sessionStorage.setItem(draftKey, JSON.stringify({ ...draft, clarification, answer: '',
          created: result.kind === 'Created' ? result : draft.created, lastOutcome, dialogOpen: result.kind === 'Created' ? false : draft.dialogOpen }));
        this.confirmedKind = result.kind;
        if (this.key === key && this.isConnected) this.restoreDraft();
      }
    }
    if (init.method === 'POST' && path === manualPath && receipt.requestId === body.requestId && receipt.state === 'Completed' && receipt.result?.directory) {
      const active = JSON.parse(sessionStorage.getItem(key) ?? 'null'), draft = JSON.parse(sessionStorage.getItem(draftKey) ?? '{}');
      if (active?.body?.requestId === body.requestId) sessionStorage.setItem(draftKey, JSON.stringify({ ...draft, clarification: null, answer: '', created: receipt.result,
        dialogOpen: false, lastOutcome: { requestId: body.requestId, mode: body.mode, result: { ...receipt.result, kind: 'CreatedManual' } } }));
      if (this.key === key && this.isConnected) this.restoreDraft();
    }
    return receipt;
  }
  async mutate(path, body, replay = false) {
    this.confirmedKind = null;
    if (!replay && !this.busy && !this.pending) {
      this.creationState = null;
      try { this.storeDraft(this.draftKey, { lastOutcome: null }); this.lastOutcome = null; }
      catch { this.error = 'Невозможно сохранить исходное действие; запрос не отправлен.'; return null; }
    }
    this.completion = null;
    const key = this.key, result = await super.mutate(path, body, replay);
    // Same-document remounts keep the original promise alive. Notify the current owner after SDK intent cleanup;
    // this is result delivery only, never another POST or a way to apply another project's response.
    if (this.completion?.key === key) window.dispatchEvent(new CustomEvent('todograph-worktree-completed', { detail: { ...this.completion, error: this.error } }));
    if (result && this.key === key && this.isConnected) {
      if (result.kind === 'Question') this.notice = 'ИИ уточняет базу. Worktree ещё не создавался.';
      else if (result.kind === 'Failed') { this.notice = ''; this.error = result.error + ' Git-создание не запускалось.'; }
      else if (result.directory) {
        this.created = result; this.notice = result.kind === 'Created' || this.mode === 'new'
          ? 'Worktree создан. Новая ветка без upstream/tracking; push не выполнялся.' : 'Worktree создан. Tracking существующей ветки сохранён; push не выполнялся.';
        this.renderRoot.querySelector('dialog')?.close();
      }
    }
    return result;
  }
  async createAi() {
    if (this.busy || this.pending || this.modelsLoading || this.modelsError || !this.model || !(this.clarification ? this.answer : this.description).trim()) return;
    try { this.storeDraft(); } catch { this.error = 'Не удалось сохранить описание и RequestId; ИИ не запущен.'; return; }
    await this.mutate('create-ai', { description: (this.clarification ? this.answer : this.description).trim(), model: this.model, variant: this.variant || null, previousRequestId: this.clarification?.requestId ?? null });
  }
  startOver() {
    if (this.busy || this.pending) return;
    try { this.storeDraft(this.draftKey, { clarification: null, answer: '', lastOutcome: null }); this.clarification = null; this.answer = ''; this.lastOutcome = null; this.error = ''; this.notice = ''; this.modelsError = ''; this.restoreProfile(); }
    catch { this.error = 'Не удалось закрыть уточнение. Сохранённый вопрос остаётся доступен.'; }
  }
  async create() {
    const branch = this.mode === 'new' ? this.branch.trim() : this.selected?.name;
    if (!branch || !this.folder || !this.selected || this.mode === 'existing' && !this.selected.local) { this.error = 'Заполните ветку, папку и выберите подходящую базу.'; return; }
    await this.mutate('create', { mode: this.mode, branch, directoryName: this.folder, startCommit: this.selected.commit });
  }
  async inspectCreation() {
    if (this.busy || !this.pending?.body?.requestId || this.pending.invalid) return;
    const key = this.key, id = this.pending.body.requestId;
    const current = () => this.key === key && this.isConnected && this.pending?.body?.requestId === id;
    this.busy = true; this.checkingCreation = true;
    let confirmed = false;
    try {
      const state = await this.request(`creations/${id}`);
      if (current()) { this.creationState = state; confirmed = state.receipt?.requestId === id && state.receipt?.state === 'Completed'; }
    } catch (error) { if (current()) this.error = error.message; }
    finally { this.busy = false; this.checkingCreation = false; }
    // Historical exact replay adopts only the durable original receipt; it does
    // not invent a new model request or rewrite the failed plugin journal.
    if (confirmed && current()) await this.mutate('', {}, true);
  }
  async recoverCreation() {
    if (this.busy || !this.pending || !this.creationState?.canRecover) return;
    const creation = this.creationState.creation, id = this.pending.body.requestId, key = this.key;
    if (!confirm(`Восстановить исходное создание worktree?\n\n${creation.branch}\n${creation.directory}\nSHA: ${creation.startCommit}\nRequestId: ${id}\n\nБудет использована уже созданная ветка. Её SHA не меняется, существующая папка не перезаписывается. Исходная ошибка останется в истории.`)) return;
    const current = () => this.key === key && this.isConnected && this.pending?.body?.requestId === id;
    const recoveryId = this.pending.recoveryRequestId ?? this.creationState.recoveryRequestId ?? crypto.randomUUID();
    try { this.pending = { ...this.pending, recoveryRequestId: recoveryId }; sessionStorage.setItem(key, JSON.stringify(this.pending)); }
    catch { this.error = 'RequestId восстановления не сохранён. Восстановление не отправлено.'; return; }
    this.busy = true; this.recoveringCreation = true;
    try {
      const receipt = await this.request(`creations/${id}/recover`, { method: 'POST', body: JSON.stringify({ requestId: recoveryId }) });
      if (receipt.requestId !== recoveryId || receipt.state !== 'Completed') throw new Error('Восстановление не подтверждено. Сохранён исходный RequestId восстановления.');
    } catch (error) { if (current()) this.error = error.message; }
    finally { this.busy = false; this.recoveringCreation = false; }
    if (current()) await this.inspectCreation();
  }
  creationFeedback() {
    if (this.busy) return nothing;
    if (!this.pending || this.pending.invalid) return this.messages();
    return html`<section class="creation-uncertain" aria-label="Проверка создания worktree">
      <h3>Создание не подтверждено</h3>
      <p>Git мог создать ветку или папку. Новое создание временно заблокировано, чтобы не получить дубликат.</p>
      <p class="hint">Описание и ответ сохранены. Проверка использует исходный RequestId; новый запрос не создаётся.</p>
      <div class="actions"><button class=${this.creationState?.canRecover ? '' : 'primary'} @click=${() => this.pending.outcome === 'Unknown' ? this.inspectCreation() : this.mutate('', {}, true)}>Проверить исходный запрос</button></div>
      ${this.creationState?.creation ? html`<div class="creation-recovery-plan"><p>Ветка: <code>${this.creationState.creation.branch}</code></p><p>Папка: <code>${this.creationState.creation.directory}</code></p><p class="hint">Исходный SHA: <code>${this.creationState.creation.startCommit}</code></p>
        ${this.creationState.canRecover ? html`<p>Ветка сохранилась без изменений, папки ещё нет. Можно завершить исходное создание без новой ветки.</p><button class="primary" @click=${this.recoverCreation}>Восстановить исходное создание</button>` : nothing}</div>` : nothing}
      ${this.creationState?.reason && !this.creationState.canRecover ? html`<p class="hint">${this.creationState.reason}</p>` : nothing}
      <details><summary>Технические сведения</summary><p class="hint">RequestId: <code>${this.pending.body.requestId}</code></p>${this.error ? html`<p class="hint">${this.error}</p>` : nothing}</details>
      ${this.pending.outcome === 'Unknown' ? html`<button @click=${this.acknowledgeUnknown}>Исход проверен вручную — закрыть ожидание</button>` : nothing}
    </section>`;
  }
  render() {
    const root = (this.context.repositoryPath ?? '').replaceAll('\\', '/'), slash = root.lastIndexOf('/');
    const destination = root ? root.slice(0, slash) + '/' + root.slice(slash + 1) + '-worktrees/' + this.folder : this.folder;
    const blocked = this.busy || !!this.pending;
    return html`<div class="actions"><button class="primary create-worktree" @click=${this.open} ?disabled=${this.busy}>${icon('auto_awesome')}Создать worktree</button>${this.created ? html`<a class="button" href=${`/projects/${this.projectId}/worktree?directory=${encodeURIComponent(this.created.directory)}`}>Открыть созданный worktree</a>` : nothing}</div>
      ${this.created?.baseRef ? html`<p class="path">${this.created.branch} ← ${this.created.baseRef} · ${this.created.startCommit.slice(0, 8)}</p>` : nothing}
      ${this.dialogOpen ? nothing : this.pending || this.error ? html`<div class="creation-summary" role="status">${icon('warning')}<span>Нужно проверить создание worktree</span><button @click=${this.open}>Открыть проверку</button></div>` : this.messages()}
      <dialog aria-label="Создание worktree" @cancel=${this.closeDialog}><div class="toolbar"><h2>Создать worktree с ИИ</h2><button @click=${this.closeDialog} ?disabled=${this.busy && !this.context.creationBinding}>Закрыть</button></div>
        ${this.context.creationBinding ? html`<p class="hint">Можно закрыть форму и продолжить работу. Исходная операция и её результат сохраняются; закрытие формы не означает отмену создания.</p>` : nothing}
        ${this.creationFeedback()}
        <section aria-label="Создание с ИИ" aria-busy=${this.modelsLoading || this.busy}>
          <p class="hint">Опишите задачу и зависимости. ИИ выберет базу, имя ветки и папки по локальным веткам и правилам проекта; при неоднозначности задаст вопрос. Затем приложение создаст worktree. Без fetch, upstream, push и изменения текущей копии.</p>
          <form @submit=${event => { event.preventDefault(); void this.createAi(); }}>
            <label>Задача для нового worktree<textarea aria-label="Задача для нового worktree" rows="3" maxlength="8000" .value=${this.description} @input=${event => this.edit('description', event.target.value)} ?disabled=${blocked || !!this.clarification}></textarea></label>
            ${this.clarification ? html`<div class="clarification"><p class="question">${this.clarification.result.question}</p><label>Ответ ИИ<textarea aria-label="Ответ на уточнение ИИ" rows="2" maxlength="8000" .value=${this.answer} @input=${event => this.edit('answer', event.target.value)} ?disabled=${blocked}></textarea></label><button type="button" @click=${this.startOver} ?disabled=${blocked}>Начать заново</button></div>` : nothing}
            <tg-ai-profile .address=${{ projectId: this.projectId, pluginId: this.pluginId, purpose: 'create-worktree', legacyPurpose: 'plugin:worktree-create' }} .pinned=${this.clarification ? { model: this.clarification.result.model, variant: this.clarification.result.variant ?? '' } : null} modelLabel="Модель создания worktree" variantLabel="Режим создания worktree" .disabled=${blocked} @profilechange=${this.profileChanged}></tg-ai-profile>
            ${this.modelsLoading || this.busy ? html`<span class="preloader" role="status" aria-label=${this.checkingCreation ? 'Проверка исходного создания' : this.recoveringCreation ? 'Восстановление worktree' : this.busy ? 'ИИ подготавливает worktree' : 'Загрузка моделей ИИ'}>${this.checkingCreation ? 'Проверяем исходный запрос…' : this.recoveringCreation ? 'Достраиваем worktree из исходной ветки…' : this.busy ? 'ИИ выбирает базу и подготавливает worktree…' : 'Читаем модели ИИ…'}</span>` : nothing}
            <button class="primary" type="submit" ?disabled=${blocked || this.modelsLoading || !!this.modelsError || !this.model || !(this.clarification ? this.answer : this.description).trim()}>${this.clarification ? 'Ответить и продолжить' : 'Создать с ИИ'}</button>
          </form>
        </section>
        <details class="manual"><summary>Вручную: выбрать базу, ветку и папку</summary><section aria-label="Ручное создание worktree" aria-busy=${this.loading || this.busy}>
          ${this.loading ? html`<span class="preloader" role="status" aria-label="Загрузка веток">Читаем ветки…</span>` : nothing}
          <form @submit=${event => { event.preventDefault(); void this.create(); }}><div class="fields">
            <label>Режим<select aria-label="Режим ручного создания worktree" .value=${this.mode} @change=${event => { this.mode = event.target.value; if (this.mode === 'existing' && !this.selected?.local) this.reference = this.branches.find(row => row.local)?.reference ?? ''; }} ?disabled=${blocked}><option value="new">Новая ветка</option><option value="existing">Существующая локальная ветка</option></select></label>
            <label>${this.mode === 'new' ? 'База новой ветки' : 'Существующая ветка'}<select aria-label="База или существующая ветка" .value=${this.reference} @change=${event => this.reference = event.target.value} ?disabled=${blocked || this.loading}>${this.branches.filter(row => this.mode === 'new' || row.local).map(row => html`<option value=${row.reference}>${row.name} · ${row.commit.slice(0, 8)}</option>`)}</select></label>
            ${this.mode === 'new' ? html`<label>Новая ветка<input aria-label="Имя новой ветки" required maxlength="200" .value=${this.branch} @input=${event => { this.branch = event.target.value; if (!this.folder) this.folder = this.branch.replace(/[^\p{L}\p{N}._-]/gu, '-').slice(0, 80); }} ?disabled=${blocked}></label>` : nothing}
            <label>Имя папки<input aria-label="Имя папки worktree" required maxlength="100" .value=${this.folder} @input=${event => this.folder = event.target.value} ?disabled=${blocked}></label>
          </div><p class="path">Папка: <code>${destination || 'Укажите имя папки'}</code></p><p class="hint">${this.mode === 'existing' ? 'Занятую в другом worktree ветку Git не переключает. Существующий tracking сохраняется.' : 'Новая ветка будет без upstream/tracking.'}</p>
          <button class="primary" type="submit" ?disabled=${blocked || this.loading || !this.selected || !this.folder || this.mode === 'new' && !this.branch.trim()}>Создать</button></form>
        </section></details>
      </dialog>`;
  }
}
