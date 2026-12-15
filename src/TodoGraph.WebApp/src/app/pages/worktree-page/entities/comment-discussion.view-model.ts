import { computed, signal } from '@angular/core';
import { HttpErrorResponse } from '@angular/common/http';
import { apiErrorMessage } from '../../../shared/utils/api-error-message';
import { WorktreeReviewApiServiceInterface } from '../shared/services/worktree-review-api.service.interface';
import { CommentActionRequest, CommentDiscussion, CommentExecution, WorktreeComment } from './worktree-review.model';

type Pending = { kind: 'action'; request: CommentActionRequest } | { kind: 'control'; id: number; request: { requestId: string; action: string; expectedRevision: number } };
const active = (state: string) => ['Queued', 'CreatingChat', 'Running', 'Uncertain'].includes(state);
const stateLabel = (state: string) => ({ Queued: 'Ожидает свободный worktree', CreatingChat: 'Подготовка исполнителя', Running: 'Вносятся правки', Completed: 'Правки выполнены', Blocked: 'Нужны вводные или исправление', Cancelled: 'Остановлено', Interrupted: 'Прервано', Uncertain: 'Исход исполнения не подтверждён' })[state] ?? state;

export class CommentDiscussionViewModel {
  private readonly state = signal<CommentDiscussion>({ items: [], runId: null });
  private readonly pending = signal<Pending | null>(null);
  private readonly storageBlocked = signal(false);
  private readonly key: string;
  private disposed = false;
  private timer: number | null = null;
  readonly loading = signal(false);
  readonly loaded = signal(false);
  readonly lastUpdated = signal<string | null>(null);
  readonly updatedLabel = computed(() => this.lastUpdated() ? new Date(this.lastUpdated()!).toLocaleTimeString('ru-RU') : '');
  readonly busy = signal(false);
  readonly error = signal<string | null>(null);
  readonly notice = signal<string | null>(null);
  readonly text = signal('');
  readonly uncertain = computed(() => !!this.pending() && !this.busy());
  readonly recoveryBlocked = this.storageBlocked.asReadonly();
  readonly items = computed(() => this.state().items.map(item => ({ ...item,
    label: item.request.action === 'Accept' ? 'Приняли предложение' : item.request.action === 'Reject' ? 'Отклонили предложение' : 'Сообщение',
    date: new Date(item.createdAt).toLocaleString('ru-RU'), stateLabel: item.error ? 'Не запущено: ' + item.error : item.execution ? stateLabel(item.execution.status) : item.receipt ? null : 'Результат отправки не подтверждён',
     active: !!item.execution && active(item.execution.status) })));
  readonly currentReplySequence = computed(() => this.target()?.latestReply?.sequence ?? null);
  private readonly previousTurnLimit = signal(6);
  readonly currentActions = computed(() => this.items().filter(item => item.request.replySequence === this.currentReplySequence()));
  private readonly allPreviousTurns = computed(() => {
    const actions = this.items();
    const groups = new Map<number, { sequence: number; replyText: string; actions: typeof actions }>();
    for (const item of actions) {
      const sequence = item.request.replySequence;
      if (sequence === this.currentReplySequence()) continue;
      let group = groups.get(sequence);
      if (!group) { group = { sequence, replyText: item.replyText, actions: [] }; groups.set(sequence, group); }
      group.actions.push(item);
    }
    return [...groups.values()].sort((left, right) => left.sequence - right.sequence);
  });
  readonly previousTurns = computed(() => {
    const turns = this.allPreviousTurns(), latestExecution = this.latestExecution();
    // Keep the initial analysis, complete recent exchanges, and every operation
    // needing attention. Never hide a human question when its answer arrives.
    return turns.filter((turn, index) => index === 0 || index >= turns.length - this.previousTurnLimit() ||
      turn.actions.some(item => item.active || !item.receipt && !item.error || !!item.execution && item.execution.id === latestExecution?.id));
  });
  readonly hiddenPreviousTurns = computed(() => this.allPreviousTurns().length - this.previousTurns().length);
  showPreviousMessages(): void { this.previousTurnLimit.update(count => count + 6); }
  readonly executionActive = computed(() => this.state().items.some(item => !!item.execution && active(item.execution.status)));
  readonly latestExecution = computed(() => this.state().items.slice().reverse().find(item => item.execution)?.execution ?? null);
  readonly latestExecutionReplySequence = computed(() => this.state().items.slice().reverse().find(item => item.execution)?.request.replySequence ?? null);
  readonly needsAttention = computed(() => this.uncertain() || this.storageBlocked() || !!this.error() || this.latestExecution()?.status === 'Blocked' || this.latestExecution()?.status === 'Uncertain');
  readonly blocked = computed(() => this.loading() || this.busy() || !!this.pending() || this.storageBlocked() || !this.loaded() || !!this.error() || this.executionActive());
  readonly canReply = computed(() => !this.blocked() && !!this.target()?.latestReply?.reply && !this.target()?.resolved && !!this.profile().model && !!this.text().trim());
  readonly canReject = computed(() => !this.blocked() && !!this.target()?.latestReply?.reply && !this.target()?.resolved);
  readonly canAccept = computed(() => this.canReject() && !!this.profile().model && !this.state().items.some(item => item.request.action === 'Accept' && item.request.replySequence === this.target()?.latestReply?.sequence && !item.error));

