import { Signal, computed, signal } from '@angular/core';
import { OpenCodeInboxItemModel, OpenCodePermissionReply, ProcessRunStatus } from '../../../shared/models/todo-graph.models';
import { OpenCodeInboxServiceInterface } from '../../../shared/services/open-code-inbox.service.interface';
import { apiErrorMessage } from '../../../shared/utils/api-error-message';
import { emptyInboxPageModel, InboxFilter, InboxPageModel, InboxSessionReplyDraft, ProcessInboxPresentation } from './inbox.model';
import { TodoGraphApiServiceInterface } from '../../../shared/services/todo-graph-api.service.interface';
import { requiresInboxAttention } from '../../../shared/utils/inbox-attention';
import { QuestionReply } from '../../../shared/components/opencode-question-form/opencode-question-form.component';
import { InboxExitKind, InboxMotionServiceInterface } from '../shared/services/inbox-motion.service.interface';
import { InboxSoundServiceInterface } from '../../../shared/services/inbox-sound.service.interface';

const processStates: Partial<Record<ProcessRunStatus, ProcessInboxPresentation>> = {
  WaitingForUser: { label: 'Ожидает ответа', heading: 'Для продолжения нужны ваши данные', message: 'Ответьте агенту в форме ниже.', icon: 'help_outline', tone: 'waiting' },
  Blocked: { label: 'Ошибка', heading: 'Процесс приостановлен из-за ошибки', message: 'Не удалось продолжить этап. Откройте задачу, чтобы проверить причину и доступные действия.', icon: 'error_outline', tone: 'error' },
  WaitingForGitLabReview: { label: 'Ожидает GitLab review', heading: 'Процесс ожидает GitLab review', message: 'Откройте задачу, чтобы проверить состояние review и доступное продолжение.', icon: 'rate_review', tone: 'waiting' },
  Completed: { label: 'Завершён', heading: 'Процесс завершён', message: 'Все этапы процесса выполнены. Результаты и история доступны в задаче.', icon: 'check_circle', tone: 'completed' },
  Stopping: { label: 'Останавливается', heading: 'Процесс останавливается', message: 'Выполняется остановка текущего запуска. Состояние обновится автоматически.', icon: 'hourglass_empty', tone: 'stopped' },
  Stopped: { label: 'Остановлен', heading: 'Процесс остановлен', message: 'Текущий запуск остановлен. Результаты и история сохранены в задаче.', icon: 'stop', tone: 'stopped' },
};

export class InboxViewModel {
  private readonly model = signal(emptyInboxPageModel());
  readonly items: OpenCodeInboxServiceInterface['items'];
  readonly loading: OpenCodeInboxServiceInterface['loading'];
  readonly available: OpenCodeInboxServiceInterface['available'];
  readonly pendingCount: OpenCodeInboxServiceInterface['pendingCount'];
  readonly error: Signal<string | null>;
  readonly filter = computed(() => this.model().filter);
  readonly query = computed(() => this.model().query);
  readonly checkingConnection = computed(() => this.model().checkingConnection);
  readonly connectionItems = computed(() => this.items().filter(item => this.isConnectionWait(item)));
  private readonly recentConnectionCheck = computed(() => {
    const items = this.connectionItems();
    const check = this.model().connectionCheck;
    return check && check.signature === items.map(item => item.id).join('|') && Date.now() - check.checkedAt < 15000 ? check : null;
  });
  readonly connectionTitle = computed(() => this.recentConnectionCheck()?.reachable ? 'Связь с чатами восстановлена' : 'Нет связи с OpenCode');
  readonly completedCount = computed(() => this.items().filter(item => item.processStatus === 'Completed' || !!item.notification?.readAt).length);
  readonly updatedLabel = computed(() => {
    const updated = this.inbox.lastUpdatedAt();
    return updated === null ? 'Ещё не обновлено' : `Обновлено в ${new Date(updated).toLocaleTimeString('ru-RU', { hour: '2-digit', minute: '2-digit' })}`;
  });
  readonly connectionMessage = computed(() => {
    const items = this.connectionItems();
    const check = this.recentConnectionCheck();
    if (check) {
      return check.reachable
        ? 'Проверенные чаты доступны. Уточняем состояния процессов автоматически.'
        : 'Связь пока не восстановлена. Продолжим проверять исходные чаты автоматически.';
    }
    return `Уточняем состояния процессов: ${items.length}. Пробуем соединение автоматически.`;
  });
  readonly groups = computed(() => {
    const definitions = [
      { key: 'connection', title: 'Ожидают подключения' },
      { key: 'response', title: 'Ожидают вашего ответа' },
      { key: 'notification', title: 'Уведомления' },
      { key: 'error', title: 'Требуют решения' },
      { key: 'review', title: 'Ожидают review' },
      { key: 'stopping', title: 'Останавливаются' },
      { key: 'completed', title: 'Завершённые' },
      { key: 'stopped', title: 'Остановленные' },
    ];
    // Keep filtered cards mounted so searching and switching tabs cannot erase a human's draft.
    return definitions.map(group => {
      const items = this.items().filter(item => this.groupKey(item) === group.key);
      return { ...group, items, visibleCount: items.filter(item => this.isVisible(item)).length };
    });
  });
  readonly visibleCount = computed(() => this.groups().reduce((sum, group) => sum + group.visibleCount, 0));
  readonly soundEnabled = computed(() => this.sound.enabled());
  readonly soundLabel = computed(() => !this.sound.enabled() ? 'Звук выключен' : this.sound.ready() ? 'Звук включён' : 'Звук после нажатия');

