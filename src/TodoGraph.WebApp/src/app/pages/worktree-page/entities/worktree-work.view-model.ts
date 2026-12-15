import { computed, signal } from '@angular/core';
import { HttpErrorResponse } from '@angular/common/http';
import { ProcessModel } from '../../../shared/models/todo-graph.models';
import { apiErrorMessage } from '../../../shared/utils/api-error-message';
import { WorktreeWorkApi } from '../shared/services/worktree-work-api.service.interface';
import { WorkspaceMutation, WorkspaceView } from './worktree-work.model';

const empty = (): WorkspaceView => ({ context: null, run: null, legacyHistory: [] });
export class WorktreeWorkViewModel {
  private readonly state = signal<WorkspaceView>(empty());
  private pending: WorkspaceMutation | null = null;
  private poll: ReturnType<typeof setTimeout> | null = null;
  private disposed = false;
  private revision = 0;
  private directory = '';
  private refreshAgain = false;
  private draftRevision = 0;
  private readonly storageKey: string;
  readonly loading = signal(false);
  readonly busy = signal(false);
  readonly uncertain = signal(false);
  readonly currentLoaded = signal(false);
  readonly commandUncertain = signal(false);
  readonly pendingDirectory = computed(() => this.uncertain() ? this.pending?.request.directory ?? null : null);
  readonly error = signal<string | null>(null);
  readonly description = signal('');
  readonly descriptionDirty = signal(false);
  readonly response = signal('');
  readonly values = signal<Record<string, string>>({});
  readonly catalog = signal<ProcessModel[]>([]);
  readonly catalogLoading = signal(false);
  readonly catalogLoaded = signal(false);
  readonly catalogError = signal<string | null>(null);
  readonly processId = signal('');
  readonly selectedArtifacts = signal<string[]>([]);
  readonly panel = signal<'start' | 'context' | 'results' | null>(null);
  readonly toolsOpen = signal(false);
  openPanel(panel: 'start' | 'context' | 'results'): void { this.toolsOpen.set(false); this.panel.set(panel); if (panel === 'start') this.openProcessDetails(true); }
  togglePanel(panel: 'start' | 'context' | 'results'): void { this.toolsOpen.set(false); if (this.panel() === panel) this.panel.set(null); else this.openPanel(panel); }
  closePanel(): void { this.panel.set(null); }
  readonly context = computed(() => this.state().context);
  readonly run = computed(() => this.state().run);
  readonly hasContent = computed(() => !!this.run() || this.loading() || this.busy() || !!this.error() || !!this.panel() || this.uncertain() || this.commandUncertain());
  readonly legacy = computed(() => this.state().legacyHistory);
  readonly history = computed(() => this.state().history ?? []);
  readonly status = computed(() => ({ Running: 'Выполняется', WaitingForUser: 'Нужен ваш ответ', WaitingForGitLabReview: 'Ожидание GitLab', Completed: 'Завершён', Blocked: 'Заблокирован', Stopping: 'Останавливается', Stopped: 'Остановлен', Superseded: 'История' })[this.run()?.status ?? 'Stopped']);
  readonly active = computed(() => !!this.run() && !['Completed', 'Stopped', 'Superseded'].includes(this.run()!.status));
  readonly canAct = computed(() => this.ready() && this.currentLoaded() && !this.loading() && !this.busy() && !this.uncertain() && !this.commandUncertain());
  readonly canStart = computed(() => this.canAct() && !this.active() && this.catalogLoaded() && !this.catalogLoading() && !this.catalogError() && this.catalog().some(item => item.id === this.processId()));
  readonly currentStage = computed(() => this.run()?.stages.find(x => x.stageId === this.run()?.currentStageId)?.title ?? null);
  readonly chat = computed(() => this.run()?.stageExecutions.find(x => x.executionId === this.run()?.currentStageExecutionId)?.chatUrl ?? null);
  readonly fields = computed(() => this.run()?.currentInboxForm?.fields ?? []);
  readonly actions = computed(() => this.run()?.currentInboxForm?.actions ?? []);
  readonly documents = computed(() => {
    const docs = this.run()?.artifacts.filter(x => x.kind === 'Markdown') ?? [];
    const replaced = new Set(docs.map(x => x.sourceArtifactId)); return docs.filter(x => !replaced.has(x.id));
  });
  constructor(private readonly api: WorktreeWorkApi, readonly projectId: string, private readonly address: () => string, private readonly ready: () => boolean) {
    this.storageKey = `todograph:workspace-command:v1:${projectId}`;
    try { const raw = sessionStorage.getItem(this.storageKey); if (raw) { this.pending = JSON.parse(raw); this.uncertain.set(true); } }
    catch { this.uncertain.set(true); this.error.set('Не удалось восстановить исходную отправку. Новые действия заблокированы; проверьте состояние worktree.'); }
  }
  activate(): void {
    if (this.directory !== this.address()) { this.directory = this.address(); this.revision++; this.currentLoaded.set(false); this.state.set(empty()); this.panel.set(null); this.description.set(''); this.descriptionDirty.set(false); this.response.set(''); this.values.set({}); this.selectedArtifacts.set([]); }
    void this.refresh();
  }
  editDescription(text: string): void { if (!this.descriptionDirty()) this.draftRevision = this.context()?.revision ?? 0; this.description.set(text); this.descriptionDirty.set(true); }
  setValue(id: string, value: string): void { this.values.update(values => ({ ...values, [id]: value })); }
  selectArtifact(id: string, selected: boolean): void { this.selectedArtifacts.update(ids => selected ? [...new Set([...ids, id])] : ids.filter(value => value !== id)); }
  openProcessDetails(open: boolean): void { if (open && !this.catalogLoaded() && !this.catalogLoading()) void this.loadProcesses(); }
  async refresh(): Promise<void> {
    if (this.disposed || !this.address()) return;
    if (this.loading()) { this.refreshAgain = true; return; }
    const revision = this.revision, directory = this.address(); this.loading.set(true);
    try {
      const view = await this.api.read(this.projectId, directory);
      if (this.disposed || revision !== this.revision) return;
      const previous = this.run();
      if (previous?.id !== view.run?.id || previous?.currentStageExecutionId !== view.run?.currentStageExecutionId || previous?.pendingInteractionId !== view.run?.pendingInteractionId) {
        this.response.set(''); this.values.set({}); this.selectedArtifacts.set([]);
      }
      this.state.set(view); this.currentLoaded.set(true); this.commandUncertain.set(false);
      if (!this.descriptionDirty()) this.description.set(view.context?.description ?? '');
    } catch (error) { if (!this.disposed && revision === this.revision) { this.currentLoaded.set(false); this.error.set(apiErrorMessage(error, 'Рабочий контекст недоступен.')); } }
    finally {
      this.loading.set(false); if (this.poll) clearTimeout(this.poll);
      if (!this.disposed && this.refreshAgain) { this.refreshAgain = false; void this.refresh(); }
      else if (!this.disposed && this.active()) this.poll = setTimeout(() => void this.refresh(), 1800);
    }
  }
  async loadProcesses(): Promise<void> {
    if (this.catalogLoading()) return;
    this.catalogLoading.set(true); this.catalogError.set(null);
    try { this.catalog.set(await this.api.processes()); this.catalogLoaded.set(true); }
    catch (error) { this.catalogError.set(apiErrorMessage(error, 'Каталог процессов недоступен.')); }
    finally { this.catalogLoading.set(false); }
  }
  saveDescription(): Promise<void> {
    if (!this.canAct() || !this.descriptionDirty()) return Promise.resolve();
    return this.mutate({ kind: 'description', request: { requestId: crypto.randomUUID(), directory: this.address(), expectedRevision: this.draftRevision, description: this.description() } });
  }
  start(): Promise<void> { return this.canStart() ? this.mutate({ kind: 'process', request: { requestId: crypto.randomUUID(), directory: this.address(), processId: this.processId() } }) : Promise.resolve(); }
  retry(): Promise<void> { return this.pending && !this.busy() ? this.mutate(this.pending) : Promise.resolve(); }
  private async mutate(mutation: WorkspaceMutation): Promise<void> {
    if (this.busy() || this.disposed) return; const revision = this.revision; this.busy.set(true); this.error.set(null);
    const serialized = JSON.stringify(mutation);
    const clearReceipt = () => { if (sessionStorage.getItem(this.storageKey) === serialized) sessionStorage.removeItem(this.storageKey); };
    try {
      sessionStorage.setItem(this.storageKey, serialized); this.pending = mutation; this.uncertain.set(true);
      const receipt = await this.api.mutate(this.projectId, mutation);
      if (receipt.requestId !== mutation.request.requestId || !receipt.workspaceId || mutation.kind === 'process' && !receipt.runId) throw new Error('Unconfirmed receipt');
      clearReceipt(); this.pending = null; this.uncertain.set(false);
      if (mutation.kind === 'description' && revision === this.revision && mutation.request.directory === this.address()) this.descriptionDirty.set(false);
      await this.refresh();
      if (revision === this.revision && mutation.kind === 'process') this.closePanel();
    } catch (error) {
      if (error instanceof HttpErrorResponse && [400, 403, 404, 409].includes(error.status)) {
        clearReceipt(); this.pending = null; this.uncertain.set(false);
        this.error.set(apiErrorMessage(error, 'Действие отклонено. Обновите данные.'));
      } else this.error.set('Исход отправки не подтверждён. Проверьте тем же RequestId; новый запрос не создаётся.');
    } finally { this.busy.set(false); }
  }
  async command(action: string, actionId?: string): Promise<void> {
    const run = this.run(), context = this.context(); if (!run || !context || !this.canAct()) return;
    const revision = this.revision;
    const lastStop = [...run.taskLog].reverse().find(x => x.kind === 'ProcessStopped')?.sequence ?? run.taskLog.at(-1)?.sequence ?? 0;
    const body = action === 'user-response' ? { response: this.response(), expectedRunId: run.id, executionId: run.currentStageExecutionId, interactionId: run.pendingInteractionId }
      : action === 'route-choice' ? { expectedRunId: run.id, executionId: run.currentStageExecutionId, interactionId: run.pendingInteractionId, transitionId: actionId,
        actionId: this.actions().find(item => item.approvalTransitionId === actionId)?.id ?? null, values: this.values(), artifactIds: this.selectedArtifacts() }
      : action === 'continue' ? { expectedRunId: run.id, executionId: run.currentStageExecutionId, interactionId: run.pendingInteractionId, actionId, values: this.values(), artifactIds: this.selectedArtifacts() }
      : action === 'resume' ? { expectedRunId: run.id, expectedStopLogSequence: lastStop } : { expectedRunId: run.id, executionId: run.currentStageExecutionId };
    this.busy.set(true); this.error.set(null);
    try { await this.api.command(this.projectId, context.id, run.id, action, body); if (revision === this.revision) { this.response.set(''); this.values.set({}); this.selectedArtifacts.set([]); } await this.refresh(); }
    catch (error) { this.commandUncertain.set(true); this.error.set(apiErrorMessage(error, 'Результат действия не подтверждён. Перечитайте состояние перед следующим действием; автоматического повтора нет.')); }
    finally { this.busy.set(false); }
  }
  dispose(): void { this.disposed = true; this.revision++; if (this.poll) clearTimeout(this.poll); }
}