  constructor(private readonly api: WorktreeReviewApiServiceInterface, private readonly projectId: string, readonly commentId: string,
    private readonly directory: string, private readonly target: () => WorktreeComment | undefined,
    private readonly profile: () => { model: string; variant: string }, private readonly changed: () => Promise<void>) {
    this.key = `todograph:comment-discussion:v1:${projectId}:${directory}:${commentId}`;
    try {
      this.text.set(sessionStorage.getItem(this.key + ':draft') ?? '');
      const value = JSON.parse(sessionStorage.getItem(this.key + ':pending') ?? 'null') as Pending | null;
      if (value && (!['action', 'control'].includes(value.kind) || !/^[0-9a-f-]{36}$/i.test(value.request?.requestId ?? '') ||
        value.kind === 'action' && !['Reply', 'Reject', 'Accept'].includes(value.request.action))) throw new Error('Invalid pending');
      this.pending.set(value);
    } catch { this.storageBlocked.set(true); this.error.set('Не удалось прочитать сохранённый запрос. Новые действия заблокированы; проверьте историю.'); }
  }
  edit(text: string): void { this.text.set(text); try { sessionStorage.setItem(this.key + ':draft', text); } catch { this.error.set('Черновик остаётся на экране, но не сохранён в хранилище вкладки.'); } }
  async load(): Promise<void> {
    if (this.loading() || this.disposed) return; this.loading.set(true);
    try {
      const previous = this.latestExecution();
      const state = await this.api.discussion(this.projectId, this.commentId, this.directory);
      if (!this.disposed) {
        this.state.set(state); this.loaded.set(true); this.lastUpdated.set(new Date().toISOString()); if (!this.storageBlocked()) this.error.set(null);
        const current = this.latestExecution();
        if (previous && active(previous.status) && current && !active(current.status)) void this.changed();
      }
    }
    catch (error) { if (!this.disposed) this.error.set(apiErrorMessage(error, 'Не удалось прочитать обсуждение. Действия не запускались.')); }
    finally {
      this.loading.set(false); if (this.timer !== null) window.clearTimeout(this.timer);
      this.timer = !this.disposed && this.executionActive() ? window.setTimeout(() => void this.load(), 1800) : null;
    }
  }
  act(action: CommentActionRequest['action']): Promise<void> {
    const item = this.target(), profile = this.profile();
    if (!item?.latestReply || action === 'Reply' && !this.canReply() || action === 'Accept' && !this.canAccept() || action === 'Reject' && !this.canReject()) return Promise.resolve();
    return this.send({ kind: 'action', request: { requestId: crypto.randomUUID(), action, expectedRevision: item.revision,
      replySequence: item.latestReply.sequence, text: this.text().trim(), model: profile.model, variant: profile.variant || null, expectedRunId: this.state().runId } });
  }
  control(execution: CommentExecution, action: 'stop' | 'reconcile'): Promise<void> {
    if (this.busy() || this.pending() || this.storageBlocked()) return Promise.resolve();
    return this.send({ kind: 'control', id: execution.id, request: { requestId: crypto.randomUUID(), action, expectedRevision: execution.revision } });
  }
  retry(): Promise<void> { const pending = this.pending(); return pending && !this.busy() ? this.send(pending) : Promise.resolve(); }
  acknowledgeStorage(): void {
    if (this.busy()) return;
    try { sessionStorage.removeItem(this.key + ':pending'); this.pending.set(null); this.storageBlocked.set(false); this.error.set(null); void this.load(); }
    catch { this.error.set('Хранилище недоступно; новые действия остаются заблокированы.'); }
  }
  private async send(pending: Pending): Promise<void> {
    try { sessionStorage.setItem(this.key + ':pending', JSON.stringify(pending)); }
    catch { this.error.set('RequestId не сохранён. Действие не отправлено.'); return; }
    this.pending.set(pending); this.busy.set(true); this.error.set(null); this.notice.set(null);
    try {
      const receipt = (pending.kind === 'action' ? await this.api.commentAction(this.projectId, this.commentId, pending.request)
        : await this.api.controlCommentExecution(this.projectId, pending.id, pending.request)) as { requestId?: string; id?: number; action?: string; jobId?: string; commentIds?: string[] };
      if (pending.kind === 'action' && pending.request.action === 'Reply' && (receipt.requestId !== pending.request.requestId || receipt.commentIds?.length !== 1 || receipt.commentIds[0] !== this.commentId) ||
        pending.kind === 'action' && pending.request.action === 'Reject' && (receipt.requestId !== pending.request.requestId || receipt.action !== 'Reject') ||
        pending.kind === 'action' && pending.request.action === 'Accept' && (receipt.requestId !== pending.request.requestId || !receipt.id) ||
        pending.kind === 'control' && receipt.id !== pending.id) throw new Error('Квитанция действия не подтверждена.');
      sessionStorage.removeItem(this.key + ':pending'); this.pending.set(null);
      if (pending.kind === 'action' && this.text().trim() === pending.request.text) { sessionStorage.removeItem(this.key + ':draft'); this.text.set(''); }
      this.notice.set(pending.kind === 'control' ? 'Состояние исполнения проверено.' : pending.request.action === 'Accept' ? 'Предложение принято и передано штатному исполнителю. Без коммита и push.' : pending.request.action === 'Reject' ? 'Предложение отклонено. Код не менялся.' : 'Ваш ответ сохранён и передан ИИ только по этому замечанию.');
      await this.load(); await this.changed();
    } catch (error) {
      if (error instanceof HttpErrorResponse && [400, 403, 404, 409].includes(error.status) && pending.kind === 'action') {
        await this.load();
        const recorded = this.state().items.find(item => item.request.requestId === pending.request.requestId);
        if (this.loaded() && !this.error() && (!recorded || recorded.error)) {
          sessionStorage.removeItem(this.key + ':pending'); this.pending.set(null);
        }
      }
      this.error.set(apiErrorMessage(error, 'Не удалось подтвердить действие.') + (this.pending() ? ' Проверяйте только исходный запрос, не создавайте новый.' : ''));
    } finally { this.busy.set(false); }
  }
  dispose(): void { this.disposed = true; if (this.timer !== null) window.clearTimeout(this.timer); }
}