  constructor(private readonly inbox: OpenCodeInboxServiceInterface, private readonly api: TodoGraphApiServiceInterface,
    private readonly motion: InboxMotionServiceInterface, private readonly sound: InboxSoundServiceInterface) {
    this.items = computed(() => {
      const held = this.motion.held();
      const items = inbox.items().map(item => held.get(item.id)?.item ?? item);
      const ids = new Set(items.map(item => item.id));
      return [...items, ...[...held.values()].filter(entry => !ids.has(entry.item.id)).map(entry => entry.item)];
    });
    this.loading = inbox.loading;
    this.available = inbox.available;
    this.pendingCount = inbox.pendingCount;
    this.error = computed(() => this.model().actionError ?? inbox.error());
  }

  selectFilter(filter: InboxFilter): void { this.set({ filter }); }
  toggleSound(): void { this.sound.toggle(); }
  exitKind(requestId: string): InboxExitKind | null { return this.motion.held().get(requestId)?.exit ?? null; }
  setQuery(query: string): void { this.set({ query }); }
  clearFilters(): void { this.set({ filter: 'all', query: '' }); }

  isVisible(item: OpenCodeInboxItemModel): boolean {
    if (this.filter() === 'attention' && !requiresInboxAttention(item)) return false;
    if (this.filter() === 'completed' && item.processStatus !== 'Completed' && !item.notification?.readAt) return false;
    const query = this.query().trim().toLocaleLowerCase('ru-RU');
    return !query || [item.taskTitle, item.taskNumber, item.sessionTitle, item.projectDirectory, item.notification?.source, item.notification?.message]
      .some(value => value?.toLocaleLowerCase('ru-RU').includes(query));
  }

  projectLabel(item: OpenCodeInboxItemModel): string {
    if (item.sessionCompletion) return item.projectDirectory.split(/[\\/]/).filter(Boolean).at(-1) || 'Пользовательская сессия OpenCode';
    if (item.notification) return `Источник: ${item.notification.source}`;
    return item.projectDirectory.split(/[\\/]/).filter(Boolean).at(-1) || 'Проект не указан';
  }

  requestLabel(item: OpenCodeInboxItemModel): string {
    if (item.sessionCompletion) return ({ succeeded: 'Сессия завершена', failed: 'Ошибка сессии', interrupted: 'Сессия остановлена' })[item.sessionCompletion.outcome];
    if (item.kind === 'Notification') return 'Уведомление';
    if (this.isConnectionWait(item)) return 'Процесс приостановлен';
    if (item.kind === 'Permission') return 'Запрос доступа';
    if (item.kind === 'Question') return 'Вопрос OpenCode';
    return this.processState(item)?.heading || 'Состояние процесса';
  }

  async checkConnection(): Promise<void> {
    if (this.checkingConnection()) return;
    const items = this.connectionItems();
    const targets = items.filter(item => item.projectId && item.projectTaskId);
    this.set({ checkingConnection: true, actionError: null });
    try {
      const checks = await Promise.allSettled(targets.map(item => this.api.getAgentActivity(item.projectId!, item.projectTaskId!)));
      this.set({ connectionCheck: { signature: items.map(item => item.id).join('|'), checkedAt: Date.now(),
        reachable: targets.length === items.length && targets.length > 0 && checks.every((check, index) => check.status === 'fulfilled' &&
          check.value.runId === targets[index].processRunId && check.value.stageExecutionId !== null && check.value.activity !== null) } });
      await this.inbox.refresh();
    } finally { this.set({ checkingConnection: false }); }
  }

  private isConnectionWait(item: OpenCodeInboxItemModel): boolean {
    return item.kind === 'ProcessState' && item.processStatus === 'Blocked' &&
      !!item.processError?.startsWith('Нет связи с OpenCode; состояние чата неизвестно.');
  }

