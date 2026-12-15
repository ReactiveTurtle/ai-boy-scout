import { computed, signal } from '@angular/core';
import { TaskSupplementModel } from '../../../shared/models/task-supplement.models';
import { TodoGraphApiServiceInterface } from '../../../shared/services/todo-graph-api.service.interface';
import { apiErrorMessage } from '../../../shared/utils/api-error-message';
import { TaskObservationsViewModel } from './task-observations.view-model';

const statuses: Record<TaskSupplementModel['status'], string> = {
  Pending: 'Сообщение сохранено · ожидает разбора', Reviewing: 'Координатор разбирает сообщение', Applying: 'Применяем решение координатора',
  Applied: 'Решение применено', Recorded: 'Учтено для продолжения', Failed: 'Не удалось применить',
};

export class TaskSupplementsViewModel {
  readonly observations: TaskObservationsViewModel;
  private readonly model = signal({ items: [] as TaskSupplementModel[], cursor: null as number | null });
  readonly items = computed(() => this.model().items.map(item => ({ ...item,
    statusLabel: statuses[item.status] ?? item.status, createdAtLabel: new Date(item.createdAt).toLocaleString('ru-RU'),
    chatUrl: item.chatId ? `/api/opencode/chats/${encodeURIComponent(item.chatId)}` : null,
    images: (item.images ?? []).map(image => ({ ...image, url: `/api/projects/${this.projectId}/tasks/${this.taskId}/supplements/${item.id}/images/${image.id}` })),
  })));
  readonly hasMore = computed(() => this.model().cursor !== null || this.observations.hasMore());
  readonly conversation = computed(() => {
    const items = [...this.items()].reverse();
    return items.map((item, index) => ({ ...item,
      isUserMessage: item.source === 'TaskChat',
      authorLabel: item.source === 'TaskChat' ? 'Вы' : item.source === 'PluginAction' ? 'Согласованное действие плагина' : item.source === 'Agent' ? 'Сообщение агента' : 'Обращение · источник не указан',
      authorIcon: item.source === 'TaskChat' ? 'person_outline' : item.source === 'Agent' ? 'smart_toy' : 'chat_bubble_outline',
      timeLabel: new Date(item.createdAt).toLocaleTimeString('ru-RU', { hour: '2-digit', minute: '2-digit' }),
      dayLabel: new Date(item.createdAt).toLocaleDateString('ru-RU') === new Date().toLocaleDateString('ru-RU') ? 'Сегодня'
        : new Date(item.createdAt).toLocaleDateString('ru-RU', { day: 'numeric', month: 'long', year: 'numeric' }),
      startsDay: index === 0 || new Date(item.createdAt).toLocaleDateString('ru-RU') !== new Date(items[index - 1].createdAt).toLocaleDateString('ru-RU'),
      longMessage: item.text.length > 850, preview: item.text.slice(0, 320).trimEnd() + '…',
      pending: ['Pending', 'Reviewing', 'Applying'].includes(item.status),
      showReply: !item.chatId || item.chatId !== items[index + 1]?.chatId || item.reason !== items[index + 1]?.reason || item.assignment !== items[index + 1]?.assignment || item.status !== items[index + 1]?.status,
    }));
  });
  readonly pendingCount = computed(() => this.items().filter(item => ['Pending', 'Reviewing', 'Applying'].includes(item.status)).length);
  readonly feed = computed(() => {
    // Do not expose older entries from one stream across an unloaded gap in the other.
    const boundaries = [this.model().cursor !== null ? this.model().items.at(-1)?.createdAt : undefined,
      this.observations.hasMore() ? this.observations.oldestLoaded() : undefined].filter((at): at is string => !!at).map(at => Date.parse(at));
    const since = boundaries.length ? Math.max(...boundaries) : -Infinity;
    const entries = [...this.conversation().map(item => ({ kind: 'supplement' as const, key: `supplement-${item.id}`, at: item.createdAt, item })),
      ...this.observations.items().map(item => ({ kind: 'observation' as const, key: `observation-${item.id}`, at: item.observedAt, item }))]
      .filter(entry => Date.parse(entry.at) >= since).sort((a, b) => Date.parse(a.at) - Date.parse(b.at) ||
        (a.kind === b.kind ? a.item.id - b.item.id : a.key.localeCompare(b.key)));
    return entries.map((entry, index) => ({ ...entry,
      startsDay: index === 0 || new Date(entry.at).toLocaleDateString('ru-RU') !== new Date(entries[index - 1].at).toLocaleDateString('ru-RU'),
      dayLabel: new Date(entry.at).toLocaleDateString('ru-RU') === new Date().toLocaleDateString('ru-RU') ? 'Сегодня'
        : new Date(entry.at).toLocaleDateString('ru-RU', { day: 'numeric', month: 'long', year: 'numeric' }),
    }));
  });
  readonly pendingMessage = signal<{ id: string; text: string } | null>(null);
  readonly outgoing = computed(() => {
    const message = this.pendingMessage();
    return message && !this.items().some(item => item.requestId === message.id) ? message : null;
  });
  readonly draft = signal('');
  readonly images = signal<readonly File[]>([]);
  readonly sending = signal(false);
  readonly loading = signal(false);
  readonly error = signal<string | null>(null);
  readonly historyError = signal<string | null>(null);
  readonly success = signal<string | null>(null);
  readonly retrying = signal<number | null>(null);
  readonly focusRequest = signal(0);
  focusComposer(): void { this.focusRequest.update(value => value + 1); }
  private runId: string | null = null;
  private request: { id: string; runId: string; text: string; images: readonly File[] } | null = null;
  private disposed = false;
  private reading = false;
  private revision = 0;
  private readonly timer: number;

