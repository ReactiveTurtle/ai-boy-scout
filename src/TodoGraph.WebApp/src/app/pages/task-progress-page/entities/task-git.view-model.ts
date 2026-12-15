import { computed, signal } from '@angular/core';
import { TaskGitApiServiceInterface } from '../shared/services/task-git-api.service.interface';
import { TaskGitModel } from './task-git.model';
import { apiErrorMessage } from '../../../shared/utils/api-error-message';

export class TaskGitViewModel {
  private readonly model = signal<TaskGitModel>({ snapshot: null, busy: false, fetching: false, error: null });
  private context: string | null = null;
  private revision = 0;
  private disposed = false;
  private timer: number | null = null;
  readonly busy = computed(() => this.model().busy);
  readonly fetching = computed(() => this.model().fetching);
  readonly error = computed(() => this.model().error);
  readonly ready = computed(() => this.model().snapshot?.state === 'Ready');
  readonly message = computed(() => this.model().snapshot?.message ?? null);
  readonly branch = computed(() => this.ready() ? this.model().snapshot!.detached ? 'Detached HEAD' : this.model().snapshot!.branch ?? 'Ветка не определена' : null);
  readonly worktreePath = computed(() => this.model().snapshot?.worktreePath ?? null);
  readonly originBaseRef = computed(() => this.model().snapshot?.originBaseRef ?? null);
  readonly originError = computed(() => this.model().snapshot?.originError ?? null);
  readonly observedAt = computed(() => this.model().snapshot ? new Date(this.model().snapshot!.observedAt).toLocaleString('ru-RU') : null);
  readonly stateLabel = computed(() => {
    const snapshot = this.model().snapshot;
    if (snapshot?.state !== 'Ready') return null;
    const operation = snapshot.operation ? ({ Rebase: 'Rebase не завершён', Merge: 'Merge не завершён', CherryPick: 'Cherry-pick не завершён', Revert: 'Revert не завершён' })[snapshot.operation] : null;
    if (snapshot.hasConflicts) return ['Есть конфликты', operation].filter(Boolean).join(' · ');
    if (operation) return operation;
    return snapshot.isDirty ? 'Есть локальные изменения' : 'Без локальных изменений';
  });
  readonly needsAttention = computed(() => this.ready() && (this.model().snapshot!.hasConflicts || !!this.model().snapshot!.operation));
  readonly comparison = computed(() => {
    const snapshot = this.model().snapshot;
    return snapshot?.state === 'Ready' && snapshot.ahead !== null && snapshot.behind !== null
      ? { ahead: snapshot.ahead, behind: snapshot.behind } : null;
  });
  readonly freshness = computed(() => {
    const fetched = this.model().snapshot?.originFetchedAt;
    return fetched ? `Последнее получение из origin: ${new Date(fetched).toLocaleString('ru-RU')}`
      : this.comparison() ? 'Локальная копия origin · актуальность не проверена' : 'Данные origin базы ещё не получены';
  });
  readonly canFetch = computed(() => this.ready() && !!this.originBaseRef() && !this.busy());

  constructor(private readonly api: TaskGitApiServiceInterface, private readonly projectId: string, private readonly taskId: string,
    private readonly originUpdated: () => void = () => {}) { }

  setContext(directory: string | null, parentBranch: string | null): void {
    const next = JSON.stringify([directory, parentBranch]);
    if (this.disposed || this.context === next) return;
    this.context = next;
    this.revision++;
    this.model.update(model => ({ ...model, snapshot: null, error: null }));
    void this.refresh();
  }

  async refresh(fetchOrigin = false): Promise<void> {
    if (this.disposed || this.busy() || this.context === null || fetchOrigin && !this.canFetch()) return;
    if (this.timer !== null) window.clearTimeout(this.timer);
    this.timer = null;
    const revision = this.revision;
    this.model.update(model => ({ ...model, busy: true, fetching: fetchOrigin, error: null }));
    try {
      const snapshot = await (fetchOrigin ? this.api.fetchOrigin(this.projectId, this.taskId) : this.api.read(this.projectId, this.taskId));
      if (!this.disposed && revision === this.revision) {
        this.model.update(model => ({ ...model, snapshot }));
        if (fetchOrigin && snapshot.state === 'Ready' && !snapshot.originError) this.originUpdated();
      }
    } catch (error) {
      if (!this.disposed && revision === this.revision)
        this.model.update(model => ({ ...model, error: apiErrorMessage(error, fetchOrigin
          ? 'Не удалось обновить origin базы. Ранее полученные данные не считаются актуальными.' : 'Git-состояние временно недоступно. Показаны последние полученные данные.') }));
    } finally {
      this.model.update(model => ({ ...model, busy: false, fetching: false }));
      if (!this.disposed) {
        if (revision !== this.revision) void this.refresh();
        else this.timer = window.setTimeout(() => void this.refresh(), 15000);
      }
    }
  }

  dispose(): void { this.disposed = true; this.revision++; if (this.timer !== null) window.clearTimeout(this.timer); }
}