  private groupKey(item: OpenCodeInboxItemModel): string {
    if (item.kind === 'Notification') return item.notification?.readAt ? 'completed' : 'notification';
    if (this.isConnectionWait(item)) return 'connection';
    if (item.kind !== 'ProcessState' || item.processStatus === 'WaitingForUser') return 'response';
    return ({ Blocked: 'error', WaitingForGitLabReview: 'review', Stopping: 'stopping', Completed: 'completed', Stopped: 'stopped' } as Record<string, string>)[item.processStatus ?? ''] ?? 'response';
  }

  refresh(): Promise<void> {
    this.set({ actionError: null });
    return this.inbox.refresh();
  }

  isSubmitting(requestId: string): boolean {
    return this.model().submittingRequestId === requestId || this.motion.held().has(requestId);
  }

  processState(item: OpenCodeInboxItemModel): ProcessInboxPresentation | null {
    if (item.kind !== 'ProcessState' || !item.processStatus) return null;
    const state = processStates[item.processStatus];
    if (!state) return null;
    if (this.isConnectionWait(item)) return { label: 'Ожидает связи', heading: 'Ожидаем подключения к OpenCode',
      message: item.processError!, icon: 'pause_circle', tone: 'waiting' };
    const details = item.processStatus === 'WaitingForUser' ? item.userPrompt : item.processError;
    return { ...state, message: details?.trim() || state.message };
  }

  async replyToPermission(item: OpenCodeInboxItemModel, reply: OpenCodePermissionReply): Promise<void> {
    await this.submit(item, 'send', () => this.inbox.replyToPermission(item.id, reply));
  }

  async markNotificationRead(item: OpenCodeInboxItemModel): Promise<void> {
    if (item.notification) await this.submit(item, 'read', () => this.inbox.markNotificationRead(item.notification!.id));
  }

  sessionReplyDraft(item: OpenCodeInboxItemModel): InboxSessionReplyDraft {
    if (item.sessionCompletion?.replyStatus === 'Pending') return { open: true, text: item.sessionCompletion.replyText ?? '' };
    return this.model().sessionReplyDrafts[item.id] ?? { open: false, text: '' };
  }

  toggleSessionReply(item: OpenCodeInboxItemModel): void {
    const draft = this.sessionReplyDraft(item);
    this.setSessionReply(item.id, { ...draft, open: !draft.open });
  }

  setSessionReplyText(item: OpenCodeInboxItemModel, text: string): void {
    this.setSessionReply(item.id, { ...this.sessionReplyDraft(item), text });
  }

  async sendSessionReply(item: OpenCodeInboxItemModel): Promise<void> {
    const text = this.sessionReplyDraft(item).text.trim();
    if (!item.notification || !item.sessionCompletion || !text || this.isSubmitting(item.id)) return;
    let sent = false;
    await this.submit(item, 'send', async () => {
      try {
        await this.api.replyToInboxSession(item.notification!.id, text);
        sent = true;
      } finally { await this.inbox.refresh(); }
    });
    if (sent) this.setSessionReply(item.id, { open: false, text: '' });
  }

  private setSessionReply(id: string, draft: InboxSessionReplyDraft): void {
    this.set({ sessionReplyDrafts: { ...this.model().sessionReplyDrafts, [id]: draft } });
  }

  async submitQuestion(item: OpenCodeInboxItemModel, { answers, images }: QuestionReply): Promise<void> {
    if (answers.length !== item.question?.questions.length || answers.some(answer => answer.length === 0)) {
      this.set({ actionError: 'Ответьте на каждый вопрос перед отправкой.' });
      return;
    }
    await this.submit(item, 'send', () => this.inbox.replyToQuestion(item.id, answers, images));
  }

  async rejectQuestion(item: OpenCodeInboxItemModel): Promise<void> {
    await this.submit(item, 'send', () => this.inbox.rejectQuestion(item.id));
  }

  private async submit(item: OpenCodeInboxItemModel, exit: InboxExitKind, operation: () => Promise<void>): Promise<void> {
    if (this.isSubmitting(item.id)) return;
    this.set({ submittingRequestId: item.id, actionError: null });
    try {
      await this.motion.run(item, exit, operation);
      this.set({ submittingRequestId: null });
    } catch (error) {
      this.set({ submittingRequestId: null, actionError: apiErrorMessage(error, 'Не удалось ответить на запрос. Обновите входящие и попробуйте ещё раз.') });
    }
  }

  private set(patch: Partial<InboxPageModel>): void {
    this.model.update(current => ({ ...current, ...patch }));
  }
}
