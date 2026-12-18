import { html, nothing, icon, uiButton } from '../../UI/sdk.mjs';
import { RemovalQueueWidget, refreshQueue } from './removal-queue.mjs';
import { CreateWorktree } from './create-worktree.mjs';
import './settings.mjs';
import './archive-actions.mjs';
import { archiveRows } from './archive-model.mjs';
class RemoveWorktree extends RemovalQueueWidget {
  static properties = { ...RemovalQueueWidget.properties, removalOpen: { state: true }, removalMode: { state: true }, accessChecking: { state: true }, accessError: { state: true }, retentionDays: { state: true }, retentionError: { state: true }, deleteBranch: { state: true }, acceptedRemoval: { state: true }, archiveSelection: { state: true }, admissionChecking: { state: true }, admissionMessage: { state: true } };
  constructor() { super(); this.removalOpen = false; this.removalMode = null; this.accessChecking = false; this.accessError = ''; this.deleteBranch = false; this.branchChoiceTouched = false; }
  get job() { return (this.queueItems ?? []).find(job => ['Waiting', 'Running', 'AwaitingDecision', 'AwaitingDelivery', 'Deferred', 'Unknown'].includes(job.state) && this.sameDirectory(job.directory, this.context.tree?.path ?? '')); }
  get pausedArchive() { return this.context.tree?.available === true && this.context.tree?.exists === true && this.job?.archiveWorktree && !this.job.archive?.deletionStarted && !this.job.archive?.canRetry && !this.job.archive?.localRetry && ['AwaitingDecision', 'AwaitingDelivery', 'Deferred'].includes(this.job.state); }
  get recovering() { return this.job?.state === 'Unknown'; }
  get recoveryCanceled() { return this.recovering && this.job.recovery?.state === 'Canceled'; }
  get progressing() { return !!this.acceptedRemoval || this.job?.state === 'Running' || this.recovering && ['ApplyingDecision', 'PreparingPermanent'].includes(this.job.recovery?.state); }
  get progressPermanent() { return this.acceptedRemoval ? this.acceptedRemoval.mode === 'permanent' : this.job?.permanent === true; }
  get progressColor() { return this.acceptedRemoval?.mode === 'cancel' ? 'gray' : this.progressPermanent ? 'red' : 'yellow'; }
  get progressLabel() { return this.acceptedRemoval?.mode === 'cancel' ? 'Отменяем…' : this.job?.state === 'Running' ? this.progressPermanent ? 'Удаляем…' : 'Архивируем…' : this.recovering && this.job.recovery?.state === 'PreparingPermanent' ? 'Проверяем…' : 'Ожидаем запуска…'; }
  removalAccepted(requestId, mode) { this.acceptedRemoval = { requestId, mode, decisionId: this.job?.recovery?.decisionId ?? this.job?.archive?.decisionId, mutationId: this.job?.archive?.mutationId }; }
  get processStopPending() { return this.job?.processStops?.some(stop => stop.cancellationPending || ['AwaitingDelivery', 'AwaitingDecision', 'Executing', 'CloseRequested', 'StopRequested'].includes(stop.state)); }
  get retryReady() { return this.pausedArchive && !this.processStopPending && (this.job.state === 'Deferred' || this.job.state === 'AwaitingDecision' && !!this.job.archive?.inboxId); }
  get cleanupMissing() { return this.removalMode === 'registration'; }
  get confirmedMissing() { return this.context.tree?.exists === false && this.context.tree?.missingConfirmed === true; }
  get savedArchive() { return this.context.tree?.savedArchives?.[0]; }
  get backupReferences() {
    if (this.archiveSelection != null) return this.archiveSelection;
    const records = archiveRows(this.queueItems).filter(row => this.sameDirectory(row.path, this.context.tree?.path ?? '') && row.branch === this.context.tree?.branch && row.archive.availability?.canDelete).map(row => row.archive);
    if (this.pausedArchive) records.push(...(this.job.archive?.archives ?? []).filter(file => ['Present', 'Unverified'].includes(file.availability?.state)).map(file => ({ ...file, removalId: this.job.requestId })));
    return [...new Map(records.map(file => [file.id, { removalId: file.removalId, archiveId: file.id, ...(file.availability?.state === 'Unverified' ? { deleteCurrentVersion: file.availability.deleteCurrentVersion } : {}) }])).values()];
  }
  get canArchive() { const tree = this.context.tree; return tree?.exists === true && !tree.main && !tree.locked && !!tree.head; }
  get pathUnavailable() { return this.context.tree?.available === false || this.context.tree?.exists === false; }
  get archiveUnavailable() { return this.context.tree?.exists === true && !this.context.tree.available; }
  get canRemove() { const tree = this.context.tree; return tree && !tree.main && !tree.locked && (this.cleanupMissing ? this.confirmedMissing : tree.exists === true && !!tree.head); }
  get pendingAdmission() {
    const pending = this.pending;
    return pending && !pending.invalid && [this.url('removal-queue'), this.url('worktree-archives')].includes(pending.path) &&
      pending.body?.directory && this.sameDirectory(pending.body.directory, this.context.tree?.path ?? '') ? pending : null;
  }
  messages() {
    const pending = this.pendingAdmission;
    if (!pending) return super.messages();
    // The submit button already describes the in-flight command. A status action
    // is useful only after its response was lost, never while it is being sent.
    if (this.busy) return nothing;
    const archive = pending.path === this.url('worktree-archives');
    return html`<p class="hint" role="status">${this.admissionMessage || (archive ? 'Не удалось узнать, принято ли архивирование. Проверьте его статус; повторно отправлять команду не будем.' : 'Не удалось узнать, принято ли удаление. Проверьте его статус; повторно отправлять команду не будем.')}</p>
      ${uiButton({ label: archive ? 'Узнать статус архивирования' : 'Узнать статус удаления', variant: 'outlined', color: 'gray', busy: !!this.admissionChecking, busyLabel: 'Узнаём статус…', onClick: () => this.checkAdmissionStatus() })}`;
  }
  async checkAdmissionStatus() {
    const pending = this.pendingAdmission;
    if (!pending || this.busy || this.admissionChecking) return;
    const storageKey = this.key, project = this.projectId, head = this.context.tree?.head, branch = this.context.tree?.branch;
    const sequence = this.admissionSequence = (this.admissionSequence ?? 0) + 1;
    const current = () => this.isConnected && this.projectId === project && this.key === storageKey && this.admissionSequence === sequence &&
      this.context.tree?.head === head && this.context.tree?.branch === branch && this.pending?.path === pending.path && JSON.stringify(this.pending.body) === JSON.stringify(pending.body);
    this.admissionChecking = true; this.admissionMessage = ''; let timer;
    try {
      if (this.queueProject !== project || !this.unsubscribe) throw new Error('Наблюдение очереди недоступно. Закройте и снова откройте страницу worktree, затем проверьте статус.');
      // Reuse the owner's single-flight GET observer and wait for a read started
      // after any older in-flight response. No POST, replay, new ID or Git action.
      await Promise.race([refreshQueue(project, true), new Promise((_, reject) => { timer = setTimeout(() => reject(new Error('Очередь не ответила за 15 секунд. Проверьте соединение и попробуйте узнать статус ещё раз.')), 15000); })]);
      if (!current()) return;
      if (this.queueError || !Array.isArray(this.queueItems)) throw new Error('Не удалось прочитать очередь. Проверьте соединение и попробуйте узнать статус ещё раз.');
      const job = this.queueItems.find(job => job.requestId === pending.body.requestId);
      if (!job) { this.admissionMessage = 'Команда пока не найдена в очереди. Это ещё не подтверждает, что она не принята. Можно узнать статус ещё раз; повторно отправлять команду не будем.'; return; }
      const archive = pending.path === this.url('worktree-archives');
      if (!this.sameDirectory(job.directory, pending.body.directory) || job.branch !== pending.body.expectedBranch || job.head !== pending.body.expectedHead ||
          archive !== (job.archiveOnly === true) || !archive && (job.permanent === true) !== (pending.body.permanent === true) || (job.deleteBranch === true) !== (pending.body.deleteBranch === true))
        throw new Error('Найденное действие не совпадает с отправленной командой. Откройте очередь удаления для проверки; новую команду не отправляем.');
      // Only a matching owner record confirms admission. A missing record/error
      // retains the durable original intent, including destructive branch choice.
      sessionStorage.removeItem(storageKey);
      this.pending = null; this.error = ''; this.admissionMessage = '';
      const operation = archive ? 'Архивирование' : 'Удаление';
      this.notice = job.state === 'Completed' ? `${operation} завершено.` : job.state === 'Waiting' ? `${operation} в очереди.` : job.state === 'Running' ? `${operation} выполняется.` : job.message || `${operation} найдено. Подробности — в очереди удаления.`;
    } catch (error) { if (current()) this.admissionMessage = error.message; }
    finally { clearTimeout(timer); if (this.admissionSequence === sequence) this.admissionChecking = false; }
  }
  queueUpdated() {
    if (!this.branchChoiceTouched && this.job) this.deleteBranch = this.job.deleteBranch === true;
    if (this.removalOpen && this.removalMode === 'archive' && this.archiveSelection == null && this.queueItems !== null) this.archiveSelection = this.backupReferences;
    const accepted = this.acceptedRemoval, job = this.job;
    if (accepted && (!job || job.requestId !== accepted.requestId || ['Running', 'Waiting'].includes(job.state) ||
        job.recovery?.decisionId && job.recovery.decisionId !== accepted.decisionId || job.recovery?.state === 'Canceled' || job.archive?.decisionId && job.archive.decisionId !== accepted.decisionId ||
        accepted.mutationId && job.archive?.mutationId !== accepted.mutationId)) this.acceptedRemoval = null;
    this.publishActivity();
  }
  publishActivity() {
    this.dispatchEvent(new CustomEvent('pluginactivity', { detail: { action: 'remove-worktree', busy: this.busy && !this.pending?.path?.includes('/recovery') || this.job?.state === 'Running', needsRowSpace: !!(this.pathUnavailable || this.job || this.pending || this.error || this.notice) }, bubbles: true, composed: true }));
    this.dispatchEvent(new CustomEvent('pluginactivity', { detail: { action: 'queue-worktree-removal', busy: this.job?.state === 'Waiting' }, bubbles: true, composed: true }));
  }
  updated(changed) {
    if (changed.has('context')) {
      const before = changed.get('context');
      if (before?.projectId !== this.projectId || before?.tree?.path !== this.context.tree?.path || before?.tree?.head !== this.context.tree?.head || before?.tree?.branch !== this.context.tree?.branch) { this.closeRemoval(); this.acceptedRemoval = null; this.accessChecking = false; this.accessError = ''; this.deleteBranch = false; this.branchChoiceTouched = false; this.admissionChecking = false; this.admissionMessage = ''; }
      this.publishActivity();
    }
    super.updated(changed);
    if (['busy', 'queueItems', 'pending', 'error', 'notice'].some(key => changed.has(key))) this.publishActivity();
  }
  async openRemoval(mode = 'archive') {
    if (!this.job && !this.pending && this.pathUnavailable && !this.confirmedMissing && this.context.tree?.exists !== true) return;
    this.removalMode = this.confirmedMissing ? 'registration' : this.job?.permanent && !this.recovering ? 'permanent' : mode;
    this.archiveSelection = null;
    this.archiveSelection = mode === 'archive' && this.queueItems !== null ? this.backupReferences : null;
    if (mode === 'permanent') { this.deleteBranch = false; this.branchChoiceTouched = true; }
    this.removalOpen = true;
    await this.updateComplete;
    this.renderRoot.querySelector('dialog')?.showModal();
    if (this.removalMode === 'archive' && !this.recovering) void this.loadRetention();
  }
  async loadRetention() {
    this.retentionError = ''; const project = this.projectId;
    try { const settings = await this.request('/api/plugins/git-worktrees/settings'); if (this.projectId === project) this.retentionDays = settings.archiveRetentionDays; }
    catch (error) { if (this.projectId === project) this.retentionError = error.message; }
  }
  closeRemoval() { this.renderRoot.querySelector('dialog')?.close(); this.removalOpen = false; this.archiveSelection = null; }
  async checkAccess() {
    if (this.accessChecking || !this.projectId || !this.context.tree) return;
    const project = this.projectId, path = this.context.tree.path;
    const current = () => this.isConnected && this.projectId === project && this.context.tree?.path === path;
    this.accessChecking = true; this.accessError = '';
    try {
      await this.request('catalog/refresh', { method: 'POST', signal: AbortSignal.timeout(15000) });
      if (current()) this.changed('worktree-access'); // Read the ACK, not another refresh/sizes scan.
    } catch (error) {
      if (current()) this.accessError = error.name === 'TimeoutError' ? 'Подтверждение проверки не получено. Обновите список перед повтором.' : error.message;
    } finally { if (current()) this.accessChecking = false; }
  }
  get jobLabel() {
    return this.job?.archive?.canRetry || this.job?.archive?.localRetry ? 'Можно повторить' : this.job?.state === 'Waiting' ? `В очереди · № ${this.job.position}` : this.job?.state === 'Running' ? this.job.archiveWorktree ? 'Архивирование выполняется' : 'Удаление выполняется' : this.pausedArchive ? 'Архивирование не завершено' : this.job?.state === 'Deferred' ? 'Операция отложена' : this.job?.state === 'Unknown' ? 'Нужна проверка исхода' : this.job ? 'Нужно решение' : '';
  }
  branchChoice() {
    return this.removalMode === 'permanent' && this.context.tree?.branch ? html`<label class="branch-delete-choice"><input type="checkbox" .checked=${this.deleteBranch} ?disabled=${this.busy || !!this.pending} @change=${event => { this.branchChoiceTouched = true; this.deleteBranch = event.target.checked; }}>Удалить локальную ветку</label>` : nothing;
  }
  async requestRemoval() {
    if (this.busy || this.pending || this.acceptedRemoval || this.queueItems === null || this.queueError || this.job && (!this.pausedArchive || this.processStopPending)) return;
    const tree = this.context.tree;
    const replacements = this.archiveSelection ?? this.backupReferences;
    if (this.removalMode === 'archive' ? !this.canArchive : !this.canRemove) return;
    if (this.pausedArchive && this.removalMode === 'archive') {
      await this.cancelJob(this.job);
      if (this.error || this.pending) return;
      await refreshQueue(this.projectId, true);
    }
    const result = await this.mutate(this.removalMode === 'archive' ? 'worktree-archives' : 'removal-queue', { directory: tree.path, expectedHead: tree.head, expectedBranch: tree.branch,
      ...(this.removalMode === 'archive' ? replacements.length ? { replaceArchives: replacements } : {} :
        { ...(!this.cleanupMissing && this.deleteBranch ? { deleteBranch: true } : {}), ...(this.cleanupMissing ? { cleanupMissing: true } : { permanent: true, ...(this.pausedArchive ? { replaces: this.job.requestId } : {}) }) }) });
    if (result) { this.removalAccepted(result.requestId, this.removalMode === 'permanent' ? 'permanent' : 'archive'); this.notice = ''; this.closeRemoval(); }
    await refreshQueue(this.projectId, true); // Never reuse a GET started before this mutation.
  }
  render() {
    if(this.context.tree?.main)return nothing;
    const needsDecision = this.job && ['AwaitingDecision', 'AwaitingDelivery', 'Deferred', 'Unknown'].includes(this.job.state);
    const pathAlert = this.pathUnavailable && this.context.tree?.exists !== true && !this.job && !this.pending;
    return html`${pathAlert ? html`<tg-alert class="worktree-path-alert" tone="warning"
      .heading=${this.confirmedMissing ? 'Папка worktree отсутствует' : 'Не удалось получить доступ к папке worktree'}
      .message=${(this.confirmedMissing ? 'В Git осталась регистрация этого worktree. Если папку перенесли, сначала восстановите её адрес. Удаление регистрации сохранит ветку и историю коммитов.' : 'В Git есть регистрация этого worktree, но отсутствие папки не подтверждено. Проверьте доступ к пути и диску; очистка регистрации пока недоступна.') + (this.context.tree?.locked && this.confirmedMissing ? '\nРегистрация заблокирована Git. Сначала проверьте причину блокировки.' : '') + (this.accessError ? '\n' + this.accessError : '')}
      .actionLabel=${this.confirmedMissing ? 'Удалить регистрацию из Git…' : 'Проверить доступ'}
      busy-label="Запрашиваем проверку" .busy=${this.accessChecking}
      .disabled=${this.confirmedMissing && !!this.context.tree?.locked}
      @alertaction=${() => this.confirmedMissing ? this.openRemoval() : this.checkAccess()}></tg-alert>` : html`<div class="removal-entry">
      ${this.job && !this.pausedArchive && !this.recovering && !this.progressing ? html`<span class=${needsDecision ? 'removal-state attention-state' : 'removal-state'} role="status">${icon(needsDecision ? 'warning' : 'schedule')}${this.jobLabel}</span>` : nothing}
      ${this.progressing ? uiButton({ label: this.progressLabel, busy: true, busyLabel: this.progressLabel, allowWhileBusy: true, compact: true, color: this.progressColor, variant: 'fill-outlined', className: 'removal-trigger removal-progress', hasPopup: 'dialog', onClick: () => this.openRemoval() }) : this.context.tree?.exists === true || this.job && !this.recovering || this.pending ? uiButton({ label: this.pausedArchive || this.recovering ? 'Продолжить архивирование…' : this.job ? 'Текущая операция' : this.pending ? 'Проверить результат' : 'Архивировать', icon: this.recovering ? 'refresh' : this.job || this.pending ? 'info' : 'inventory_2', compact: true, color: this.job && !this.pausedArchive && !this.recovering || this.pending ? 'gray' : 'yellow', variant: 'fill-outlined', className: 'removal-trigger', hasPopup: 'dialog', disabled: this.busy || !!this.pending || !!this.queueError || !this.job && !this.canArchive, onClick: () => this.openRemoval('archive') }) : nothing}
      ${this.savedArchive ? html`<tg-worktree-archive-actions .context=${{...this.context,removalId:this.savedArchive.removalId,archiveId:this.savedArchive.id,worktreeExists:this.context.tree?.exists===true,inline:true}}></tg-worktree-archive-actions>` : nothing}
      ${(!this.job || this.pausedArchive || this.recovering && this.job.recovery?.canContinue) && !this.pending && !this.progressing && this.context.tree?.exists === true ? uiButton({ label: 'Удалить worktree…', icon: 'delete_forever', compact: true, color: 'red', variant: 'fill-outlined', hasPopup: 'dialog', disabled: this.busy || !!this.queueError || !!this.processStopPending, onClick: () => this.openRemoval('permanent') }) : nothing}
      ${(this.pausedArchive || this.recovering && this.job.recovery && !this.recoveryCanceled) && (!this.progressing || this.job?.recovery?.state === 'PreparingPermanent') ? uiButton({ label: 'Отмена', compact: true, color: 'gray', variant: 'outlined', disabled: this.busy || !!this.pending || !!this.queueError || !!this.acceptedRemoval, onClick: () => this.recovering ? this.cancelRecovery(this.job) : this.cancelJob(this.job) }) : nothing}
      ${this.recoveryCanceled ? html`<span class="hint" role="status">Продолжение отменено</span>` : nothing}
      ${this.job?.state === 'Waiting' ? html`<button @click=${() => this.cancelJob(this.job)} ?disabled=${this.busy || !!this.pending || !!this.queueError}>Убрать из очереди</button>` : nothing}
    </div>`}
    ${this.pausedArchive && !this.retryReady ? html`<p class="hint">${this.processStopPending ? 'Сначала завершите или отмените запрос остановки процесса.' : this.job.archive?.deliveryError ?? 'Повтор архивирования ожидает подтверждения исходного решения. Проверьте состояние в очереди удаления.'}</p>` : nothing}
    ${!this.removalOpen && needsDecision && !this.pausedArchive && !this.recovering && !this.progressing ? html`<div class="row-decision">${this.decisionActions(this.job)}</div>` : nothing}
    ${!this.removalOpen && (this.pending || this.error || this.notice) ? html`<div class="removal-feedback">${this.messages()}</div>` : nothing}
    ${this.job?.archive?.inboxCleanupError ? html`<p class="hint" role="status">${this.job.archive.inboxCleanupError} Повтор удаления от этого не зависит; закрытие прежнего обращения будет проверено в фоне.</p>` : nothing}
    <dialog class="removal-dialog" aria-labelledby="removal-title" @close=${() => { this.removalOpen = false; this.archiveSelection = null; }}>
    <div class="toolbar removal-heading"><h2 id="removal-title">${this.cleanupMissing ? 'Удалить регистрацию из Git?' : this.removalMode === 'permanent' ? 'Удалить worktree?' : this.pausedArchive || this.recovering ? 'Продолжить архивирование?' : 'Архивировать worktree?'}</h2>${uiButton({ label: 'Закрыть', variant: 'outlined', color: 'gray', onClick: () => this.closeRemoval() })}</div>
    <div class="removal-target"><strong>${this.context.tree?.branch ?? 'Detached HEAD'}</strong><p class="path">${this.context.tree?.path}</p></div>
    <section class="removal-section" aria-label="Условия удаления" aria-busy=${this.busy || this.queueLoading}>
    ${this.job && !this.pausedArchive ? html`${['Unknown', 'AwaitingDecision', 'AwaitingDelivery'].includes(this.job.state) ? nothing : html`<p class="hint">${this.job.state === 'Waiting' ? `В очереди удаления · № ${this.job.position}` : this.job.state === 'Running' ? this.job.permanent ? 'Удаляем…' : 'Архивируем…' : this.job.state === 'Deferred' ? 'Операция отложена' : 'Прежнее удаление прервано'}</p>`}${this.job.state === 'Unknown' ? this.recoveryActions(this.job, { permanentMode: this.removalMode === 'permanent', showAuxiliary: false }) : html`${['AwaitingDecision', 'AwaitingDelivery', 'Deferred'].includes(this.job.state) ? nothing : this.jobMessage(this.job)}${this.decisionActions(this.job)}`}${this.job.state === 'Waiting' ? html`<button @click=${() => this.cancelJob(this.job)} ?disabled=${this.busy || !!this.pending || !!this.queueError}>Убрать из очереди</button>` : nothing}` : html`
        ${!this.cleanupMissing ? this.branchChoice() : nothing}
        ${!this.deleteBranch || this.removalMode === 'archive' || this.cleanupMissing ? html`<p class="hint removal-preservation">Ветка и история коммитов сохранятся. Удалить ветку можно только вместе с удалением worktree.</p>` : nothing}
          ${this.cleanupMissing ? html`<p>Удалится только служебная регистрация этого worktree в Git. Файлы рабочей папки не удаляются. Перед выполнением отсутствие папки будет проверено заново.</p><p class="hint">Если вы перенесли папку, сначала восстановите её адрес через <code>git worktree repair</code>. Служебные метаданные сохранятся в резервном архиве.</p>` : this.removalMode === 'permanent' ? html`<tg-alert tone="warning" heading="Рабочая копия будет удалена" .message=${this.deleteBranch ? 'Удалятся все локальные файлы worktree и выбранная локальная ветка. Неслитые коммиты без других ссылок могут быть потеряны. Существующие ZIP сохранятся.' : 'Удалятся все локальные файлы worktree, включая незакоммиченные и игнорируемые. Существующие ZIP сохранятся, но изменения после последнего архива в них не попадут.'}></tg-alert>` : html`<p>Создадим и проверим ZIP с локальными, staged, игнорируемыми файлами и историей ветки. Worktree, файлы и ветка останутся на месте.</p>${this.backupReferences.length ? html`<p>После проверки нового архива удалим выбранные прежние ZIP (${this.backupReferences.length}). При ошибке старые архивы сохранятся.</p>` : nothing}<p class="hint">${this.retentionDays ? `Срок хранения новых архивов — ${this.retentionDays} дн.` : 'Срок хранения берётся из настроек плагина.'}</p>${this.retentionError ? html`<tg-alert tone="error" heading="Не удалось прочитать срок хранения" .message=${this.retentionError} action-label="Перечитать настройку" @alertaction=${this.loadRetention}></tg-alert>` : nothing}`}
      ${this.context.tree?.locked ? html`<p class="hint">Worktree заблокирован Git. Блокировка автоматически не снимается.</p>` : nothing}
           ${uiButton({ label: this.cleanupMissing ? 'Удалить регистрацию из Git' : this.removalMode === 'permanent' ? 'Удалить worktree' : this.pausedArchive ? 'Продолжить архивирование' : 'Архивировать', color: this.removalMode === 'permanent' ? 'red' : this.cleanupMissing ? 'green' : 'yellow', variant: 'fill', icon: this.cleanupMissing ? 'link_off' : this.removalMode === 'permanent' ? 'delete_forever' : 'inventory_2', busy: this.busy, busyLabel: 'Добавляем в очередь…', className: 'removal-submit', disabled: !!this.pending || (this.removalMode === 'archive' ? !this.canArchive : !this.canRemove) || this.queueItems === null || !!this.queueError || !!this.processStopPending || this.removalMode === 'archive' && (!this.retentionDays || !!this.retentionError), onClick: () => this.requestRemoval() })}`}
    ${this.queueLoading && !this.busy ? html`<span class="preloader" role="status" aria-label="Загрузка очереди удаления">Читаем очередь…</span>` : nothing}
    ${this.queueError ? html`<p class="error" role="alert">Не удалось проверить очередь: ${this.queueError} <button @click=${() => refreshQueue(this.projectId)}>Повторить</button></p>` : nothing}
    <div class="removal-feedback">${this.error && !this.pendingAdmission ? html`<strong>Не удалось подтвердить действие</strong>` : nothing}${this.messages()}</div></section></dialog>`; }
}
customElements.define('tg-worktree-create', CreateWorktree);
customElements.define('tg-worktree-remove', RemoveWorktree);
import './catalog.mjs';