  readonly pluginContext = computed(() => ({ projectId: this.projectId, ownerId: this.taskId, decisionAnchor: '#development-stage-actions' }));
  readonly pluginManaged = signal(false);
  constructor(private readonly api: TodoGraphApiServiceInterface, readonly projectId: string, readonly taskId: string) {
    this.observations = new TaskObservationsViewModel(api, projectId, taskId);
    this.timer = window.setInterval(() => void this.refresh(), 2000);
  }
  setRun(id: string | null): void { this.runId = id; if (id) void this.refresh(); }
  edit(value: string): void { this.draft.set(value); this.error.set(null); this.success.set(null); }

  async submit(): Promise<void> {
    const text = this.draft().trim();
    if (!this.runId || this.sending() || !text || this.draft().length > 8000) return;
    const images = this.images();
    if (!this.request || this.request.text !== text || this.request.runId !== this.runId || this.request.images !== images)
      this.request = { id: crypto.randomUUID(), runId: this.runId, text, images };
    const request = this.request;
    this.revision++;
    this.sending.set(true); this.pendingMessage.set({ id: request.id, text }); this.error.set(null); this.success.set(null);
    try {
      const saved = await this.api.submitTaskSupplement(this.projectId, this.taskId, request.id, request.runId, request.text, request.images);
      if (this.disposed) return;
      this.revision++;
      this.merge([saved]); this.draft.set(''); this.images.set([]); this.request = null;
      this.success.set('Сообщение сохранено. Можно написать ещё, не дожидаясь ответа координатора.');
    } catch (error) {
      if (!this.disposed) this.error.set(apiErrorMessage(error, 'Не удалось подтвердить сохранение дополнения. Черновик сохранён; повторная отправка без изменений не создаст дубль.'));
    } finally { this.sending.set(false); this.pendingMessage.set(null); }
  }

  async refresh(): Promise<void> {
    if (this.pluginManaged()) return;
    if (this.runId && !this.disposed) void this.observations.refresh();
    if (!this.runId || this.disposed || this.reading || this.loading()) return;
    this.reading = true;
    const revision = this.revision;
    const oldestLoaded = this.model().items.at(-1)?.id;
    try {
      let page = await this.api.getTaskSupplements(this.projectId, this.taskId, null);
      const items = [...page.items];
      // Refresh the loaded range, not just the first page: old active rows can change,
      // and a burst of new messages must not leave a gap between the head and history.
      while (oldestLoaded !== undefined && page.nextCursor !== null && page.items.length && page.items.at(-1)!.id > oldestLoaded) {
        page = await this.api.getTaskSupplements(this.projectId, this.taskId, page.nextCursor);
        items.push(...page.items);
      }
      if (!this.disposed && revision === this.revision) {
        this.merge(items);
        this.model.update(value => ({ ...value, cursor: page.nextCursor }));
        this.historyError.set(null);
      }
    } catch (error) {
      if (!this.disposed) this.historyError.set(apiErrorMessage(error, 'История дополнений временно недоступна.'));
    } finally { this.reading = false; }
  }

  async loadMore(): Promise<void> {
    if (this.loading() || this.disposed) return;
    this.revision++;
    this.loading.set(true);
    try { await Promise.all([this.loadOlderSupplements(), this.observations.loadMore()]); }
    finally { this.loading.set(false); }
  }
  private async loadOlderSupplements(): Promise<void> {
    const cursor = this.model().cursor;
    if (cursor === null) return;
    const revision = this.revision;
    try {
      const page = await this.api.getTaskSupplements(this.projectId, this.taskId, cursor);
      if (!this.disposed && revision === this.revision) { this.merge(page.items); this.model.update(value => ({ ...value, cursor: page.nextCursor })); }
    } catch (error) { if (!this.disposed) this.historyError.set(apiErrorMessage(error, 'Не удалось загрузить прежние дополнения.')); }
  }

  async retry(id: number): Promise<void> {
    if (this.retrying() !== null) return;
    this.retrying.set(id); this.error.set(null);
    this.revision++;
    try { await this.api.retryTaskSupplement(this.projectId, this.taskId, id); this.revision++; await this.refresh(); }
    catch (error) { if (!this.disposed) this.error.set(apiErrorMessage(error, 'Не удалось повторить обработку дополнения.')); }
    finally { this.retrying.set(null); }
  }
  dispose(): void { this.disposed = true; this.observations.dispose(); window.clearInterval(this.timer); }
  private merge(items: TaskSupplementModel[]): void {
    this.model.update(value => ({ ...value, items: [...new Map([...value.items, ...items].map(item => [item.id, item])).values()].sort((a, b) => b.id - a.id) }));
  }
}
