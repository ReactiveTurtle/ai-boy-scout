import { computed, signal } from '@angular/core';
import { StageAutomationApiServiceInterface } from '../../../shared/services/stage-automation-api.service.interface';
import { apiErrorMessage } from '../../../shared/utils/api-error-message';
import { StageScriptsModel } from './stage-scripts.model';

const states: Record<string, string> = { Pending: 'Ожидает', Running: 'Выполняется', Succeeded: 'Выполнен', Failed: 'Ошибка',
  Cancelled: 'Отменён', TimedOut: 'Превышен таймаут', Unknown: 'Исход неизвестен' };
export class StageScriptsViewModel {
  private readonly model = signal<StageScriptsModel>({ plans: [], loading: true, error: null });
  private timer: ReturnType<typeof setTimeout> | null = null;
  private disposed = false;
  private refreshing = false;
  readonly error = computed(() => this.model().error);
  readonly loading = computed(() => this.model().loading);
  readonly settingsLink: string;
  readonly plans = computed(() => this.model().plans.filter(plan => plan.attempts.length).map(plan => ({ ...plan,
    attempts: plan.attempts.map(attempt => ({ ...attempt, phaseLabel: attempt.phase === 'Before' ? 'До этапа' : 'После этапа',
      stateLabel: states[attempt.state] ?? attempt.state, failed: ['Failed', 'Cancelled', 'TimedOut', 'Unknown'].includes(attempt.state) })),
  })));
  private readonly current = computed(() => {
    const context = this.context();
    return this.plans().find(plan => context.executionId ? plan.executionId === context.executionId : plan.runId === context.runId);
  });
  readonly failed = computed(() => this.current()?.attempts.some(attempt => attempt.failed) ?? false);
  readonly summary = computed(() => {
    const attempts = this.current()?.attempts ?? [];
    if (!attempts.length) return 'В текущем этапе нет скриптов';
    const failed = attempts.filter(attempt => attempt.failed).length;
    if (failed) return `Требуется внимание: ${failed}`;
    if (attempts.some(attempt => attempt.state === 'Running')) return 'Выполняются';
    const completed = attempts.filter(attempt => attempt.state === 'Succeeded').length;
    return `Выполнено ${completed} из ${attempts.length}`;
  });
  constructor(private readonly api: StageAutomationApiServiceInterface, private readonly projectId: string, private readonly taskId: string,
    private readonly context: () => { executionId: string | null; runId: string | null }) { this.settingsLink = `/projects/${projectId}/settings`; }
  async refresh(): Promise<void> {
    if (this.disposed || this.refreshing) return;
    this.refreshing = true;
    this.model.update(model => ({ ...model, loading: true }));
    if (this.timer) { clearTimeout(this.timer); this.timer = null; }
    try {
      const plans = await this.api.history(this.projectId, this.taskId);
      if (!this.disposed) this.model.set({ plans, loading: false, error: null });
    } catch (error) {
      if (!this.disposed) this.model.update(model => ({ ...model, loading: false, error: apiErrorMessage(error, 'Не удалось обновить состояние скриптов; показаны последние полученные данные.') }));
    } finally { this.refreshing = false; if (!this.disposed) this.timer = setTimeout(() => void this.refresh(), 2000); }
  }
  dispose(): void { this.disposed = true; if (this.timer) clearTimeout(this.timer); }
}
