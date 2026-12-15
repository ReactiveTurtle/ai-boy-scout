import { computed, signal } from '@angular/core';
import { TaskObservationModel } from '../../../shared/models/task-observation.models';
import { TodoGraphApiServiceInterface } from '../../../shared/services/todo-graph-api.service.interface';
import { apiErrorMessage } from '../../../shared/utils/api-error-message';

const statuses: Record<TaskObservationModel['status'], string> = {
  Pending: 'Событие сохранено', Reviewing: 'Координатор разбирает событие', Published: 'Только предложение', Failed: 'Разбор недоступен',
};

export class TaskObservationsViewModel {
  private readonly model = signal({ items: [] as TaskObservationModel[], cursor: null as number | null });
  readonly items = computed(() => this.model().items.map(item => ({ ...item, statusLabel: statuses[item.status],
    pending: item.status === 'Pending' || item.status === 'Reviewing',
    timeLabel: new Date(item.observedAt).toLocaleTimeString('ru-RU', { hour: '2-digit', minute: '2-digit' }),
    detectedLabel: new Date(item.observedAt).toLocaleString('ru-RU'),
  })));
  readonly hasMore = computed(() => this.model().cursor !== null);
  readonly oldestLoaded = computed(() => this.model().items.at(-1)?.observedAt);
  readonly error = signal<string | null>(null);
  readonly retrying = signal<number | null>(null);
  private reading = false;
  private loading = false;
  private disposed = false;
  private revision = 0;

  constructor(private readonly api: TodoGraphApiServiceInterface, private readonly projectId: string, private readonly taskId: string) {}

  async refresh(): Promise<void> {
    if (this.reading || this.loading || this.disposed) return;
    this.reading = true;
    const revision = this.revision, oldest = this.model().items.at(-1)?.id;
    try {
      let page = await this.api.getTaskObservations(this.projectId, this.taskId, null);
      const items = [...page.items];
      while (oldest !== undefined && page.nextCursor !== null && page.items.length && page.items.at(-1)!.id > oldest) {
        page = await this.api.getTaskObservations(this.projectId, this.taskId, page.nextCursor); items.push(...page.items);
      }
      // Replace the loaded range: a superseded pending result disappears, not a stale local bubble.
      if (!this.disposed && this.revision === revision) { this.model.set({ items, cursor: page.nextCursor }); this.error.set(null); }
    } catch (error) { if (!this.disposed) this.error.set(apiErrorMessage(error, 'Наблюдения временно недоступны. Отправка сообщений работает отдельно.')); }
    finally { this.reading = false; }
  }
  async loadMore(): Promise<void> {
    const cursor = this.model().cursor;
    if (cursor === null || this.loading || this.disposed) return;
    this.loading = true;
    const revision = ++this.revision;
    try {
      const page = await this.api.getTaskObservations(this.projectId, this.taskId, cursor);
      if (!this.disposed && this.revision === revision) this.model.update(value => ({ items:
        [...new Map([...value.items, ...page.items].map(item => [item.id, item])).values()].sort((a, b) => b.id - a.id), cursor: page.nextCursor }));
    } catch (error) { if (!this.disposed) this.error.set(apiErrorMessage(error, 'Не удалось загрузить прежние наблюдения.')); }
    finally { this.loading = false; }
  }
  async retry(id: number): Promise<void> {
    if (this.retrying() !== null) return;
    this.retrying.set(id); this.revision++; this.error.set(null);
    try { await this.api.retryTaskObservation(this.projectId, this.taskId, id); this.revision++; await this.refresh(); }
    catch (error) { if (!this.disposed) { this.error.set(apiErrorMessage(error, 'Не удалось повторить наблюдение.')); void this.refresh(); } }
    finally { this.retrying.set(null); }
  }
  dispose(): void { this.disposed = true; }
}
