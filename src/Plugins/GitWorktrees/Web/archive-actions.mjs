import { html, nothing, icon, uiButton } from '../../UI/sdk.mjs';
import { RemovalQueueWidget, refreshQueue } from './removal-queue.mjs';

const pendingStates = ['Waiting', 'Running', 'Unknown'];
const labels = { Waiting: 'В очереди', Running: 'Выполняется', Completed: 'Готово', Failed: 'Не выполнено', Unknown: 'Исход не подтверждён' };
class ArchiveActions extends RemovalQueueWidget {
  static properties = { ...RemovalQueueWidget.properties, confirmation: { state: true }, acceptedCommand: { state: true } };
  constructor() { super(); this.confirmation = null; }
  get key() { return super.key + ':archive:' + (this.context.archiveId ?? ''); }
  get job() { return this.queueItems?.find(job => job.requestId === this.context.removalId); }
  get file() { return this.job?.archive?.archives.find(file => file.id === this.context.archiveId); }
  get command() { return this.file?.commands?.at(-1); }
  get blocked() { return this.busy || !!this.pending || !!this.queueError || !!this.acceptedCommand || !this.file || pendingStates.includes(this.command?.state) ||
    this.file.retention?.cancellationPending || ['Deleted', 'Missing', 'Deleting', 'AwaitingDelivery', 'AwaitingDecision', 'ApplyingDecision'].includes(this.file.retention?.state); }
  get knownWorktree() { return this.context.worktreeExists === true || !!this.context.worktreeObservedAt && this.command?.action === 'restore' && this.command.state === 'Completed' && Date.parse(this.command.finishedAt) > Date.parse(this.context.worktreeObservedAt); }
  get canRestore() { return this.file?.availability?.canRestore === true && this.file?.complete && !this.knownWorktree; }
  get canRestoreBranch() { return this.file?.availability?.canRestoreBranch === true; }
  get canDelete() { return this.file?.availability?.canDelete === true && (this.file.availability.state !== 'Unverified' || !!this.file.availability.deleteCurrentVersion); }
  queueUpdated(before) {
    if (this.acceptedCommand && this.command?.requestId === this.acceptedCommand.requestId) this.acceptedCommand = null;
    const previous = before?.find(job => job.requestId === this.context.removalId)?.archive?.archives.find(file => file.id === this.context.archiveId);
    if (previous && this.command?.state === 'Completed' && previous.commands?.at(-1)?.state !== 'Completed') this.changed('archive-state');
  }
  async confirmAction(action) {
    if (this.blocked || action === 'restore' && !this.canRestore || action === 'restore-branch' && !this.canRestoreBranch || action === 'delete' && !this.canDelete) return;
    this.deleteCurrentVersion = action === 'delete' && this.file.availability.state === 'Unverified' ? this.file.availability.deleteCurrentVersion : null;
    this.confirmation = action;
    await this.updateComplete;
    this.renderRoot.querySelector('dialog')?.showModal();
  }
  closeConfirmation() { this.renderRoot.querySelector('dialog')?.close(); this.confirmation = null; this.deleteCurrentVersion = null; }
  async submit() {
    if (this.blocked || !this.confirmation || this.confirmation === 'restore' && !this.canRestore || this.confirmation === 'restore-branch' && !this.canRestoreBranch || this.confirmation === 'delete' && !this.canDelete) return;
    const action = this.confirmation;
    if (this.deleteCurrentVersion && this.deleteCurrentVersion !== this.file.availability?.deleteCurrentVersion) {
      this.error = 'ZIP изменился после выбора. Закройте подтверждение, перечитайте архив и выберите файл заново.'; return;
    }
    const body = this.deleteCurrentVersion ? { deleteCurrentVersion: this.deleteCurrentVersion } : {};
    const result = await this.mutate(`removal-queue/${this.context.removalId}/archives/${this.context.archiveId}/${action}`, body);
    if (result) { this.acceptedCommand = { requestId: result.requestId, action }; this.closeConfirmation(); this.notice = ''; }
    await refreshQueue(this.projectId, true);
  }
  render() {
    const file = this.file, command = this.command;
    const deleted = ['Deleted', 'Missing'].includes(file?.retention?.state);
    const active = this.acceptedCommand ?? (['Waiting', 'Running'].includes(command?.state) ? command : null);
    return html`<section class=${`archive-actions${this.context.inline ? ' inline' : ''}`} aria-label="Действия с архивом worktree" aria-busy=${this.busy || !!active}>
      ${!file && !this.queueError ? html`<span class="preloader" role="status" aria-label="Чтение архива"></span>` : nothing}
      ${file && !deleted ? html`<div class="actions">
        ${active ? uiButton({ label: active.action === 'restore' ? 'Восстанавливаем…' : 'Удаляем архив…', busyLabel: active.state === 'Running' ? active.action === 'restore' ? 'Восстанавливаем…' : 'Удаляем архив…' : 'Ожидаем запуска…', busy: true, color: active.action === 'restore' ? 'green' : 'red', variant: 'fill-outlined', compact: true }) : html`
        ${this.canRestore ? uiButton({ label: 'Восстановить worktree', icon: 'unarchive', color: 'green', variant: 'fill', compact: true, disabled: this.blocked, hasPopup: 'dialog', onClick: () => this.confirmAction('restore') }) : nothing}
        ${this.canDelete ? uiButton({ label: 'Удалить архив', icon: 'delete_forever', color: 'red', variant: 'fill-outlined', compact: true, disabled: this.blocked, hasPopup: 'dialog', onClick: () => this.confirmAction('delete') }) : nothing}`}
      </div>${!this.canDelete?html`<p class="hint">${file.availability?.deleteDisabledReason??'Наличие ZIP ещё не проверено. Перечитайте состояние архива.'}</p><button @click=${()=>refreshQueue(this.projectId)} ?disabled=${this.busy}>${icon('refresh')}Проверить архив</button>`:nothing}` : nothing}
      ${command && (!this.context.inline || ['Failed', 'Unknown'].includes(command.state)) && !active ? html`<p class=${command.state === 'Failed' || command.state === 'Unknown' ? 'error' : 'hint'} role=${command.state === 'Failed' ? 'alert' : 'status'}>${icon(command.state === 'Failed' || command.state === 'Unknown' ? 'warning' : 'check_circle')}${command.action === 'restore' && command.state === 'Completed' ? 'Worktree восстановлен, архив сохранён.' : command.action === 'restore-branch' && command.state === 'Completed' ? 'Ветка восстановлена. Файлы можно вернуть кнопкой «Восстановить worktree».' : command.message ?? labels[command.state]}</p>${command.state === 'Unknown' ? html`<p class="hint">Исход не подтверждён, повтор автоматически не выполняется. RequestId: <code>${command.requestId}</code>.</p><button @click=${() => refreshQueue(this.projectId)}>Проверить состояние</button>` : nothing}` : nothing}
      ${file && !this.knownWorktree && !this.canRestore && !active && !deleted && file.availability?.restoreDisabledReason ? html`<p class="hint">${file.availability.restoreDisabledReason}</p>` : nothing}
      ${this.queueError ? html`<tg-alert tone="error" heading="Состояние архива не подтверждено" .message=${this.queueError} action-label="Перечитать архив" @alertaction=${() => refreshQueue(this.projectId)}></tg-alert>` : nothing}
      ${this.messages()}
      <dialog class="removal-dialog" aria-label=${this.confirmation === 'restore' ? 'Восстановить worktree?' : 'Удалить архив?'} @close=${() => { this.confirmation = null; }}>
        <div class="toolbar removal-heading"><h2>${this.confirmation === 'restore' ? 'Восстановить worktree?' : 'Удалить архив?'}</h2>${uiButton({ label: 'Закрыть', variant: 'outlined', color: 'gray', onClick: () => this.closeConfirmation() })}</div>
        <p><strong>${this.job?.branch ?? 'Detached HEAD'}</strong></p><p class="path">${this.job?.directory}</p>
        ${this.confirmation === 'restore' ? html`<tg-alert tone="info" heading="Восстановим рабочую копию и изменения" message="Вернём файлы, незакоммиченные и staged-изменения, историю ветки и регистрацию Git по прежнему пути. Сохранённые адреса ссылок вернутся как символические ссылки; внешние папки не читаются и не меняются. Занятые или изменённые ветки и пути не перезаписываются."></tg-alert><p class="hint">ZIP останется у плагина. Настройки и hooks из архива не исполняются.</p>` : html`<tg-alert tone="warning" heading="Восстановление из этого архива станет невозможно" message="Удалится только выбранный ZIP. Worktree, файлы и ветка останутся на месте."></tg-alert>`}
        ${this.deleteCurrentVersion ? html`<p class="hint">Исходная контрольная сумма не сохранена. Удалится выбранный найденный ZIP; его пригодность для восстановления не подтверждается.</p>` : nothing}
        ${this.deleteCurrentVersion && (!this.canDelete || this.deleteCurrentVersion !== this.file?.availability?.deleteCurrentVersion) ? html`<p class="error" role="alert">Файл или состояние архива изменились. Закройте подтверждение и выберите архив заново.</p>` : nothing}
        ${this.error ? html`<p class="error" role="alert">${this.error}</p>` : nothing}
        <div class="dialog-actions">${uiButton({ label: 'Отмена', color: 'gray', variant: 'outlined', disabled: this.busy, onClick: () => this.closeConfirmation() })}${uiButton({ label: this.confirmation === 'restore' ? 'Восстановить worktree' : 'Удалить архив', icon: this.confirmation === 'restore' ? 'unarchive' : 'delete_forever', color: this.confirmation === 'restore' ? 'green' : 'red', variant: 'fill', disabled: this.blocked, onClick: () => this.submit() })}</div>
      </dialog>
    </section>`;
  }
}
customElements.define('tg-worktree-archive-actions', ArchiveActions);
