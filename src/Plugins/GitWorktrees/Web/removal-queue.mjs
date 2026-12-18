import { PluginWidget, html, nothing, icon, uiButton } from '../../UI/sdk.mjs';
import { css, unsafeCSS } from 'lit';
import styles from './styles.scss';
import { pluginHttpError } from '../../UI/http-error.mjs';
import './directory-users.mjs';
import './git-lock.mjs';
import { archivePresentation } from './archive-model.mjs';

// One poll per visible project, not one request for every worktree row. The
// server owns execution; leaving the page only stops this read-only observer.
const observers = new Map();
export async function refreshQueue(projectId, fresh = false) {
  const observer = observers.get(projectId);
  if (!observer) return;
  if (observer.inFlight) {
    if (!fresh) return observer.inFlight;
    await observer.inFlight;
    if (observers.get(projectId) !== observer) return;
    if (observer.inFlight) return observer.inFlight;
  }
  clearTimeout(observer.timer); observer.timer = null;
  observer.inFlight = (async () => {
    try {
      await Promise.resolve(); // Set inFlight before notifying any synchronous subscribers.
      const response = await fetch(`/api/plugins/git-worktrees/projects/${encodeURIComponent(projectId)}/removal-queue`, { cache: 'no-store' });
      const data = await response.json();
      if (!response.ok) throw new Error(pluginHttpError(response.status, data));
      if (!Array.isArray(data.items)) throw new Error('Не удалось прочитать очередь удаления.');
      observer.items = data.items; observer.error = '';
    } catch (error) { observer.error = error.message; }
    finally {
      observer.inFlight = null;
      for (const listener of observer.listeners) listener(observer);
      if (observer.listeners.size) observer.timer = setTimeout(() => refreshQueue(projectId), 2000);
    }
  })();
  return observer.inFlight;
}
export function observeQueue(projectId, listener) {
  let observer = observers.get(projectId);
  if (!observer) { observer = { items: null, error: '', listeners: new Set(), inFlight: null, timer: null }; observers.set(projectId, observer); }
  observer.listeners.add(listener); listener(observer);
  if (!observer.inFlight && !observer.timer) void refreshQueue(projectId);
  return () => { observer.listeners.delete(listener); if (!observer.listeners.size) { clearTimeout(observer.timer); observer.timer = null; observers.delete(projectId); } };
}
export class RemovalQueueWidget extends PluginWidget {
  static styles = [PluginWidget.styles, css`${unsafeCSS(styles)}`];
  static properties = { ...PluginWidget.properties, queueItems: { state: true }, queueError: { state: true }, problemJobId: { state: true }, problemArchiveId: { state: true }, recoveryBranchChoices: { state: true } };
  constructor() { super(); this.pluginId = 'git-worktrees'; this.queueItems = null; this.queueError = ''; this.queueProject = ''; this.recoveryBranchChoices = new Map(); }
  load() {
    if (this.queueProject === this.projectId && this.unsubscribe) return;
    this.unsubscribe?.(); this.queueProject = this.projectId; this.queueItems = null; this.queueError = ''; this.recoveryBranchChoices = new Map();
    if (!this.projectId) return;
    const project = this.projectId;
    this.unsubscribe = observeQueue(project, observer => {
      if (this.projectId !== project || !this.isConnected) return;
      const before = this.queueItems;
      this.queueItems = observer.items; this.queueError = observer.error;
      this.queueUpdated?.(before);
    });
  }
  disconnectedCallback() { this.unsubscribe?.(); this.unsubscribe = null; super.disconnectedCallback(); }
  connectedCallback() { super.connectedCallback(); if (this.projectId) this.load(); }
  async mutate(path, body, replay = false) {
    if (this.busy || this.pending && !replay) return null;
    const pending = replay ? this.pending : null, target = (replay ? pending?.path : path) ?? '';
    this.queueOnlyMutation = /(?:^|\/)(?:removal-queue|worktree-archives)$|\/(recovery|cleanup|decision|archives|retry)(\/|$)/.test(target);
    try {
      const result = await super.mutate(path, body, replay);
      if (result && replay && /(?:^|\/)(?:removal-queue|worktree-archives)$|\/retry$/.test(target)) {
        this.removalAccepted?.(result.requestId, target.endsWith('/retry') || pending.body.permanent ? 'permanent' : 'archive');
        this.notice = ''; this.closeRemoval?.();
        void refreshQueue(this.projectId, true);
      }
      return result;
    }
    finally { this.queueOnlyMutation = false; }
  }
  changed(kind = 'git') {
    // Queue checks/choices only change this queue, not Git. A Git change event
    // closes the host's source popover and hides the very result we must show here.
    // The existing queue observer announces the eventual native removal result.
    if (!this.queueOnlyMutation) super.changed(kind);
  }
  get active() { return (this.queueItems ?? []).filter(job => ['Waiting', 'Running'].includes(job.state)); }
  get attention() { return (this.queueItems ?? []).filter(job => ['Failed', 'Unknown', 'AwaitingDecision', 'AwaitingDelivery', 'Deferred'].includes(job.state) || job.archive?.archives.some(file => ['AwaitingDecision', 'AwaitingDelivery', 'ApplyingDecision', 'Deferred'].includes(file.retention?.state))); }
  get queueLoading() { return this.queueItems === null && !this.queueError; }
  sameDirectory(a, b) { const normalize = value => value.replaceAll('\\', '/').replace(/\/$/, ''); return /^[a-z]:\//i.test(normalize(a)) || a.startsWith('\\\\') ? normalize(a).toLowerCase() === normalize(b).toLowerCase() : normalize(a) === normalize(b); }
  async checkRecovery(job) {
    if (await this.mutate(`removal-queue/${job.requestId}/recovery`, {})) { this.notice = 'Проверяем прежнее удаление без повтора Git-действия.'; await refreshQueue(this.projectId); }
  }
  async chooseRecovery(job, optionId) {
    if (this.busy || this.pending || this.queueError || this.acceptedRemoval) return;
    const choice = ['continue', 'permanent'].includes(optionId) && job.recovery.canDeleteBranch ? { deleteBranch: this.recoveryDeleteBranch(job) } : {};
    if (await this.mutate(`removal-queue/${job.requestId}/recovery/decision`, { decisionId: job.recovery.decisionId, optionId, ...choice })) {
      this.notice = ''; this.removalAccepted?.(job.requestId, optionId); this.closeRemoval?.(); await refreshQueue(this.projectId, true);
    }
  }
  async preparePermanentRecovery(job) {
    if (this.busy || this.pending || this.queueError || job.recovery?.choiceVersion >= 2) return;
    if (await this.mutate(`removal-queue/${job.requestId}/recovery/choices`, { decisionId: job.recovery.decisionId })) { this.notice = ''; await refreshQueue(this.projectId, true); }
  }
  recoveryChoiceKey(job) { return `${job.requestId}:${job.recovery?.decisionId ?? ''}`; }
  recoveryDeleteBranch(job) { return this.recoveryBranchChoices.get(this.recoveryChoiceKey(job)) ?? job.recovery?.deleteBranch === true; }
  recoveryBranchChoice(job, blocked) {
    return job.recovery?.canDeleteBranch ? html`<label class="branch-delete-choice"><input type="checkbox" .checked=${this.recoveryDeleteBranch(job)} ?disabled=${blocked || job.recovery.state !== 'AwaitingDecision'} @change=${event => { this.recoveryBranchChoices = new Map(this.recoveryBranchChoices).set(this.recoveryChoiceKey(job), event.target.checked); }}>Удалить локальную ветку</label>` : nothing;
  }
  async cancelRecovery(job) {
    if (this.busy || this.pending || this.queueError) return;
    if (await this.mutate(`removal-queue/${job.requestId}/recovery/cancel`, { decisionId: job.recovery.decisionId })) { this.notice = ''; this.removalAccepted?.(job.requestId, 'cancel'); await refreshQueue(this.projectId, true); }
  }
  recoveryActions(job, { permanentMode = false, showAuxiliary = true } = {}) {
    const recovery = job.recovery, blocked = this.busy || !!this.pending || !!this.queueError || !!this.acceptedRemoval;
    const loading = recovery?.localDecision && ['Checking', 'ApplyingDecision'].includes(recovery?.state);
    const ready = recovery?.localDecision && recovery?.state === 'AwaitingDecision';
    return html`<section class="archive-decision removal-decision" aria-label="Проверка прерванного удаления" aria-busy=${loading}>
      ${showAuxiliary ? html`<strong>${icon('warning')}Прежняя операция прервана</strong>` : nothing}
      ${permanentMode && recovery?.canContinue ? html`<tg-alert tone="warning" heading="Рабочая копия будет удалена" message="Удалим оставшиеся файлы и регистрацию worktree. Существующие ZIP сохранятся. Изменения после последнего архива в них не попадут."></tg-alert>` : nothing}
      <p class="decision-guidance">${recovery?.message ?? 'Сначала проверим, какие файлы остались.'}</p>
      ${loading ? html`<span class="preloader" role="status" aria-label="Проверка прерванного удаления"></span>` : nothing}
      ${recovery?.state === 'ApplyingDecision' ? html`<p role="status">Решение принято. Проверяем оставшиеся файлы перед удалением.</p>` : nothing}
      ${recovery?.localDecision && recovery?.deliveryError ? html`<p class="error" role="alert">${recovery.deliveryError}</p>` : nothing}
      ${recovery && !recovery.localDecision ? html`<p class="hint">Прежнее обращение${recovery.inboxId ? ` AInbox № ${recovery.inboxId}` : ''} сохранено без ответа и отмены. Локальная проверка не повторяет удаление.</p>` : nothing}
      ${permanentMode && recovery?.canContinue ? this.recoveryBranchChoice(job, blocked) : nothing}
      ${permanentMode && recovery?.canContinue && recovery.canDeleteBranch ? html`<p class="hint">${this.recoveryDeleteBranch(job) ? 'Локальная ветка удалится. Неслитые коммиты без других ссылок могут быть потеряны; сохранённые архивы останутся.' : 'Локальная ветка сохранится.'}</p>` : !permanentMode && recovery?.canContinue ? html`<p class="hint">Удалить ветку можно только при удалении worktree.</p>` : nothing}
      ${!recovery || !recovery.localDecision || ['Deferred', 'Canceled'].includes(recovery.state) ? html`${uiButton({ label: 'Проверить результат', icon: 'refresh', color: 'gray', variant: 'outlined', disabled: blocked, onClick: () => this.checkRecovery(job) })}` : ready ? html`
        <div class="actions decision-actions">
          ${recovery.canContinue ? uiButton({ label: recovery.cleanupMissing ? 'Завершить очистку регистрации' : permanentMode ? 'Удалить worktree' : 'Продолжить архивирование', color: permanentMode ? 'red' : 'yellow', variant: 'fill', icon: permanentMode ? 'delete_forever' : 'inventory_2', disabled: blocked, onClick: () => recovery.cleanupMissing ? this.chooseRecovery(job, 'continue') : recovery.choiceVersion < 2 || recovery.choiceVersion === undefined ? this.preparePermanentRecovery(job) : this.chooseRecovery(job, permanentMode ? 'permanent' : recovery.canArchiveOnly ? 'archive' : 'recheck') }) : nothing}
          ${uiButton({ label: 'Проверить результат', icon: 'refresh', color: 'gray', variant: 'outlined', disabled: blocked, onClick: () => this.checkRecovery(job) })}
        </div>
        ${showAuxiliary ? html`<div class="actions"><button @click=${() => this.chooseRecovery(job, 'defer')} ?disabled=${blocked}>Отложить</button><button @click=${() => this.chooseRecovery(job, 'cancel')} ?disabled=${blocked}>Отменить продолжение</button></div>` : nothing}` : nothing}
      ${showAuxiliary ? html`<button class="decision-problems" @click=${() => this.openProblems(job)}>Подробности предыдущей попытки</button>${this.problems(job, nothing)}` : nothing}
    </section>`;
  }
  async cancelJob(job) {
    if (this.queueError) return;
    const result = await this.mutate(`removal-queue/${job.requestId}/cancel`, {});
    if (result) { this.notice = job.archive?.deletionStarted ? 'Продолжение отменено. Уже удалённые файлы доступны только в сохранённых архивах, если их удалось сохранить.' : 'Удаление отменено. Файлы этой операцией не удалялись.'; await refreshQueue(this.projectId); }
  }
  async choose(job, optionId, cleanupFailedAttempts = false, deleteBranch = null) {
    if (this.busy || this.pending || this.queueError) return;
    if (optionId === 'delete-rest' && !confirm(`Удалить доступные остатки БЕЗ ПОЛНОГО АРХИВА?\n\n${job.directory}\n\nНе все данные сохранены. Незаархивированные файлы будут безвозвратно потеряны. Решение действует только на эту копию и проверенный снимок. Ветка и общая история сохраняются; цели ссылок не удаляются.`)) return;
    if (await this.mutate(`removal-queue/${job.requestId}/decision`, { decisionId: job.archive.decisionId, optionId, ...(cleanupFailedAttempts ? { cleanupFailedAttempts: true } : {}), ...(deleteBranch !== null ? { deleteBranch } : {}) })) {
      if (cleanupFailedAttempts) { this.removalAccepted?.(job.requestId, 'archive'); this.closeRemoval?.(); }
      this.notice = cleanupFailedAttempts ? '' : 'Выбор сохранён. Проверка и результат — в исходной операции.'; await refreshQueue(this.projectId, true);
    }
  }
  async deletePermanently(job) {
    if (this.busy || this.pending || this.queueError) return;
    if (!confirm(`Удалить worktree?\n\n${job.branch ?? 'Detached HEAD'}\n${job.directory}\n\nУдалятся оставшиеся локальные файлы, включая несохранённые и игнорируемые. Существующие ZIP, ветка и история Git сохранятся. Программы автоматически не останавливаются.`)) return;
    const body = { directory: job.directory, expectedBranch: job.branch, permanent: true, replaces: job.requestId };
    // The catalog may no longer be able to read a partially deleted .git file.
    // Its registered HEAD is already part of the old, server-owned intent.
    if (await this.mutate('removal-queue', body)) { this.notice = ''; await refreshQueue(this.projectId, true); }
  }
  async resume(job, cleanupFailedAttempts = false, deleteBranch = null) {
    if (await this.mutate(`removal-queue/${job.requestId}/resume`, { ...(cleanupFailedAttempts ? { cleanupFailedAttempts: true } : {}), ...(deleteBranch !== null ? { deleteBranch } : {}) })) {
      if (cleanupFailedAttempts) { this.removalAccepted?.(job.requestId, 'archive'); this.closeRemoval?.(); }
      this.notice = cleanupFailedAttempts ? '' : 'Операция возобновлена с повторной проверкой данных.'; await refreshQueue(this.projectId, true);
    }
  }
  async retryRemoval(job) {
    if (this.busy || this.pending || this.queueError) return;
    if (job.permanent) return this.deletePermanently(job);
    const replaceArchives = (job.archive?.archives ?? []).filter(file => ['Present', 'Unverified'].includes(file.availability?.state)).map(file => ({ removalId: job.requestId, archiveId: file.id,
      ...(file.availability.state === 'Unverified' ? { deleteCurrentVersion: file.availability.deleteCurrentVersion } : {}) }));
    if (!confirm(`Архивировать оставшиеся файлы?\n\n${job.branch ?? 'Detached HEAD'}\n${job.directory}\n\nWorktree и ветка останутся на месте. Прежнее намерение удалить копию будет отменено. Выбранные прежние ZIP заменятся только после проверки нового.`)) return;
    if (!await this.mutate(`removal-queue/${job.requestId}/cancel`, {})) return;
    await refreshQueue(this.projectId, true);
    if (await this.mutate('worktree-archives', { directory: job.directory, expectedHead: job.head, expectedBranch: job.branch, ...(replaceArchives.length ? { replaceArchives } : {}) })) this.notice = '';
    await refreshQueue(this.projectId, true);
  }
  async retryKnownRemoval(job) {
    if (this.busy || this.pending || this.queueError || this.acceptedRemoval || !job.archive?.canRetry) return;
    if (await this.mutate(`removal-queue/${job.requestId}/retry`, {})) {
      this.removalAccepted?.(job.requestId, job.permanent ? 'permanent' : 'archive'); this.notice = ''; this.closeRemoval?.();
      await refreshQueue(this.projectId, true);
    }
  }
  removalCause(job) {
    if (job.message?.includes('недопустимая ссылка')) return 'В служебных файлах Git обнаружена ссылка. Её цель не затрагивается; восстановите Git metadata вручную и повторите проверку.';
    if (job.message?.includes('Обнаружен Git-lock: git-metadata/index.lock')) return 'Удаление остановлено из-за index.lock. Дождитесь окончания Git; если файл остался после сбоя, проверьте его здесь.';
    if (job.message?.includes('заблокированы или содержат ссылку: git-metadata/index.lock')) return 'В прошлой попытке Git metadata не прошли проверку. Уточните состояние lock перед повтором.';
    if (job.message?.includes('being used by another process')) return 'В прошлый раз папку использовала другая программа. Закройте её перед повторной попыткой.';
    return job.message?.split('\n').filter(Boolean).slice(0, 2).join('\n') || 'Причина предыдущей остановки не сохранена. Перед повторной попыткой состояние будет проверено заново.';
  }
  async openProblems(job) {
    this.problemJobId = job.requestId;
    await this.updateComplete;
    this.renderRoot.querySelector('dialog.removal-problems-dialog')?.showModal();
  }
  problems(job, users) {
    return this.problemJobId === job.requestId ? html`<dialog class="removal-problems-dialog" aria-label="Проблемы удаления" @close=${() => { this.problemJobId = null; }}>
      <div class="toolbar"><h2>Проблемы удаления</h2><button autofocus @click=${event => event.target.closest('dialog').close()}>Закрыть</button></div>
      <p class="path">${job.directory}</p>${this.jobMessage(job, { showCause: true })}${users}
      ${job.archive?.previousDecisions?.length ? html`<h3>Предыдущие ожидания</h3><ul>${job.archive.previousDecisions.map(item => html`<li><p>${item.message}</p><p class="hint">Исходное ожидание: <code>${item.decisionId}</code>${item.inboxId ? ` · AInbox № ${item.inboxId}` : ''}</p></li>`)}</ul>` : nothing}
      ${job.recovery?.previousDecisions?.length ? html`<h3>Предыдущие проверки</h3><ul>${job.recovery.previousDecisions.map(item => html`<li><p>${item.message}</p><p class="hint">Исходная проверка: <code>${item.decisionId}</code>${item.inboxId ? ` · AInbox № ${item.inboxId}` : ''}</p></li>`)}</ul>` : nothing}
    </dialog>` : nothing;
  }
  jobMessage(job, { showCause = false } = {}) {
    if (!job.message) return nothing;
    const message = job.archive ? job.message.replace('архивы доступны в подробностях.', 'сведения об архивах и их очистке — выше.') : job.message;
    const [summary, ...details] = message.split('\n');
    const remaining = showCause ? details.slice(1) : details;
    return html`<p class="hint">${showCause ? 'Результат предыдущей попытки. Сейчас эта причина может быть уже устранена.' : summary}</p>${showCause ? html`<div class="decision-error">${icon('info')}<p>${details[0] ?? summary}</p></div>` : nothing}${remaining.length ? html`<pre class="removal-problems">${remaining.join('\n')}</pre>` : nothing}`;
  }
  cleanupPath(job, file) { return `removal-queue/${job.requestId}/archives/${file.id}/cleanup`; }
  async cleanupChoice(job, file, optionId) {
    if (optionId === 'confirm-current' && !confirm(`Разрешить очистку выбранного просроченного ZIP?\n\n${file.path}\n\nИсходный отпечаток не сохранён. Разрешение относится только к текущему проверенному снимку этого файла. После удаления восстановление из него невозможно. Рабочие папки и ветки не затрагиваются.`)) return;
    if (await this.mutate(this.cleanupPath(job, file) + '/decision', { decisionId: file.retention.decisionId, optionId })) { this.notice = 'Ответ по выбранному ZIP принят AInbox; очистка перепроверит файл.'; await refreshQueue(this.projectId); }
  }
  async cancelCleanup(job, file) {
    if (await this.mutate(this.cleanupPath(job, file) + '/cancel', { decisionId: file.retention.decisionId })) { this.notice = 'Автоочистка этого ZIP отменена. Архив сохраняется.'; await refreshQueue(this.projectId); }
  }
  async resumeCleanup(job, file) {
    if (!confirm(`Возобновить автоочистку этого архива?\n\n${file.path}\n\nСрок уже мог истечь. После повторной проверки ZIP может быть удалён; восстановление из него станет невозможно.`)) return;
    if (await this.mutate(this.cleanupPath(job, file) + '/resume', { decisionId: file.retention.decisionId })) { this.notice = 'Автоочистка ZIP возобновлена с повторной проверкой.'; await refreshQueue(this.projectId); }
  }
  async openArchiveWarnings(file) {
    this.problemArchiveId = file.id;
    await this.updateComplete;
    this.renderRoot.querySelector('dialog.archive-warnings-dialog')?.showModal();
  }
  archiveView(job, file) {
    const presence = archivePresentation(file), absent = ['Missing','NotCreated'].includes(file.availability?.state);
    const retention = file.retention ?? { state: 'Unavailable', message: 'Статус автоочистки не подтверждён. Обновите приложение и очередь.' };
    const blocked = this.busy || !!this.pending || !!this.queueError;
    const waiting = ['AwaitingDelivery', 'AwaitingDecision'].includes(retention.state);
    const working = ['Ready', 'Deleting', 'ApplyingDecision'].includes(retention.state) || retention.state === 'AwaitingDelivery' && !retention.deliveryError;
    const labels = { Scheduled: 'Автоочистка по сроку', Protected: 'Сохраняется', Deleted: 'ZIP удалён', Missing: 'ZIP отсутствует', AwaitingDelivery: 'Доставка решения', AwaitingDecision: 'Нужно решение по ZIP', ApplyingDecision: 'Применяем решение по ZIP', Deferred: 'Очистка отложена', Kept: 'Архив оставлен', Ready: 'Проверка перед очисткой', Deleting: 'Очистка ZIP', NotCreated: 'ZIP не создан' };
    return html`<div class="archive-result" data-archive-id=${file.id} aria-busy=${working}>
      <div class="toolbar"><span class=${'archive-badge '+presence.tone}>${retention.state === 'Deleted' ? 'Сведения об удалённом ZIP' : retention.state === 'Missing' ? 'Сведения об отсутствующем ZIP' : presence.label}</span>
        ${file.warnings.length ? html`<button class="decision-problems" @click=${() => this.openArchiveWarnings(file)}>${icon('warning')}Предупреждения при архивировании · ${file.warnings.length}</button>` : nothing}</div>
      <p class="path"><code>${file.path ?? 'ZIP создать не удалось'}</code></p>
      ${this.problemArchiveId === file.id ? html`<dialog class="removal-problems-dialog archive-warnings-dialog" aria-label="Предупреждения при архивировании" @close=${() => { this.problemArchiveId = null; }}>
        <div class="toolbar"><h2>Предупреждения при архивировании</h2><button autofocus @click=${event => event.target.closest('dialog').close()}>Закрыть</button></div>
        <p><strong>${job.branch ?? 'Detached HEAD'}</strong></p><p class="path">${job.directory}</p>
        <p class="hint">Сохранены при создании этого архива. Это не результат текущей проверки ZIP.</p>
        <ul>${file.warnings.map(warning => html`<li>${warning}</li>`)}</ul></dialog>` : nothing}
      <section class="archive-cleanup" aria-label="Автоочистка ZIP">
      <tg-worktree-archive-actions .context=${{...this.context,directory:job.directory,removalId:job.requestId,archiveId:file.id}}></tg-worktree-archive-actions>
      <div class="archive-cleanup-heading"><strong>${icon('schedule')}<span>${absent?presence.label:labels[retention.state] ?? 'Статус очистки не подтверждён'}</span></strong>${!absent?html`<span class="hint archive-deadline">Срок по записи — до <time datetime=${file.keepUntil}>${new Date(file.keepUntil).toLocaleString()}</time></span>`:nothing}</div>
      <p class="hint">${absent?file.availability.message:retention.message}${!absent&&retention.finishedAt ? ` ${new Date(retention.finishedAt).toLocaleString()}` : ''}</p>
      ${working ? html`<span class="preloader" role="status" aria-label="Проверка автоочистки архива"></span>` : nothing}
      ${retention.state === 'ApplyingDecision' ? html`<p role="status">Решение по ZIP принято. Применяем выбранное действие.</p>` : nothing}
      ${retention.deliveryError ? html`<p class="error" role="alert">${retention.deliveryError}</p>` : nothing}
      ${waiting ? html`<div class="archive-decision"><strong>Очистка только выбранного ZIP</strong><p class="path"><code>${file.path}</code></p>
        ${retention.state === 'AwaitingDecision' ? html`<p class="hint">Обращение AInbox № ${retention.inboxId}</p><div class="actions">${retention.canConfirmCurrent ? html`<button class="danger" @click=${() => this.cleanupChoice(job, file, 'confirm-current')} ?disabled=${blocked}>Разрешить очистку выбранного ZIP</button>` : nothing}<button @click=${() => this.cleanupChoice(job, file, 'retry')} ?disabled=${blocked}>Повторить после исправления</button><button @click=${() => this.cleanupChoice(job, file, 'defer')} ?disabled=${blocked}>Отложить очистку</button><button @click=${() => this.cleanupChoice(job, file, 'keep')} ?disabled=${blocked}>Оставить архив</button></div>` : html`<p>Архив сохранён. Дождитесь доставки или восстановите AInbox; исходное обращение будет сверено без дубликата.</p><button @click=${() => refreshQueue(this.projectId)} ?disabled=${blocked}>Проверить доставку</button><button @click=${() => this.cancelCleanup(job, file)} ?disabled=${blocked}>Отменить очистку ZIP</button>`}</div>` : nothing}
      ${['Kept', 'Deferred'].includes(retention.state) ? html`<p class="hint">${retention.state === 'Kept' ? 'Вы выбрали сохранить этот ZIP.' : 'Очистка отложена пользователем.'}${retention.cancellationPending ? ' Отмена обращения ещё сверяется; архив не удаляется.' : ''}</p><button @click=${() => this.resumeCleanup(job, file)} ?disabled=${blocked || retention.cancellationPending}>Возобновить автоочистку ZIP</button>` : nothing}
      </section>
    </div>`;
  }
  decisionActions(job) {
    const blocked = this.busy || !!this.pending || !!this.queueError || !!this.acceptedRemoval;
    const stopPending = job.processStops?.some(stop => stop.cancellationPending || ['AwaitingDelivery', 'AwaitingDecision', 'Executing', 'CloseRequested', 'StopRequested'].includes(stop.state));
    const users = job.archive?.deletionStarted && (job.archive.decisionKind === 'partial' || job.state === 'Deferred') ? html`<tg-worktree-directory-users .projectId=${this.projectId} .requestId=${job.requestId} .job=${job} @processstopchanged=${() => refreshQueue(this.projectId)}></tg-worktree-directory-users>` : nothing;
    if (!['AwaitingDecision', 'AwaitingDelivery', 'Deferred'].includes(job.state)) return nothing;
    const delivering = job.state === 'AwaitingDelivery' && !job.archive?.deliveryError;
    const directRetry = job.archive?.canRetry || job.archive?.localRetry;
    const preDeleteRepair = !job.archive?.deletionStarted && job.archive?.decisionKind === 'repair';
    const ready = directRetry ? job.archive.canRetry : job.state === 'Deferred' || job.state === 'AwaitingDecision' && !!job.archive?.inboxId;
    const newRisk = !job.permanent && !job.archiveWorktree && job.archive?.decisionKind === 'incomplete';
    const deliveryId = `removal-delivery-${job.requestId}`;
    if (!job.archiveOnly && !directRetry) return html`<section class="archive-decision removal-decision" aria-label="Результат удаления worktree">
      <strong>${icon('warning')}Удаление не завершилось</strong><p class="decision-guidance decision-reason">${this.removalCause(job)}</p>
      ${job.archive?.localDecision && job.state === 'Deferred' ? html`
        <p>Операция отложена. Перед продолжением заново проверим данные и архив; прежнее согласие на неполный архив не переносится.</p>
        ${uiButton({ label: 'Повторить', icon: 'refresh', color: 'gray', variant: 'outlined', disabled: blocked || stopPending, onClick: () => this.resume(job) })}` : job.archive?.localDecision && job.archive?.decisionKind === 'incomplete' ? html`
        <p>Не все данные сохранены. Удаление без полного архива требует отдельного согласия только на проверенный снимок этой копии.</p>
        <div class="actions">${newRisk ? uiButton({ label: 'Удалить без полного архива…', icon: 'delete_forever', color: 'red', variant: 'fill-outlined', disabled: blocked || stopPending, onClick: () => this.choose(job, 'delete-rest') }) : nothing}
        ${uiButton({ label: 'Повторить', icon: 'refresh', color: 'gray', variant: 'outlined', disabled: blocked || stopPending, onClick: () => this.choose(job, 'retry') })}
        ${uiButton({ label: 'Отменить продолжение', color: 'gray', variant: 'outlined', disabled: blocked || stopPending, onClick: () => this.cancelJob(job) })}</div>` : html`
        <p class="hint">Прежнее ожидание сохранено${job.archive?.inboxId ? ` · AInbox № ${job.archive.inboxId}` : ''}. Локальная проверка не отвечает и не отменяет обращение.</p>
        ${uiButton({ label: 'Проверить результат', icon: 'refresh', color: 'gray', variant: 'outlined', disabled: blocked || stopPending, onClick: () => this.checkRecovery(job) })}`}
      <button class="decision-problems" @click=${() => this.openProblems(job)}>Подробности предыдущей попытки</button>${this.problems(job, users)}
    </section>`;
    return html`<section class="archive-decision removal-decision" aria-label="Решение об удалении worktree">
      <strong>${icon('warning')}Удаление не завершилось</strong>
      <p class="decision-guidance decision-reason">${this.removalCause(job)}</p>
      <p class="hint">${job.permanent ? 'Удалятся оставшиеся локальные файлы. Существующие ZIP сохранятся.' : directRetry ? 'Повторим исходное архивирование и удаление worktree с прежними проверками.' : 'Сохраним оставшиеся файлы в новом ZIP. Worktree не удаляется.'} ${job.deleteBranch ? job.permanent ? 'Сохранён ваш выбор удалить локальную ветку; неслитые коммиты без других ссылок могут быть потеряны.' : 'Сохранён ваш выбор удалить локальную ветку только после проверки полного архива истории.' : 'Ветка и история Git сохранятся.'}</p>
      ${stopPending ? html`<p class="hint" role="status">Сначала завершите или отмените запрос остановки процесса. Удаление пока не продолжается.</p>` : nothing}
      ${stopPending ? users : nothing}
      <div class="actions decision-actions" role="group" aria-label="Повтор удаления" aria-describedby=${!ready && !directRetry ? deliveryId : nothing}>
        ${uiButton({ label: directRetry ? 'Повторить' : job.permanent ? 'Удалить worktree…' : 'Архивировать…', icon: directRetry ? 'refresh' : job.permanent ? 'delete_forever' : 'inventory_2', color: job.permanent ? 'red' : 'yellow', variant: 'fill-outlined', className: 'decision-retry', busy: directRetry && this.busy, busyLabel: 'Добавляем в очередь…', disabled: blocked || !ready || stopPending, onClick: () => directRetry ? this.retryKnownRemoval(job) : this.retryRemoval(job) })}
        ${directRetry ? uiButton({ label: 'Отменить продолжение', color: 'gray', variant: 'outlined', disabled: blocked || stopPending, onClick: () => this.cancelJob(job) }) : nothing}
      </div>
      ${preDeleteRepair ? html`<tg-worktree-git-lock .context=${{...this.context, projectId: this.projectId, directory: job.directory, removalId: job.requestId}}></tg-worktree-git-lock>` : nothing}
      ${newRisk ? html`<p class="hint">Прежний ZIP может быть неполным. Архивирование создаст новый снимок без удаления worktree.</p>` : nothing}
      <button class="decision-problems" @click=${() => this.openProblems(job)}>Подробности предыдущей попытки</button>
      ${this.problems(job, stopPending ? nothing : users)}
      ${directRetry && job.archive?.inboxId ? html`<p class="hint">Прежнее обращение AInbox № ${job.archive.inboxId} сохранено в истории. Обычный повтор не отправляет ответ за вас.</p>` : nothing}
      ${directRetry ? html`<p class="hint">Повтор относится к исходному удалению. Программы автоматически не останавливаются; перед выполнением заново проверим папку и Git.</p>` : html`<div class="decision-delivery" aria-busy=${delivering}>
        ${delivering ? html`<span class="preloader" role="status" aria-label="Публикация обращения AInbox">Сохраняем запрос в AInbox</span>` : job.state === 'Deferred' ? html`<p class="hint">Удаление ранее было отложено. Само оно не возобновится.</p>` : ready ? html`<p class="hint">Запрос AInbox № ${job.archive.inboxId}. Повтор можно запустить здесь.</p>` : nothing}
        ${!ready ? html`<p id=${deliveryId} class="hint">${job.archive?.deliveryError ? 'Восстановите подключение AInbox. Затем проверьте состояние того же запроса.' : 'Ожидаем подтверждения запроса в AInbox.'} Удаление пока не запускается; контекст и архивы сохранены.</p>
          ${job.archive?.deliveryError ? html`<p class="error" role="alert">${job.archive.deliveryError}</p>` : nothing}
          ${job.archive?.deliveryError ? html`<button @click=${() => refreshQueue(this.projectId)} ?disabled=${blocked}>Проверить состояние запроса</button>` : nothing}` : nothing}
      </div>`}</section>`;
  }
}
const stateLabels = { Waiting: 'В очереди', Running: 'Удаление…', Completed: 'Удалено', Canceled: 'Убрано из очереди', Failed: 'Удаление отклонено', Unknown: 'Нужна проверка исхода', Acknowledged: 'Исход проверен вручную', AwaitingDecision: 'Нужно решение', AwaitingDelivery: 'Запрос не доставлен', Deferred: 'Отложено', Continued: 'Создано связанное продолжение', Reconciled: 'Остатков нет — проверено' };
const cleanupLabels = { Running: 'Очистка регистрации…', Completed: 'Регистрация убрана', Failed: 'Очистка отклонена' };
class RemovalQueuePanel extends RemovalQueueWidget {
  static properties = { ...RemovalQueueWidget.properties, queueRetrying: { state: true } };
  constructor() { super(); this.queueRetrying = false; }
  async retryQueue() { this.queueRetrying = true; try { await refreshQueue(this.projectId); } finally { this.queueRetrying = false; } }
  queueUpdated(before) {
    if (before && this.queueItems?.some(job => ['Completed', 'Failed', 'Unknown'].includes(job.state) && before.some(old => old.requestId === job.requestId && old.state !== job.state))) this.changed();
  }
  async openQueue() { await this.updateComplete; this.renderRoot.querySelector('dialog').showModal(); }
  render() {
    const waiting = this.active.length;
    const attentionIds = new Set(this.attention.map(job => job.requestId));
    const history = (this.queueItems ?? []).filter(job => !attentionIds.has(job.requestId) && ['Completed', 'Canceled', 'Acknowledged', 'Continued', 'Reconciled'].includes(job.state)).slice(-20).reverse();
    const items = [...this.attention, ...this.active, ...history];
    const running = !this.queueError && this.active.some(job => job.state === 'Running');
    return html`<div class="actions queue-summary" aria-busy=${this.queueLoading || this.queueRetrying}>
      <button class="queue-entry" aria-label="Очередь удаления" aria-describedby="queue-overview" aria-haspopup="dialog" @click=${this.openQueue}>${icon('playlist_remove')}Очередь удаления
        ${this.queueLoading || this.queueRetrying ? html`<span class="preloader queue-inline-loader" role="status" aria-label="Загрузка очереди удаления"></span>` : this.queueError ? html`<span class="badge queue-attention">Нет данных</span>` : html`<span class="badge" aria-hidden="true">${waiting}</span>`}
        ${running ? html`<span class="preloader queue-inline-loader" role="status" aria-label="Выполняется удаление worktree"></span>` : nothing}
        ${!this.queueError && this.attention.length ? html`<span class="badge queue-attention" title=${`Требуют внимания: ${this.attention.length}`} aria-label=${`Требуют внимания: ${this.attention.length}`}>${icon('warning')}${this.attention.length}</span>` : nothing}
      </button><span id="queue-overview" class="queue-sr-only" role="status">${this.queueLoading ? 'Загрузка очереди удаления' : this.queueError ? 'Очередь недоступна. Откройте диалог для причины и повторной проверки.' : `В очереди и работе: ${waiting}. Требуют внимания: ${this.attention.length}.`}</span>
    </div>
    <dialog aria-label="Очередь удаления worktree"><div class="toolbar"><h2>Очередь удаления</h2><button @click=${() => this.renderRoot.querySelector('dialog').close()}>Закрыть</button></div>
      <p class="hint">Удаления выполняются по одному на сервере. Можно уйти со страницы. Ожидающую операцию или её дальнейшее продолжение можно отменить; уже удалённые файлы автоматически не возвращаются. Локальная ветка удаляется только при явно выбранном удалении ветки.</p>
      ${this.queueError ? html`<p class="error" role="alert">Не удалось обновить очередь: ${this.queueError}. Действия заблокированы до подтверждения состояния. <button @click=${this.retryQueue} ?disabled=${this.queueRetrying}>Повторить</button></p>` : nothing}
      ${this.queueRetrying ? html`<span class="preloader" role="status" aria-label="Повторная проверка очереди удаления">Проверяем очередь</span>` : nothing}
      ${this.queueItems !== null && !this.queueError ? html`<p class="queue-overview">В очереди и работе: ${waiting} · Требуют внимания: ${this.attention.length}</p>` : nothing}
      ${this.messages()}
      <div aria-busy=${this.queueLoading}>${this.queueItems === null ? this.queueLoading ? html`<span class="preloader" role="status" aria-label="Загрузка списка удалений">Читаем очередь</span>` : nothing : !items.length ? html`<p>Очередь пуста</p>` : items.map(job => html`
        <article class="queue-item" data-request-id=${job.requestId} aria-label=${`Удаление ${job.branch ?? 'Detached HEAD'} ${job.directory}`} aria-busy=${job.state === 'Running'}>
           <div class="toolbar"><strong>${job.branch ?? 'Detached HEAD'}</strong><span class=${['Failed', 'Unknown'].includes(job.state) ? 'error' : 'hint'}>${job.archiveOnly && job.state === 'Completed' ? 'Архив создан, worktree сохранён' : job.archiveOnly && job.state === 'Failed' ? 'Архив не подтверждён' : (job.archiveOnly || job.archiveWorktree) && job.state === 'Running' ? 'Архивируем…' : job.archiveWorktree && job.state === 'Completed' ? 'Прежнее архивирование с удалением завершено' : job.state === 'Canceled' && job.archive?.deletionStarted ? 'Продолжение отменено' : (job.cleanupMissing ? cleanupLabels[job.state] : null) ?? stateLabels[job.state] ?? job.state}${job.position ? ` · № ${job.position}` : ''}</span></div>
          <p class="path"><code>${job.directory}</code></p>
          ${job.includeIgnored ? html`<p class="error">Включая игнорируемые файлы — без архива</p>` : nothing}
          ${job.cleanupMissing ? html`<p class="hint">Только регистрация отсутствующей папки. Ветка и история сохраняются.</p>` : nothing}
          ${job.archivePath ? html`<details><summary>Архив метаданных Git</summary><p class="path"><code>${job.archivePath}</code></p></details>` : nothing}
           ${job.archive?.archives.length ? html`<p class="hint">История архивов</p>${job.archive.archives.map(file => this.archiveView(job, file))}` : nothing}
            ${job.archive?.inboxCleanupError ? html`<p class="hint" role="status">${job.archive.inboxCleanupError} ${job.archiveOnly ? 'Закрытие прежнего обращения будет проверено в фоне.' : 'Прежнее обращение сохранено без нового ответа и отмены; локальный повтор от AInbox не зависит.'}</p>` : nothing}
           ${job.state === 'Running' ? html`<span class="preloader" role="status" aria-label=${job.archiveOnly ? 'Архивирование worktree' : 'Удаление worktree'}>${job.archiveOnly ? 'Архивируем…' : 'Удаляем…'}</span>` : nothing}
           ${['AwaitingDecision', 'AwaitingDelivery', 'Deferred'].includes(job.state) ? nothing : this.jobMessage(job)}
          ${this.decisionActions(job)}
          ${job.state === 'Reconciled' ? html`<p>${job.recovery?.message}</p>` : nothing}
          ${job.recoveryOf ? html`<details><summary>Продолжение прерванного удаления</summary><p>Прежняя операция: <code>${job.recoveryOf}</code>. Её квитанция сохранена, Git-действие не повторялось.</p></details>` : nothing}
          ${job.recovery?.continuedBy ? html`<p class="hint">Связанное продолжение: <code>${job.recovery.continuedBy}</code>. Его результат показан отдельной операцией.</p>` : nothing}
          ${job.state === 'Continued' && job.recovery?.deliveryError ? html`<p class="error">Сверка применения решения AInbox ещё не подтверждена: ${job.recovery.deliveryError}. Связанное продолжение уже сохранено, повтор не создаётся.</p>` : nothing}
          ${job.archive?.mutationId && job.state === 'Unknown' ? html`<p class="hint">Квитанция попытки: <code>${job.archive.mutationId}</code></p>` : nothing}
          ${job.state === 'Waiting' ? html`<button @click=${() => this.cancelJob(job)} ?disabled=${this.busy || !!this.pending || !!this.queueError}>Убрать из очереди</button>` : nothing}
          ${job.state === 'Unknown' ? this.recoveryActions(job) : nothing}
        </article>`)}</div>
      ${history.length ? html`<p class="hint">Показаны последние ${history.length} завершённых или отменённых операций; полная история хранится на сервере.</p>` : nothing}
    </dialog>`;
  }
}
customElements.define('tg-worktree-removal-queue', RemovalQueuePanel);
