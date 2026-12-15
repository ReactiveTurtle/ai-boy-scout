import { Signal, computed, signal } from '@angular/core';
import { ActivatedRoute, Router } from '@angular/router';
import { GitLabReviewEntryKind, GitLabReviewThreadStatus, OpenCodeInboxItemModel, OpenCodePermissionReply, ProcessArtifactModel, ProcessRunLogEntryModel, ProcessRunModel, ProcessRunStageExecutionModel, ProcessRunStatus, ProjectModel, ProjectTaskImageViewModel, ProjectTaskModel } from '../../../shared/models/todo-graph.models';
import { TodoGraphApiServiceInterface } from '../../../shared/services/todo-graph-api.service.interface';
import { OpenCodeInboxServiceInterface } from '../../../shared/services/open-code-inbox.service.interface';
import { apiErrorMessage } from '../../../shared/utils/api-error-message';
import { emptyTaskProgressModel, TaskProgressPageModel } from './task-progress.model';
import { ArtifactReviewItemViewModel } from '../shared/components/artifact-review/artifact-review.components';
import { ProcessSwitchOptionViewModel } from '../shared/components/process-switch/process-switch.components';
import { StageTimingViewModel } from '../shared/components/stage-timing/stage-timing.components';
import { HistoryTimingViewModel, ProcessTimingViewModel } from '../shared/components/stage-times/stage-times.components';
import { StageInteractionViewModel, createStageInteraction, latestMarkdownArtifactIds, stagePromptImages } from '../../../shared/components/stage-interaction/stage-interaction.view-model';
import { ArtifactDocumentTypeModel, ArtifactRoleModel, MarkdownCommentAnchorModel, ProcessStageTimingModel, TaskTimelineEntryModel, TaskTimelineTimingModel } from '../../../shared/models/todo-graph.models';
import { AgentActivityViewModel } from '../shared/components/agent-activity/agent-activity.components';
import { TaskPanel } from '../shared/components/task-panels/task-panels.components';
import { StageModelSwitchViewModel } from '../shared/components/stage-model-switch/stage-model-switch.components';
import { ApplicationApiServiceInterface } from '../../../shared/services/application-api.service.interface';
import { ApplicationInstanceViewModel } from './application-instance.view-model';
import { StageAutomationApiServiceInterface } from '../../../shared/services/stage-automation-api.service.interface';
import { StageScriptsViewModel } from './stage-scripts.view-model';
import { QuestionReply } from '../../../shared/components/opencode-question-form/opencode-question-form.component';
import { ProjectNavigationServiceInterface } from '../../../shared/services/project-navigation.service.interface';
import { taskPanels } from '../../../shared/models/project-navigation.models';
import { Subscription } from 'rxjs';
import { ManualRouteChoice, ManualRouteViewModel } from './manual-route.model';
import { createProcessProgress } from './process-progress.view-model';
import { TaskSupplementsViewModel } from './task-supplements.view-model';
import { TaskAnalysisViewModel } from './task-analysis.view-model';
import { TaskGitViewModel } from './task-git.view-model';
import { TaskDiffViewModel } from './task-diff.view-model';
import { TaskGitApiServiceInterface } from '../shared/services/task-git-api.service.interface';
import { TaskFileCommentsApiServiceInterface } from '../shared/services/task-file-comments-api.service.interface';
import { TaskSituationViewModel } from '../shared/components/task-situation/task-situation.components';

export interface TaskHeaderViewModel {
  title: string;
  description: string;
  gitLabMergeRequestUrl: string | null;
  isArchived: boolean;
  images: ProjectTaskImageViewModel[];
}

export interface TaskProgressRunViewModel {
  preferredDocumentId: string | null;
  workArtifacts: ArtifactReviewItemViewModel[];
  workingDirectory: string | null;
  id: string;
  processName: string;
  status: ProcessRunStatus;
  statusLabel: string;
  currentStageExecutionId: string | null;
  currentArtifactId: string | null;
  currentUserPrompt: string | null;
  error: string | null;
  stageExecutions: StageExecutionViewModel[];
  taskLog: TaskLogEntryViewModel[];
  artifacts: ProcessArtifactModel[];
}

export interface StageExecutionViewModel {
  timing: StageTimingViewModel | null;
  executionId: string;
  stagePosition: string | null;
  stageTitle: string | null;
  sequence: number;
  executionNumber: number;
  chatUrl: string | null;
}

export interface TaskLogEntryViewModel {
  sequence: number;
  executionNumber: number;
  kindLabel: string;
  kind: string;
  text: string;
  stageLabel: string;
}

export interface StageTimelineViewModel {
  id: string;
  kind: TaskTimelineEntryModel['kind'];
  runLabel: string;
  historyNote: string | null;
  timing: StageTimingViewModel | null;
  chatUrl: string | null;
  title: string;
  executionLabel: string;
  timestamp: { iso: string; date: string; time: string; label: string } | null;
  current: boolean;
  artifacts: TimelineArtifactViewModel[];
  decisions: TaskLogEntryViewModel[];
  refresh: { statusLabel: string; error: string | null; countsLabel: string | null; endedAtLabel: string | null } | null;
}

export interface TimelineArtifactViewModel {
  id: string;
  name: string;
  kindLabel: string;
  createdAt: string;
  content: string;
  editionLabel: string | null;
  sourceLabel: string | null;
  images: ProjectTaskImageViewModel[];
}

export class TaskProgressViewModel {
  readonly navigation = computed(() => ({ projectName: this.project()?.name ?? null, taskTitle: this.task()?.title ?? null }));
  private readonly panelSubscription: Subscription;
  readonly analyses: TaskAnalysisViewModel;
  readonly git: TaskGitViewModel;
  readonly diff: TaskDiffViewModel;
  readonly supplements: TaskSupplementsViewModel;
  readonly canSupplementTask = computed(() => !!this.model().run && !this.model().task?.isArchived &&
    !['Completed', 'Superseded', 'Stopping'].includes(this.model().run!.status));
  readonly application: ApplicationInstanceViewModel;
  readonly scripts: StageScriptsViewModel;
  readonly activePanel = signal<TaskPanel>('progress');
  setActivePanel(panel: TaskPanel): void {
    void this.router.navigate([], { queryParams: { panel }, queryParamsHandling: 'merge', replaceUrl: true });
  }
  private applyPanel(panel: TaskPanel): void {
    this.activePanel.set(panel);
    this.diff.setActive(panel === 'diff');
    this.projectNavigation.saveTaskPanel(this.projectId, this.taskId, panel);
    if (panel === 'timeline' && !this.timelineLoaded) void this.loadMoreTimeline();
  }
  private timelineLoaded = false;
  private readonly timelineEntries = signal<TaskTimelineEntryModel[]>([]);
  private readonly timelineCursor = signal<string | null>(null);
  private readonly timelineTiming = signal<TaskTimelineTimingModel | null>(null);
  readonly timelineLoading = signal(false);
  readonly timelineError = signal<string | null>(null);
  readonly timelineHasMore = computed(() => this.timelineCursor() !== null);
  readonly timeline = computed(() => this.timelineEntries().map(entry => this.toTimelineEntry(entry)));
  readonly timelineTotals = computed(() => {
    const timing = this.timelineTiming();
    return timing ? { processing: this.durationLabel(timing.processingMilliseconds), waiting: this.durationLabel(timing.waitingMilliseconds),
      unknown: timing.unmeasuredExecutions, unknownRefreshes: timing.unmeasuredRefreshes ?? 0,
      refreshes: timing.measuredRefreshes ?? 0, asOf: new Date(timing.asOf).toLocaleString('ru-RU') } : null;
  });

  async loadMoreTimeline(): Promise<void> {
    if (this.timelineLoading() || this.disposed || this.timelineLoaded && !this.timelineCursor()) return;
    this.timelineLoading.set(true);
    this.timelineError.set(null);
    try {
      const page = await this.api.getTaskTimeline(this.projectId, this.taskId, this.timelineCursor());
      if (this.disposed) return;
      const existing = new Set(this.timelineEntries().map(item => item.id));
      this.timelineEntries.update(items => [...items, ...page.items.filter(item => !existing.has(item.id))]);
      this.timelineCursor.set(page.nextCursor);
      this.timelineTiming.set(page.timing);
      this.timelineLoaded = true;
      this.timelineRefreshAt = Date.now();
    } catch (error) {
      if (!this.disposed) this.timelineError.set(apiErrorMessage(error, 'Не удалось загрузить хронологию. Попробуйте ещё раз.'));
    } finally { this.timelineLoading.set(false); }
  }

  async retryTimeline(): Promise<void> {
    if (this.timelineLoaded && !this.timelineCursor()) await this.refreshTimeline();
    else await this.loadMoreTimeline();
  }

  private async refreshTimeline(): Promise<void> {
    if (!this.timelineLoaded || this.timelineLoading() || this.disposed) return;
    if (this.activePanel() !== 'timeline' && Date.now() - this.timelineRefreshAt < 10000) return;
    this.timelineRefreshAt = Date.now();
    this.timelineLoading.set(true);
    try {
      const existing = this.timelineEntries();
      const known = new Set(existing.map(item => item.id));
      const fresh: TaskTimelineEntryModel[] = [];
      let cursor: string | null = null;
      let page;
      // Catch up to a known entry: even many new executions cannot leave a gap between pages.
      do {
        page = await this.api.getTaskTimeline(this.projectId, this.taskId, cursor);
        if (this.disposed) return;
        fresh.push(...page.items);
        cursor = page.nextCursor;
      } while (cursor && existing.length > 0 && !page.items.some(item => known.has(item.id)));
      const byId = new Map([...existing, ...fresh].map(item => [item.id, item]));
      const group = (entry: TaskTimelineEntryModel) => entry.position ?? (entry.kind === 'ProcessRefresh' ? Number.MAX_SAFE_INTEGER - 1
        : entry.kind === 'Unassigned' ? Number.MAX_SAFE_INTEGER : (entry.execution?.sequence ?? 0) * 2);
      const ordinal = (entry: TaskTimelineEntryModel) => entry.refresh?.id ?? entry.execution?.sequence ?? 0;
      this.timelineEntries.set([...byId.values()].sort((left, right) => right.runSequence - left.runSequence || group(right) - group(left) || ordinal(right) - ordinal(left)));
      if (!existing.length) this.timelineCursor.set(cursor);
      this.timelineTiming.set(page.timing);
      this.timelineError.set(null);
    } catch (error) {
      if (!this.disposed) this.timelineError.set(apiErrorMessage(error, 'Не удалось обновить хронологию. Попробуйте ещё раз.'));
    } finally { this.timelineLoading.set(false); }
  }
  private runRevision = 0;
  private timelineRefreshAt = 0;
  private readonly model = signal(emptyTaskProgressModel());
  readonly artifactImages = computed<ProjectTaskImageViewModel[]>(() => {
    const run = this.model().run;
    return [
      ...(this.model().task?.images ?? []).map(image => ({ id: image.id, fileName: image.fileName, role: image.role ?? null,
        url: `/api/projects/${this.projectId}/tasks/${this.taskId}/images/${image.id}` })),
      ...(run?.artifacts ?? []).filter(item => item.kind === 'Image').map(image => ({ id: image.id, fileName: image.name, role: image.role ?? null,
        url: this.artifactImageUrl(run!.id, image.id) })),
    ];
  });

  async changeImageRole(request: { imageId: string; role: ArtifactRoleModel | null }): Promise<void> {
    const source = this.model().task?.images.find(image => image.id === request.imageId);
    await this.changeArtifactRole(request.imageId, request.role, source ? null : this.model().run?.id ?? null);
  }

  async changeDocumentRole(request: { artifactId: string; role: ArtifactRoleModel | null }): Promise<void> {
    const runId = this.model().run?.id;
    if (runId) await this.changeArtifactRole(request.artifactId, request.role, runId);
  }

  private async changeArtifactRole(id: string, role: ArtifactRoleModel | null, runId: string | null): Promise<void> {
    if (this.artifactReviewBusy() || this.processActionBusy()) return;
    const item = runId ? this.model().run?.artifacts.find(item => item.id === id) : this.model().task?.images.find(item => item.id === id);
    if (!item) return;
    this.update({ artifactReviewBusy: true, error: null });
    try {
      await this.api.setArtifactRole(this.projectId, this.taskId, runId, id, role, item.role ?? null);
      const [task, run] = await Promise.all([this.api.getTask(this.projectId, this.taskId), this.api.getProcessRun(this.projectId, this.taskId)]);
      this.runRevision++;
      this.update({ task, run });
    } catch (error) { this.update({ error: apiErrorMessage(error, 'Не удалось сохранить назначение артефакта.') }); }
    finally { this.update({ artifactReviewBusy: false }); }
  }

  private artifactImageUrl(runId: string, artifactId: string): string {
    return `/api/projects/${this.projectId}/tasks/${this.taskId}/process-runs/${runId}/artifacts/${artifactId}/image`;
  }
  private readonly artifactLines = new Map<string, { number: number; text: string }[]>();
  readonly canAdoptDocument = computed(() => ['WaitingForUser', 'Completed'].includes(this.model().run?.status ?? ''));
  private readonly actionValues = signal<{ interactionId: string | null; values: Record<string, string> }>({ interactionId: null, values: {} });
  readonly completionCriterion = computed(() => this.model().run?.currentStageCompletionCriteria ?? null);
  readonly configuredInteraction = computed<StageInteractionViewModel | null>(() => {
    const run = this.model().run;
    if (!run) return null;
    const values = this.actionValues().interactionId === run.pendingInteractionId ? this.actionValues().values : {};
    return createStageInteraction(run, values, this.model().artifactComments[run.id] ?? []);
  });
  readonly manualRoute = computed<ManualRouteViewModel | null>(() => {
    const run = this.model().run;
    if (!run?.isWaitingForRoute || !run.currentStageWorkflow) return null;
    const values = this.actionValues().interactionId === run.pendingInteractionId ? this.actionValues().values : {};
    const workflow = run.currentStageWorkflow;
    return {
      conclusion: run.taskLog.filter(entry => entry.stageExecutionId === run.currentStageExecutionId && entry.kind === 'StageConclusion').at(-1)?.text ?? '',
      fields: workflow.fields.map(field => ({ ...field, value: values[field.id] ?? '' })),
      routes: workflow.transitions.map(route => ({ id: route.id, label: route.label ?? route.condition ?? 'Безусловный переход', condition: route.condition ?? '',
        targetLabel: route.targetStageId ? run.stages.find(stage => stage.stageId === route.targetStageId)?.title ?? 'Целевой этап' : 'Завершить процесс',
        requiresApproval: route.requiresApproval === true,
        actions: workflow.actions.filter(action => action.isApproval && action.approvalTransitionId === route.id).map(action => ({ id: action.id, label: action.label })) })),
    };
  });
  private readonly now = signal(Date.now());
  private readonly clockHandle = window.setInterval(() => this.now.set(Date.now()), 1000);
  private readonly projectId: string;
  private readonly taskId: string;
  get ruleReviewLink(): string[] { return ['/projects', this.projectId, 'tasks', this.taskId, 'rule-review']; }
  private refreshHandle: number | null = null;
  private reviewRefreshHandle: number | null = null;
  private activityRequest = 0;
  private activityInFlight: string | null = null;
  private disposed = false;
  readonly project = computed(() => this.model().project ? this.toProjectHeader(this.model().project!) : null);
  readonly task = computed(() => this.model().task ? this.toTaskHeader(this.model().task!) : null);
  readonly run = computed(() => this.model().run ? this.toRunViewModel(this.model().run!) : null);
  readonly processTiming = computed<ProcessTimingViewModel | null>(() => {
    const run = this.model().run;
    if (!run) return null;
    const runLabel = `Запуск ${run.id.slice(0, 8)}`;
    const timings = run.stageExecutions.flatMap(execution => execution.timing ? [execution.timing] : []);
    if (!timings.length) return { runLabel, startedAt: null, startedAtLabel: 'Нет данных', elapsedLabel: '—',
      processingLabel: '—', waitingLabel: '—', note: 'Подсчёт начнётся при запуске первого этапа. Для старых запусков время могло не сохраняться.' };
    const now = this.now();
    const startedAt = timings.reduce((first, item) => Date.parse(item.startedAt) < Date.parse(first) ? item.startedAt : first, timings[0].startedAt);
    const finished = ['Completed', 'Stopped', 'Superseded'].includes(run.status);
    let processing = 0;
    let waiting = 0;
    for (const timing of timings) {
      const elapsed = finished ? 0 : Math.max(0, now - Date.parse(timing.updatedAt));
      processing += timing.processingMilliseconds + (timing.state === 'Processing' ? elapsed : 0);
      waiting += timing.waitingMilliseconds + (timing.state === 'Waiting' ? elapsed : 0);
    }
    const unmeasured = run.stageExecutions.length - timings.length;
    return { runLabel, startedAt, startedAtLabel: new Date(startedAt).toLocaleString('ru-RU'),
      elapsedLabel: this.durationLabel(processing + waiting), processingLabel: this.durationLabel(processing),
      waitingLabel: this.durationLabel(waiting),
      note: unmeasured ? `Показано по сохранённым замерам. Запусков этапов без данных о времени: ${unmeasured}.`
        : 'Сумма замеров этапов текущего запуска без времени остановки и промежутков между этапами. Ожидание включает ответы человека и разрешения доступа.' };
  });
  readonly historyTiming = computed<HistoryTimingViewModel | null>(() => {
    const timing = this.timelineTiming();
    if (!timing) return null;
    const measured = timing.measuredExecutions + (timing.measuredRefreshes ?? 0);
    const unknown = timing.unmeasuredExecutions + (timing.unmeasuredRefreshes ?? 0);
    return {
      elapsedLabel: measured ? this.durationLabel(timing.processingMilliseconds + timing.waitingMilliseconds) : '—',
      processingLabel: measured ? this.durationLabel(timing.processingMilliseconds) : '—',
      waitingLabel: measured ? this.durationLabel(timing.waitingMilliseconds) : '—',
      note: `История включает все запуски и обновления процесса (с замерами: ${timing.measuredRefreshes ?? 0}).` +
        (unknown ? ` Без замеров: ${unknown}.` : '') + ` По состоянию на ${new Date(timing.asOf).toLocaleTimeString('ru-RU')}.`,
    };
  });
  readonly hasProcessChanges = computed(() => this.model().run?.hasProcessChanges ?? false);
  readonly processVersionTransition = computed(() => {
    const run = this.model().run;
    const target = run?.refreshTargetVersion;
    if (!run || !target) return null;
    const source = run.definitionRevision == null ? 'Версия неизвестна' : `v${run.definitionRevision}`;
    return run.processId === target.processId ? `${source} → v${target.definitionRevision}`
      : `${run.processName} (${source}) → ${target.processName} (v${target.definitionRevision})`;
  });
  readonly processRefresh = computed(() => {
    const refresh = this.model().run?.refresh;
    return refresh ? { ...refresh, startedAtLabel: refresh.startedAt ? new Date(refresh.startedAt).toLocaleString('ru-RU') : 'Время не записано' } : null;
  });
  readonly processRefreshActive = computed(() => this.processRefresh()?.isActive ?? false);
  readonly processRefreshProgress = computed(() => {
    const refresh = this.processRefresh();
    const progress = refresh?.progress;
    if (!refresh || !progress) return null;
    const phases = { Preparing: 'Подготовка истории', Source: 'Анализ истории',
      Synthesis: `Объединение результатов · проход ${progress.round}`, Decision: 'Выбор этапа продолжения', Applying: 'Сохранение обновлённого процесса' };
    return { ...progress, phaseLabel: refresh.status === 'Completed' ? 'Обновление завершено' : phases[progress.phase],
      activeLabel: refresh.status === 'Assessing' ? `Сейчас обрабатывается: ${progress.activeSubagents}. До 3 одновременно.` : null,
      totalsLabel: progress.totalsFinal ? 'Объём обработки определён.' : 'Промежуточный план: дополнительные проходы объединения уточнятся после анализа.',
      phaseCountLabel: progress.phaseTotal > 0 ? `Обработано частей на этом шаге: ${progress.phaseCompleted} из ${progress.phaseTotal}` : null };
  });
  readonly processRefreshSucceeded = computed(() => this.processRefresh()?.status === 'Completed' && !this.hasProcessChanges() &&
    this.processRefresh()?.runId !== this.model().run?.id);
  readonly processRefreshFailed = computed(() => ['Failed', 'Interrupted'].includes(this.processRefresh()?.status ?? '') &&
    this.processRefresh()?.runId === this.model().run?.id && (this.processRefresh()?.mode === 'MatchingStage' ||
      ['Stopped', 'Completed', 'Stopping'].includes(this.model().run?.status ?? '')));
  readonly canRestartProcessRefresh = computed(() => this.processRefreshFailed() && this.hasProcessChanges() &&
    this.processRefresh()?.mode !== 'MatchingStage' && ['Stopped', 'Completed'].includes(this.model().run?.status ?? ''));
  readonly refreshingProcess = computed(() => this.model().refreshingProcess);
  readonly switchingProcess = computed(() => this.model().switchingProcess);
  readonly selectedSwitchProcessId = computed(() => this.model().selectedSwitchProcessId);
  readonly switchProcessOptions = computed<ProcessSwitchOptionViewModel[]>(() => this.model().processes
    .filter(process => process.id !== this.model().run?.processId)
    .map(process => ({ id: process.id, name: process.name, ready: Boolean(process.openCodeModel?.trim() && process.openCodePrompt?.trim()) })));
  readonly processActionBusy = computed(() => this.responseBusy() || this.retrying() || this.openCodeReplyingId() !== null);
  readonly response = computed(() => this.model().response);
  readonly responseImages = signal<readonly File[]>([]);
  readonly descriptionImages = signal<readonly File[]>([]);
  readonly promptImages = computed(() => stagePromptImages(this.model().run, this.projectId, this.taskId));
  readonly waitRequestId = computed(() => this.model().task?.isArchived ? null : this.model().run?.currentWaitRequestId ?? null);
  readonly descriptionDraft = computed(() => this.model().descriptionDraft);
  readonly editingDescription = computed(() => this.model().editingDescription);
  readonly savingDescription = computed(() => this.model().savingDescription);
  readonly canEditTask = computed(() => this.model().task !== null && this.model().run === null);
  readonly loading = computed(() => this.model().loading);
  readonly replying = computed(() => this.model().replying);
  readonly reformulating = computed(() => this.model().reformulating);
  readonly stopping = computed(() => this.model().stopping);
  readonly resuming = computed(() => this.model().resuming);
  readonly canStop = computed(() => !this.task()?.isArchived && !this.processRefreshActive() && ['Running', 'WaitingForUser', 'WaitingForGitLabReview', 'Blocked', 'Stopping'].includes(this.model().run?.status ?? ''));
  readonly stopBusy = computed(() => this.responseBusy() || this.retrying() || this.openCodeReplyingId() !== null);
  readonly responseBusy = computed(() => this.processRefreshActive() || this.replying() || this.reformulating() || this.stopping() || this.resuming() || this.refreshingProcess() || this.switchingProcess() || this.requestingResult() || this.model().changingStageModel);
  readonly canChangeStageModel = computed(() => this.model().run?.canChangeStageModel ?? false);
  readonly stageModelSwitch = computed<StageModelSwitchViewModel>(() => {
    const model = this.model();
    const selected = model.stageModels.find(item => item.id === model.replacementModel && item.id !== model.run?.currentStageModel);
    return { currentModel: model.run?.currentStageModel ?? 'Не сохранена', currentVariant: model.run?.currentStageVariant ?? null,
      options: model.stageModels.filter(item => item.id !== model.run?.currentStageModel).map(item => ({ id: item.id, label: `${item.name} · ${item.providerId}` })),
      variants: selected?.variants ?? [], selectedModel: model.replacementModel, selectedVariant: model.replacementVariant,
      loading: model.stageModelsLoading, busy: this.processActionBusy(), error: model.stageModelsError,
      canSubmit: this.canChangeStageModel() && Boolean(selected) && !model.stageModelsLoading &&
        (model.replacementVariant === '' || Boolean(selected?.variants.includes(model.replacementVariant))) };
  });
  readonly requestingResult = computed(() => this.model().requestingResult);
  readonly canRequestStageResult = computed(() => this.model().run?.canRequestStageResult ?? false);
  readonly awaitingStageResult = computed(() => this.model().run?.status === 'Running' && this.model().run?.taskLog.at(-1)?.kind === 'StageResultRequested');
  readonly reformulatingRequest = computed(() => {
    const run = this.model().run;
    return run?.status === 'Running' && run.taskLog.at(-1)?.kind === 'UserPromptReformulationRequested';
  });
  readonly retrying = computed(() => this.model().retrying);
  readonly error = computed(() => this.model().error);
  readonly artifactReviewBusy = computed(() => this.model().artifactReviewBusy);
  readonly artifactCommentDrafts = computed(() => this.model().artifactCommentDrafts);
  readonly canSubmitArtifactReview = computed(() => this.model().run?.status === 'WaitingForUser' && Boolean(this.model().run?.currentStageExecutionId));
  readonly currentExecution = computed(() => {
    const run = this.model().run;
    const execution = run?.stageExecutions.find((item) => item.executionId === run.currentStageExecutionId);
    return execution ? this.toStageExecutionViewModel(execution) : null;
  });
  private readonly activityExecution = computed(() => {
    const run = this.model().run;
    return run?.stageExecutions.find(item => item.executionId === run.currentStageExecutionId) ?? run?.stageExecutions.at(-1);
  });
  readonly agentActivity = computed<AgentActivityViewModel | null>(() => {
    const model = this.model();
    const run = model.run;
    const execution = this.activityExecution();
    if (!execution?.chatUrl || !run) return null;
    const chatUrl = execution.chatUrl;
    const snapshot = model.agentActivity;
    if (snapshot?.runId !== run.id || snapshot.stageExecutionId !== execution.executionId)
      return { chatUrl, state: 'loading', entries: [] };
    return { chatUrl, state: model.agentActivityUnavailable ? 'unavailable' : 'available',
      entries: (snapshot.activity?.recent ?? []).map(item => ({ text: item.text, truncated: item.isTruncated })) };
  });
  readonly currentStageProgress = computed(() => {
    const run = this.model().run;
    const index = run?.stages.findIndex(stage => stage.stageId === run.currentStageId) ?? -1;
    return run && index >= 0 ? `Этап ${index + 1} из ${run.stages.length} · ${run.stages[index].title}` : null;
  });
  readonly processProgress = computed(() => {
    const run = this.model().run;
    if (!run) return null;
    const label = this.processRefreshActive() ? 'Обновление процесса'
      : run.status === 'Running' && !this.openCodeWaitLabel() ? run.currentStagePhase === 'After' ? 'Инструкции после работы' : 'Обработка' : this.runStatusLabel();
    return createProcessProgress(run, label);
  });
  readonly currentToolProgress = computed(() => {
    const { run, agentActivity, agentActivityUnavailable } = this.model();
    if (!run || agentActivityUnavailable || agentActivity?.runId !== run.id || agentActivity.stageExecutionId !== run.currentStageExecutionId) return null;
    const tool = agentActivity.activity?.tool;
    if (!tool || !['pending', 'running'].includes(tool.status)) return null;
    return `${tool.status === 'pending' ? 'Подготовка' : 'Сейчас'}: ${tool.title?.trim() || tool.name}`;
  });
  readonly log = computed(() => [...(this.model().run?.taskLog ?? [])]
    .sort((left, right) => left.sequence - right.sequence)
    .map((entry) => this.toLogEntryViewModel(entry, this.model().run!)));
  readonly review = computed(() => this.model().review);
  readonly pendingOpenCodeRequests = computed(() => {
    if (['Stopping', 'Stopped'].includes(this.model().run?.status ?? '')) return [];
    return this.inbox.items().filter((item: OpenCodeInboxItemModel) =>
      (item.kind === 'Permission' && Boolean(item.permission) || item.kind === 'Question' && Boolean(item.question)) &&
      item.projectId === this.projectId && item.projectTaskId === this.taskId && item.processRunId === this.model().run?.id);
  });
  readonly openCodeWaitLabel = computed(() => {
    const requests = this.pendingOpenCodeRequests();
    if (requests.length === 0) return null;
    return requests.every(item => item.kind === 'Permission') ? 'Ожидает доступа' : 'Ожидает ответа';
  });
  readonly needsResponse = computed(() => !this.task()?.isArchived && (Boolean(this.openCodeWaitLabel()) || this.run()?.status === 'WaitingForUser'));
  readonly chatQuestionRequest = signal(0);
  readonly chatNotice = computed(() => {
    if (this.task()?.isArchived) return { label: 'История запроса · задача в архиве', icon: 'archive', tone: 'neutral' };
    if (this.openCodeWaitLabel() === 'Ожидает доступа') return { label: 'Запрос доступа', icon: 'lock_open', tone: 'question' };
    if (this.needsResponse()) return { label: this.configuredInteraction() || this.manualRoute() ? 'Требуется ваше решение' : 'Вопрос исполнителя', icon: 'help_outline', tone: 'question' };
    if (this.processRefreshFailed()) return { label: 'Ошибка обновления', icon: 'error_outline', tone: 'error' };
    if (this.processRefreshActive()) return { label: 'Обновление процесса', icon: 'sync', tone: 'info' };
    if (this.run()?.status === 'Stopped') return { label: 'Задача остановлена', icon: 'stop_circle', tone: 'neutral' };
    if (this.run()?.status === 'Stopping') return { label: 'Остановка задачи', icon: 'stop_circle', tone: 'neutral' };
    if (this.run()?.status === 'Blocked') return { label: 'Ошибка этапа', icon: 'error_outline', tone: 'error' };
    if (this.run()?.status === 'Completed') return { label: 'Процесс завершён', icon: 'check_circle', tone: 'success' };
    return null;
  });
  readonly situation = computed<TaskSituationViewModel>(() => {
    const run = this.run();
    if (this.task()?.isArchived) return { status: 'Задача в архиве', result: run?.workArtifacts.length ? `Опубликовано: ${run.workArtifacts.length}` : 'Ещё не опубликован', blocker: null, attention: 'Только чтение истории', needsAction: false };
    const needsAction = this.needsResponse() || ['Blocked', 'Stopped'].includes(run?.status ?? '') || this.processRefreshFailed();
    const resultCount = run?.workArtifacts.length ?? 0;
    return {
      status: this.runStatusLabel(),
      result: resultCount ? `Опубликовано: ${resultCount}` : 'Ещё не опубликован',
      blocker: this.processRefreshFailed() ? 'Ошибка обновления' : run?.status === 'Blocked' ? 'Ошибка этапа'
        : run?.status === 'Stopped' ? 'Задача остановлена'
        : this.blockingSupplement() ? 'Разбор новых вводных' : !this.openCodeInboxAvailable() ? 'Запросы недоступны' : null,
      attention: this.openCodeWaitLabel() === 'Ожидает доступа' ? 'Разрешите доступ в чате' : this.needsResponse() ? 'Ответьте в чате'
        : needsAction ? 'Выберите действие в чате' : 'Действий не требуется',
      needsAction,
    };
  });
  openChatDecision(): void {
    this.setActivePanel('progress');
    this.chatQuestionRequest.update(value => value + 1);
  }
  readonly chatAttentionKey = computed(() => [this.run()?.currentStageExecutionId, this.model().run?.pendingInteractionId,
    this.run()?.currentUserPrompt, ...this.pendingOpenCodeRequests().map(item => item.id)].join('|'));
  readonly blockingSupplement = computed(() => this.supplements.items().find(item => item.blocksExecution) ?? null);
  readonly runStatusLabel = computed(() => this.processRefreshActive() ? 'Обновление процесса' : this.processRefreshFailed()
    ? this.processRefresh()?.canContinue ? 'Обновление процесса приостановлено' : 'Ошибка обновления процесса'
    : this.openCodeWaitLabel() ?? (this.run()?.status === 'Running'
      ? this.awaitingStageResult() ? 'Продолжаем в исходном чате' : this.reformulatingRequest() ? 'Уточняем запрос'
      : this.model().run?.currentStagePhase === 'After' ? 'Выполняет инструкции после работы'
      : !this.currentExecution()?.timing ? 'Ожидает запуска' : 'OpenCode работает'
      : this.run()?.statusLabel ?? ''));
  readonly runStatusClass = computed(() => this.processRefreshActive() ? 'running' : this.processRefreshFailed() ? 'blocked'
    : this.openCodeWaitLabel() ? 'waitingforuser' : this.run()?.status.toLowerCase() ?? '');
  readonly openCodeInboxAvailable: Signal<boolean>;
  private readonly openCodeReplyingId = signal<string | null>(null);
  readonly openCodeReplyingRequestId = this.openCodeReplyingId.asReadonly();

  constructor(
    private readonly api: TodoGraphApiServiceInterface,
    route: ActivatedRoute,
    private readonly router: Router,
    private readonly inbox: OpenCodeInboxServiceInterface,
    applicationApi: ApplicationApiServiceInterface,
    private readonly projectNavigation: ProjectNavigationServiceInterface,
    gitApi: TaskGitApiServiceInterface,
    automationApi: StageAutomationApiServiceInterface,
    fileCommentsApi: TaskFileCommentsApiServiceInterface,
  ) {
    this.projectId = route.snapshot.paramMap.get('projectId') ?? '';
    this.taskId = route.snapshot.paramMap.get('taskId') ?? '';
    this.diff = new TaskDiffViewModel(gitApi, this.projectId, this.taskId, () => void this.git.refresh(), fileCommentsApi);
    this.git = new TaskGitViewModel(gitApi, this.projectId, this.taskId, () => this.diff.originChanged());
    this.application = new ApplicationInstanceViewModel(applicationApi, this.projectId, this.taskId);
    this.scripts = new StageScriptsViewModel(automationApi, this.projectId, this.taskId, () => ({ executionId: this.run()?.currentStageExecutionId ?? null, runId: this.run()?.id ?? null }));
    this.supplements = new TaskSupplementsViewModel(api, this.projectId, this.taskId);
    this.analyses = new TaskAnalysisViewModel(api, this.projectId, this.taskId);
    this.openCodeInboxAvailable = inbox.available;
    this.panelSubscription = route.queryParamMap.subscribe(params => {
      const requested = params.get('panel');
      this.applyPanel(requested === null ? projectNavigation.taskPanel(this.projectId, this.taskId)
        : taskPanels.includes(requested as TaskPanel) ? requested as TaskPanel : 'progress');
    });
  }

  async load(): Promise<void> {
    this.update({ loading: true, error: null });
    void this.application.refresh();
    void this.scripts.refresh();
    void this.inbox.refresh();
    try {
      const [projects, task, run, processes] = await Promise.all([
        this.api.listProjects(),
        this.api.getTask(this.projectId, this.taskId),
        this.api.getProcessRun(this.projectId, this.taskId),
        this.api.listProcesses(),
      ]);
      const project = projects.find((item) => item.id === this.projectId) ?? null;
      const currentTask = task ? { ...task, gitLabMergeRequestUrl: run ? run.gitLabMergeRequestUrl : task.gitLabMergeRequestUrl } : null;
      const review = currentTask?.gitLabMergeRequestUrl
        ? await this.api.getGitLabReview(this.projectId, this.taskId)
        : null;
      this.update({ project, task: currentTask, run, processes,
        review: review && currentTask?.gitLabMergeRequestUrl && this.sameMrUrl(review.mergeRequestUrl, currentTask.gitLabMergeRequestUrl) ? review : null,
        descriptionDraft: task?.description ?? '', loading: false });
      await this.loadArtifactComments(run ? [run] : []);
      if (run) void this.loadMoreTimeline();
      this.updatePolling(run?.status);
      this.updateReviewPolling(run?.status, Boolean(currentTask?.gitLabMergeRequestUrl));
    } catch (error) {
      this.update({ loading: false, error: apiErrorMessage(error, 'Не удалось загрузить ход выполнения задачи.') });
    }
  }

  setResponse(value: string): void { this.update({ response: value }); }

  setStageInput(change: { id: string; value: string }): void {
    const interactionId = this.model().run?.pendingInteractionId ?? null;
    const values = this.actionValues().interactionId === interactionId ? this.actionValues().values : {};
    this.actionValues.set({ interactionId, values: { ...values, [change.id]: change.value } });
  }

  async submitStageAction(actionId: string): Promise<void> {
    const run = this.model().run;
    const requestId = this.waitRequestId();
    if (!requestId || !run?.pendingInteractionId || !run.currentStageExecutionId || !this.configuredInteraction() || this.processActionBusy() || this.artifactReviewBusy()) return;
    const artifactIds = latestMarkdownArtifactIds(run);
    const values = this.actionValues().interactionId === run.pendingInteractionId ? this.actionValues().values : {};
    this.update({ replying: true, error: null });
    try {
      const updated = await this.api.continueProcessInbox(requestId, { expectedRunId: run.id,
        executionId: run.currentStageExecutionId, interactionId: run.pendingInteractionId, actionId, values, artifactIds }, this.responseImages());
      this.update({ run: updated, replying: false });
      this.updatePolling(updated.status);
    } catch (error) {
      this.update({ replying: false, error: apiErrorMessage(error, 'Не удалось продолжить этап.') });
    }
  }

  setArtifactCommentDraft(artifactId: string, text: string): void {
    this.update({ artifactCommentDrafts: { ...this.model().artifactCommentDrafts, [artifactId]: text } });
  }

  async chooseManualRoute(choice: ManualRouteChoice): Promise<void> {
    const run = this.model().run;
    if (!run?.isWaitingForRoute || !run.pendingInteractionId || !run.currentStageExecutionId || this.model().task?.isArchived || this.processActionBusy() || this.artifactReviewBusy()) return;
    const values = this.actionValues().interactionId === run.pendingInteractionId ? this.actionValues().values : {};
    this.update({ replying: true, error: null });
    try {
      const updated = await this.api.chooseManualRoute(this.projectId, this.taskId, { expectedRunId: run.id,
        executionId: run.currentStageExecutionId, interactionId: run.pendingInteractionId, artifactIds: latestMarkdownArtifactIds(run), values, ...choice });
      this.runRevision++;
      this.update({ run: updated }); this.updatePolling(updated.status);
    } catch (error) { this.update({ error: apiErrorMessage(error, 'Не удалось применить выбор связи. Обновите задачу перед повтором.') }); }
    finally { this.update({ replying: false }); }
  }

  selectArtifactComment(id: string, selected: boolean): void {
    const ids = this.model().selectedArtifactCommentIds.filter(value => value !== id);
    this.update({ selectedArtifactCommentIds: selected ? [...ids, id] : ids });
  }

  async addArtifactComment(request: { artifactId: string; anchor: MarkdownCommentAnchorModel | null; images: readonly File[] }): Promise<void> {
    const { artifactId, anchor, images } = request;
    const run = this.model().run;
    const text = this.model().artifactCommentDrafts[artifactId]?.trim();
    if (!run || !text || this.artifactReviewBusy()) return;
    this.update({ artifactReviewBusy: true, error: null });
    try {
      const comment = await this.api.addArtifactComment(this.projectId, this.taskId, run.id, artifactId, text, anchor, images);
      const comments = this.model().artifactComments[run.id] ?? [];
      this.update({ artifactComments: { ...this.model().artifactComments, [run.id]: [...comments.filter(item => item.id !== comment.id), comment] },
        artifactCommentDrafts: { ...this.model().artifactCommentDrafts, [artifactId]: '' }, artifactReviewBusy: false });
      if (this.model().run?.id === run.id) this.selectArtifactComment(comment.id, true);
    } catch (error) {
      this.update({ artifactReviewBusy: false, error: apiErrorMessage(error, 'Не удалось сохранить комментарий к артефакту.') });
    }
  }

  async adoptDocument(request: { artifactId: string; documentType: ArtifactDocumentTypeModel }): Promise<void> {
    const run = this.model().run;
    if (!run || !this.canAdoptDocument() || this.processActionBusy() || this.artifactReviewBusy()) return;
    this.update({ artifactReviewBusy: true, error: null });
    try {
      const updated = await this.api.adoptDocument(this.projectId, this.taskId, run.id, request.artifactId, request.documentType);
      this.update({ run: updated, artifactReviewBusy: false });
    } catch (error) {
      this.update({ artifactReviewBusy: false, error: apiErrorMessage(error, 'Не удалось назначить документ.') });
    }
  }

  async submitArtifactReview(): Promise<void> {
    const run = this.model().run;
    if (!run?.currentStageExecutionId || !this.canSubmitArtifactReview() || this.processActionBusy() || this.artifactReviewBusy()) return;
    const savedIds = new Set((this.model().artifactComments[run.id] ?? []).map(item => item.id));
    const selectedIds = this.model().selectedArtifactCommentIds.filter(id => savedIds.has(id));
    if (selectedIds.length === 0) return;
    this.update({ replying: true, artifactReviewBusy: true, error: null });
    try {
      const updated = await this.api.submitArtifactReview(this.projectId, this.taskId, run.id, run.currentStageExecutionId, selectedIds);
      this.update({ run: updated, replying: false, artifactReviewBusy: false, selectedArtifactCommentIds: [] });
      this.activePanel.set('progress');
      this.updatePolling(updated.status);
    } catch (error) {
      this.update({ replying: false, artifactReviewBusy: false, error: apiErrorMessage(error, 'Не удалось передать замечания в этап.') });
    }
  }

  startEditingDescription(): void {
    if (!this.canEditTask()) return;
    this.descriptionImages.set([]);
    this.update({ descriptionDraft: this.model().task?.description ?? '', editingDescription: true, error: null });
  }

  setDescriptionDraft(value: string): void { this.update({ descriptionDraft: value }); }

  cancelDescriptionEdit(): void {
    if (this.savingDescription()) return;
    this.descriptionImages.set([]);
    this.update({ descriptionDraft: this.model().task?.description ?? '', editingDescription: false, error: null });
  }

  async saveDescription(): Promise<void> {
    const task = this.model().task;
    const description = this.model().descriptionDraft.trim();
    if (!task || this.model().run || this.savingDescription()) return;
    if (!description) {
      this.update({ error: 'Описание задачи не может быть пустым.' });
      return;
    }

    this.update({ savingDescription: true, error: null });
    try {
      const updated = await this.api.updateTaskDescription(this.projectId, this.taskId, { description, additionalImages: this.descriptionImages() });
      this.descriptionImages.set([]);
      this.update({ task: updated, descriptionDraft: updated.description, editingDescription: false, savingDescription: false });
    } catch (error) {
      this.update({ savingDescription: false, error: apiErrorMessage(error, 'Не удалось изменить описание задачи.') });
    }
  }

  async submitResponse(): Promise<void> {
    const requestId = this.waitRequestId();
    if (!requestId || this.responseBusy() || this.model().run?.status !== 'WaitingForUser' || this.configuredInteraction()) return;
    const response = this.model().response.trim();
    if (!response) {
      this.update({ error: 'Введите ответ, чтобы продолжить этап.' });
      return;
    }
    this.update({ replying: true, error: null });
    try {
      const run = await this.api.replyToProcessInbox(requestId, response, this.responseImages());
      const task = this.model().task;
      this.update({
        run,
        task: task ? { ...task, gitLabMergeRequestUrl: run.gitLabMergeRequestUrl } : task,
        response: '',
        replying: false,
      });
      this.updatePolling(run.status);
    } catch (error) {
      this.update({ replying: false, error: apiErrorMessage(error, 'Не удалось отправить ответ.') });
    }
  }

  async requestUserPromptReformulation(): Promise<void> {
    const requestId = this.waitRequestId();
    if (!requestId || this.responseBusy() || this.model().run?.status !== 'WaitingForUser') return;
    this.update({ reformulating: true, error: null });
    try {
      const run = await this.api.reformulateProcessInbox(requestId);
      this.update({ run, reformulating: false });
      this.updatePolling(run.status);
    } catch (error) {
      this.update({ reformulating: false, error: apiErrorMessage(error, 'Не удалось запросить переформулировку.') });
    }
  }

  async stopProcess(): Promise<void> {
    if (!this.canStop() || this.stopBusy()) return;
    if (!window.confirm('Остановить процесс?\n\nТекущая работа агента будет прервана. История, чаты и уже внесённые изменения сохранятся. Позже процесс можно будет возобновить с текущего этапа.')) return;
    this.update({ stopping: true, error: null });
    try {
      const run = await this.api.stopProcessRun(this.projectId, this.taskId);
      this.update({ run, stopping: false });
      this.updatePolling(run.status);
      this.updateReviewPolling(run.status, Boolean(this.model().task?.gitLabMergeRequestUrl));
      void this.inbox.refresh();
    } catch (error) {
      this.update({ stopping: false, error: apiErrorMessage(error, 'Не удалось остановить процесс. Попробуйте ещё раз.') });
    }
  }

  async resumeProcess(): Promise<void> {
    const current = this.model().run;
    if (!current || current.status !== 'Stopped' || this.processActionBusy()) return;
    this.update({ resuming: true, error: null });
    try {
      const run = await this.api.resumeProcessRun(this.projectId, this.taskId, current.id, current.taskLog.at(-1)?.sequence ?? 0);
      this.runRevision++;
      this.update({ run });
      this.updatePolling(run.status);
      this.updateReviewPolling(run.status, Boolean(this.model().task?.gitLabMergeRequestUrl));
      void this.inbox.refresh();
    } catch (error) {
      this.update({ error: apiErrorMessage(error, 'Не удалось возобновить процесс. Обновите задачу и попробуйте ещё раз.') });
    } finally { this.update({ resuming: false }); }
  }

  async retryBlockedStage(): Promise<void> {
    if (this.model().run?.status !== 'Blocked' || this.processActionBusy()) return;
    this.update({ retrying: true, error: null });
    try {
      const run = await this.api.retryBlockedProcessRunStage(this.projectId, this.taskId);
      this.update({ run, retrying: false });
      this.updatePolling(run.status);
      this.updateReviewPolling(run.status, Boolean(this.model().task?.gitLabMergeRequestUrl));
    } catch (error) {
      this.update({ retrying: false, error: apiErrorMessage(error, 'Не удалось повторить этап.') });
    }
  }

  async requestStageResult(): Promise<void> {
    const current = this.model().run;
    if (!current?.canRequestStageResult || !current.currentStageExecutionId || this.processActionBusy()) return;
    this.update({ requestingResult: true, error: null });
    try {
      const run = await this.api.requestStageResult(this.projectId, this.taskId, current.id, current.currentStageExecutionId, current.currentStageResumeLogSequence);
      this.runRevision++;
      this.update({ run });
      this.updatePolling(run.status);
    } catch (error) {
      this.update({ error: apiErrorMessage(error, 'Не удалось запросить итог в исходном чате.') });
    } finally {
      this.update({ requestingResult: false });
    }
  }

  setReplacementModel(model: string): void { this.update({ replacementModel: model, replacementVariant: '' }); }
  setReplacementVariant(variant: string): void { this.update({ replacementVariant: variant }); }

  async loadStageModels(): Promise<void> {
    if (this.model().stageModelsLoading || this.disposed) return;
    this.update({ stageModelsLoading: true, stageModelsError: null });
    try {
      const models = await this.api.listOpenCodeModels();
      if (!this.disposed) this.update({ stageModels: models });
    } catch (error) {
      if (!this.disposed) this.update({ stageModelsError: apiErrorMessage(error, 'Не удалось получить модели OpenCode. Повторите загрузку списка.') });
    } finally {
      if (!this.disposed) this.update({ stageModelsLoading: false, stageModelsLoaded: true });
    }
  }

  async changeStageModel(): Promise<void> {
    const current = this.model().run;
    if (!current?.canChangeStageModel || !current.currentStageExecutionId || !this.stageModelSwitch().canSubmit || this.processActionBusy()) return;
    const model = this.model();
    this.update({ changingStageModel: true, error: null });
    try {
      const run = await this.api.changeStageModel(this.projectId, this.taskId, current.id, current.currentStageExecutionId,
        current.currentStageResumeLogSequence, model.replacementModel, model.replacementVariant || null);
      this.runRevision++;
      this.update({ run, replacementModel: '', replacementVariant: '' });
      this.updatePolling(run.status);
    } catch (error) {
      this.update({ error: apiErrorMessage(error, 'Не удалось сменить модель этапа в снимке задачи.') });
    } finally { this.update({ changingStageModel: false }); }
  }

  async refreshProcess(mode: 'MatchingStage' | 'Ai'): Promise<void> {
    const current = this.model().run;
    if (!current?.hasProcessChanges || this.processActionBusy()) return;
    await this.changeProcessRefresh(() => this.api.refreshProcessRun(this.projectId, this.taskId, current.id, mode));
  }

  async continueProcessRefresh(): Promise<void> {
    const current = this.model().run;
    if (!current?.refresh?.canContinue || this.processActionBusy()) return;
    await this.changeProcessRefresh(() => this.api.continueProcessRefresh(this.projectId, this.taskId, current.id, current.refresh!.id));
  }

  async restartProcessRefresh(): Promise<void> {
    const current = this.model().run;
    if (!current?.refresh || !this.canRestartProcessRefresh() || this.processActionBusy()) return;
    if (!window.confirm('Начать оценку заново?\n\nБудет создан новый чат оценки. Готовые части прежней оценки будут рассчитаны заново. Прежняя попытка, её чат и история задачи сохранятся.')) return;
    await this.changeProcessRefresh(() => this.api.restartProcessRefresh(this.projectId, this.taskId, current.id, current.refresh!.id));
  }

  private async changeProcessRefresh(action: () => Promise<ProcessRunModel>): Promise<void> {
    this.update({ refreshingProcess: true, error: null });
    this.pausePolling();
    try {
      const run = await action();
      this.update({ run, response: '', selectedArtifactCommentIds: [], artifactCommentDrafts: {} });
      const task = await this.api.getTask(this.projectId, this.taskId);
      this.update({ task });
      await this.loadArtifactComments([run]);
      await this.refreshTimeline();
      void this.inbox.refresh();
    } catch (error) {
      this.update({ error: apiErrorMessage(error, 'Не удалось обновить процесс задачи.') });
      // A failed abort leaves a durable Stopping state; show it immediately.
      try { this.update({ run: await this.api.getProcessRun(this.projectId, this.taskId) }); } catch { /* Keep the original error. */ }
    } finally {
      this.update({ refreshingProcess: false });
      this.updatePolling(this.model().run?.status);
      this.updateReviewPolling(this.model().run?.status, Boolean(this.model().task?.gitLabMergeRequestUrl));
    }
  }

  selectSwitchProcess(processId: string): void { this.update({ selectedSwitchProcessId: processId }); }

  async switchProcess(): Promise<void> {
    const current = this.model().run;
    if (!current || this.processActionBusy() || this.artifactReviewBusy()) return;
    const selected = this.switchProcessOptions().find(process => process.id === this.model().selectedSwitchProcessId);
    if (!selected?.ready) {
      this.update({ error: 'Выберите другой процесс с настроенным профилем OpenCode.' });
      return;
    }
    this.update({ switchingProcess: true, error: null });
    this.pausePolling();
    try {
      const run = await this.api.switchProcessRun(this.projectId, this.taskId, current.id, selected.id);
      this.update({ run, response: '', selectedSwitchProcessId: '', selectedArtifactCommentIds: [], artifactCommentDrafts: {} });
      const task = await this.api.getTask(this.projectId, this.taskId);
      this.update({ task });
      await this.loadArtifactComments([run]);
      await this.refreshTimeline();
      void this.inbox.refresh();
    } catch (error) {
      this.update({ error: apiErrorMessage(error, 'Не удалось сменить процесс задачи.') });
      // A failed abort leaves a durable Stopping state; a lost HTTP response may already have replaced the run.
      try {
        const [run, task] = await Promise.all([
          this.api.getProcessRun(this.projectId, this.taskId),
          this.api.getTask(this.projectId, this.taskId),
        ]);
        const changed = run?.id !== current.id;
        this.update({ run, task, ...(changed ? { selectedSwitchProcessId: '', selectedArtifactCommentIds: [], artifactCommentDrafts: {} } : {}) });
        await this.loadArtifactComments(run ? [run] : []);
        await this.refreshTimeline();
      } catch { /* Keep the action error if recovery reads also fail. */ }
    } finally {
      this.update({ switchingProcess: false });
      this.updatePolling(this.model().run?.status);
      this.updateReviewPolling(this.model().run?.status, Boolean(this.model().task?.gitLabMergeRequestUrl));
    }
  }

  isOpenCodeRequestBusy(requestId: string): boolean {
    return this.openCodeReplyingId() === requestId;
  }

  async answerOpenCodeQuestion(item: OpenCodeInboxItemModel, { answers, images }: QuestionReply): Promise<void> {
    await this.respondToOpenCodeRequest(item, () => this.inbox.replyToQuestion(item.id, answers, images));
  }

  async rejectOpenCodeQuestion(item: OpenCodeInboxItemModel): Promise<void> {
    await this.respondToOpenCodeRequest(item, () => this.inbox.rejectQuestion(item.id));
  }

  async replyToOpenCodePermission(item: OpenCodeInboxItemModel, reply: OpenCodePermissionReply): Promise<void> {
    await this.respondToOpenCodeRequest(item, () => this.inbox.replyToPermission(item.id, reply));
  }

  statusLabel(status: ProcessRunStatus): string {
    switch (status) {
      case 'Running': return 'Выполняется';
      case 'WaitingForUser': return this.model().run?.isWaitingForRoute ? 'Ожидает выбора связи' : 'Ожидает ответа';
      case 'WaitingForGitLabReview': return 'Ожидает GitLab review';
      case 'Completed': return 'Завершён';
      case 'Blocked': return 'Приостановлен';
      case 'Stopping': return 'Останавливается';
      case 'Stopped': return 'Остановлен';
      case 'Superseded': return 'Заменён новым запуском';
    }
  }

  discussionStatusLabel(status: GitLabReviewThreadStatus): string {
    switch (status) {
      case 'New': return 'Новый комментарий';
      case 'Processing': return 'Обрабатывается';
      case 'WaitingForUserReply': return 'Ожидает вашего ответа';
      case 'WaitingForGitLabResolution': return 'Ожидает разрешения в GitLab';
      case 'Resolved': return 'Разрешено';
      case 'Error': return 'Ошибка обработки';
    }
  }

  reviewEntryLabel(kind: GitLabReviewEntryKind): string {
    switch (kind) {
      case 'ReviewerComment': return 'Комментарий ревьюера';
      case 'UserReply': return 'Ваш ответ в GitLab';
      case 'OpenCodeDecision': return 'Решение OpenCode';
      case 'ProcessingError': return 'Ошибка обработки';
    }
  }

  reviewCommentStatus(noteId: string): string {
    const artifact = this.model().run?.artifacts.find(item => item.kind === 'GitLabReviewComment' && item.sourceId === noteId);
    if (!artifact) return 'Сохраняем комментарий';
    if (artifact.id === this.model().run?.currentArtifactId) return 'Обрабатывается сейчас';
    switch (artifact.status) {
      case 'Pending': return 'Ожидает обработки';
      case 'Processing': return 'В обработке';
      case 'Processed': return 'Обработан';
      case 'Error': return 'Ошибка обработки';
    }
  }

  isCurrentReviewComment(noteId: string): boolean {
    const run = this.model().run;
    return Boolean(run && run.artifacts.some(
      artifact => artifact.id === run.currentArtifactId && artifact.kind === 'GitLabReviewComment' && artifact.sourceId === noteId));
  }

  reviewCommentDecision(noteId: string): string | null {
    const comment = this.model().run?.artifacts.find(item => item.kind === 'GitLabReviewComment' && item.sourceId === noteId);
    if (!comment) return null;
    return this.model().run?.artifacts.find(item => item.kind === 'GitLabReviewDecision' && item.sourceArtifactId === comment.id)?.content ?? null;
  }

  mergeRequestStateLabel(state: 'Opened' | 'Merged' | 'Closed'): string {
    switch (state) {
      case 'Opened': return 'Открыт';
      case 'Merged': return 'Влит';
      case 'Closed': return 'Закрыт';
    }
  }

  private logText(kind: string, text: string): string {
    if (kind === 'StageArrived') return 'Инструкции входа выбраны по фактически пройденной связи.';
    if (kind === 'StageAfterRequested') return 'Основная работа сохранена, связь выбрана. Выполняются только инструкции после работы; переход ещё не завершён.';
    if (kind === 'StageAfterCompleted') return 'Инструкции после работы завершены и сохранены. Их повторный вызов не требуется; переход проверяется отдельно.';
    if (kind === 'ManualRouteRequested') return 'Работа завершена и сохранена. Следующую связь выбирает пользователь.';
    if (kind === 'ManualRouteAuthorized' || kind === 'ManualRouteSelected') {
      try {
        const receipt = JSON.parse(text) as { TransitionLabel?: string };
        return `${kind === 'ManualRouteSelected' ? 'Применён выбор' : 'Передан выбор'}: ${receipt.TransitionLabel ?? 'связь процесса'}.`;
      } catch { return 'Адресное решение по следующей связи.'; }
    }
    return text;
  }

  private logLabel(entry: ProcessRunLogEntryModel): string {
    switch (entry.kind) {
      case 'StageConclusion': return 'Вывод этапа';
      case 'RepeatReason': return 'Причина повтора этапа';
      case 'UserComment': return 'Ваш ответ';
      case 'GitLabComment': return 'Комментарий GitLab';
      case 'UserPromptReformulationRequested': return 'Запрошена переформулировка';
      case 'ProcessStopRequested': return 'Запрошена остановка';
      case 'ProcessStopped': return 'Процесс остановлен';
      case 'ProcessResumed': return 'Процесс возобновлён';
      case 'ProcessRefreshed': return 'Выбран этап после обновления процесса';
      case 'StageAutoContinuationRequested': return 'Автоматическое продолжение исходного чата';
      case 'StageAutoResultRequested': return 'Автоматический запрос итога в исходном чате';
      case 'StageAssessment': return 'Оценка условия и переход';
      case 'StageResultRequested': return 'Запрошен итог этапа';
      case 'StageModelChanged': return 'Изменена модель этапа задачи';
      case 'TaskSupplementRecorded': return 'Дополнение задачи учтено для продолжения';
      case 'TaskSupplementApplied': return 'Координатор скорректировал задание этапа';
      case 'ManualRouteRequested': return 'Ожидание выбора связи';
      case 'ManualRouteAuthorized': return 'Выбор отправлен';
      case 'ManualRouteSelected': return 'Выбрана следующая связь';
      case 'StageArrived': return 'Вход по связи процесса';
      case 'StageAfterRequested': return 'Инструкции после работы';
      case 'StageAfterCompleted': return 'Завершающая фаза выполнена';
      default: return entry.kind;
    }
  }

  backToProject(): void { void this.router.navigate(['/projects', this.projectId]); }

  dispose(): void {
    this.panelSubscription.unsubscribe();
    this.analyses.dispose();
    this.supplements.dispose();
    this.application.dispose();
    this.scripts.dispose();
    this.git.dispose();
    this.diff.dispose();
    window.clearInterval(this.clockHandle);
    this.disposed = true;
    this.activityRequest++;
    this.pausePolling();
  }

  private pausePolling(): void {
    if (this.refreshHandle !== null) window.clearInterval(this.refreshHandle);
    if (this.reviewRefreshHandle !== null) window.clearInterval(this.reviewRefreshHandle);
    this.refreshHandle = null;
    this.reviewRefreshHandle = null;
  }

  private updatePolling(status?: ProcessRunStatus): void {
    if (this.canChangeStageModel() && !this.model().stageModelsLoaded && !this.model().stageModelsLoading) void this.loadStageModels();
    void this.refreshAgentActivity();
    if (this.refreshHandle !== null) {
      window.clearInterval(this.refreshHandle);
      this.refreshHandle = null;
    }
    if (status) {
      this.refreshHandle = window.setInterval(() => void this.refreshRun(), !this.processRefreshActive() && (status === 'Completed' || status === 'Stopped') ? 10000 : 1800);
    }
  }

  private updateReviewPolling(status?: ProcessRunStatus, hasMergeRequest = false): void {
    if (this.reviewRefreshHandle !== null) {
      window.clearInterval(this.reviewRefreshHandle);
      this.reviewRefreshHandle = null;
    }
    if (!this.processRefreshActive() && hasMergeRequest && status === 'WaitingForGitLabReview')
      this.reviewRefreshHandle = window.setInterval(() => void this.refreshReview(), 10000);
  }

  private async refreshReview(): Promise<void> {
    const ownUrl = this.model().task?.gitLabMergeRequestUrl;
    const runId = this.model().run?.id;
    if (!ownUrl) return;
    try {
      const review = await this.api.getGitLabReview(this.projectId, this.taskId);
      if (this.model().task?.gitLabMergeRequestUrl === ownUrl && this.model().run?.id === runId)
        this.update({ review: review && this.sameMrUrl(review.mergeRequestUrl, ownUrl) ? review : null });
    } catch (error) {
      if (this.model().task?.gitLabMergeRequestUrl === ownUrl && this.model().run?.id === runId)
        this.update({ error: apiErrorMessage(error, 'Не удалось обновить состояние GitLab review.') });
    }
  }

  private sameMrUrl(left: string, right: string): boolean {
    return left.replace(/\/+$/, '').toLowerCase() === right.replace(/\/+$/, '').toLowerCase();
  }

  private async refreshRun(): Promise<void> {
    if (this.refreshingProcess() || this.switchingProcess()) return;
    const expectedRevision = this.runRevision;
    const expectedRunId = this.model().run?.id;
    try {
      const previousRun = this.model().run;
      const run = await this.api.getProcessRun(this.projectId, this.taskId);
      // Worktree preparation changes the stage or working directory. Reload its saved
      // binding then, rather than loading the entire task on every status poll.
      const task = run && (run.currentStageId !== previousRun?.currentStageId || run.workingDirectory !== previousRun?.workingDirectory)
        ? await this.api.getTask(this.projectId, this.taskId) : this.model().task;
      if (this.refreshingProcess() || this.switchingProcess() || this.model().run?.id !== expectedRunId || this.runRevision !== expectedRevision) return;
      if (run && run.id !== this.model().run?.id) {
        this.update({ selectedSwitchProcessId: '', selectedArtifactCommentIds: [], artifactCommentDrafts: {} });
      }
      const ownUrlChanged = Boolean(task && run && this.model().task?.gitLabMergeRequestUrl !== run.gitLabMergeRequestUrl);
      this.update({ run, ...(task && run ? { task: { ...task, gitLabMergeRequestUrl: run.gitLabMergeRequestUrl } } : {}),
        ...(ownUrlChanged ? { review: null } : {}) });
      if (ownUrlChanged && run?.gitLabMergeRequestUrl) void this.refreshReview();
      await this.loadArtifactComments(run ? [run] : []);
      if (this.timelineLoaded) await this.refreshTimeline();
      else if (run) void this.loadMoreTimeline();
      this.updatePolling(run?.status);
      this.updateReviewPolling(run?.status, Boolean(this.model().task?.gitLabMergeRequestUrl));
    } catch (error) {
      this.update({ error: apiErrorMessage(error, 'Не удалось обновить статус задачи.') });
    }
  }

  private async refreshAgentActivity(): Promise<void> {
    const run = this.model().run;
    const execution = this.activityExecution();
    if (this.disposed || this.processRefreshActive() || !run || !execution?.chatUrl) return;
    const executionId = execution.executionId;
    const key = `${run.id}:${executionId}`;
    if (this.activityInFlight === key) return;
    this.activityInFlight = key;
    const request = ++this.activityRequest;
    const isCurrent = () => !this.disposed && request === this.activityRequest &&
      this.model().run?.id === run.id && this.activityExecution()?.executionId === executionId &&
      !this.refreshingProcess() && !this.switchingProcess();
    try {
      const snapshot = await this.api.getAgentActivity(this.projectId, this.taskId);
      if (isCurrent() && snapshot.runId === run.id && snapshot.stageExecutionId === executionId)
        this.update({ agentActivity: snapshot, agentActivityUnavailable: false });
    } catch {
      if (isCurrent()) this.update({ agentActivity: { runId: run.id, stageExecutionId: executionId, activity: null }, agentActivityUnavailable: true });
    } finally {
      if (request === this.activityRequest) this.activityInFlight = null;
    }
  }

  private async respondToOpenCodeRequest(item: OpenCodeInboxItemModel, action: () => Promise<void>): Promise<void> {
    this.openCodeReplyingId.set(item.id);
    this.update({ error: null });
    try {
      await action();
      await this.refreshRun();
    } catch (error) {
      this.update({ error: apiErrorMessage(error, 'Не удалось ответить на запрос OpenCode.') });
    } finally {
      this.openCodeReplyingId.set(null);
    }
  }

  private update(patch: Partial<TaskProgressPageModel>): void {
    if ('run' in patch) {
      const previous = this.responseDraftKey(this.model().run);
      if (previous !== this.responseDraftKey(patch.run ?? null)) {
        this.responseImages.set([]);
        patch = { ...patch, response: '' };
      }
    }
    if ('run' in patch) this.analyses.setHasRun(!!patch.run);
    if ('run' in patch) this.supplements.setRun(patch.run?.id ?? null);
    if ('run' in patch) this.runRevision++;
    this.model.update((current) => ({ ...current, ...patch }));
    if (this.model().task && ('task' in patch || 'run' in patch)) {
      const task = this.model().task!;
      this.git.setContext(this.model().run?.workingDirectory ?? task.worktreePath, task.parentBranch);
      this.diff.setContext(this.model().run?.workingDirectory ?? task.worktreePath, task.parentBranch, this.model().run?.id ?? null, task.isArchived);
    }
  }

  private responseDraftKey(run: ProcessRunModel | null): string | null {
    if (run?.status !== 'WaitingForUser') return null;
    return run.pendingInteractionId ?? run.currentWaitRequestId ?? null;
  }

  private toProjectHeader(project: ProjectModel): { name: string } { return { name: project.name }; }

  private toTaskHeader(task: ProjectTaskModel): TaskHeaderViewModel {
    return {
      title: task.title ?? 'Задача без названия',
      description: task.description,
      gitLabMergeRequestUrl: task.gitLabMergeRequestUrl,
      isArchived: task.isArchived,
      images: task.images.map(image => ({
        id: image.id,
        fileName: image.fileName,
        url: `/api/projects/${this.projectId}/tasks/${task.id}/images/${image.id}`,
      })),
    };
  }

  private toRunViewModel(run: ProcessRunModel): TaskProgressRunViewModel {
    return {
      preferredDocumentId: run.artifacts.filter(item => item.kind === 'Markdown' && item.stageExecutionId === run.currentStageExecutionId).at(-1)?.id ?? null,
      workArtifacts: this.toWorkArtifacts(run),
      workingDirectory: run.workingDirectory,
      id: run.id,
      processName: run.processName,
      status: run.status,
      statusLabel: this.statusLabel(run.status),
      currentStageExecutionId: run.currentStageExecutionId,
      currentArtifactId: run.currentArtifactId,
      currentUserPrompt: run.currentUserPrompt,
      error: run.error,
      stageExecutions: run.stageExecutions.map((execution) => this.toStageExecutionViewModel(execution)),
      taskLog: run.taskLog.map((entry) => this.toLogEntryViewModel(entry, run)),
      artifacts: run.artifacts,
    };
  }

  private toTimelineEntry(entry: TaskTimelineEntryModel): StageTimelineViewModel {
    const documentLabels = { Requirements: 'Требования', EngineeringDecisions: 'Инженерные решения', Supporting: 'Документ',
      ReviewFeedback: 'Замечания к документам', ReviewResolution: 'Решения по замечаниям' };
    const kindLabels = { Markdown: 'Документ', GitLabReviewComment: 'Комментарий GitLab', GitLabReviewDecision: 'Решение GitLab',
      Worktree: 'Рабочее дерево', WorkingDirectory: 'Рабочая директория', Image: 'Изображение' };
    const execution = entry.execution;
    const refresh = entry.refresh;
    const refreshStatus = { Queued: 'В очереди', Assessing: 'Идёт оценка', Completed: 'Обновление завершено', Failed: 'Ошибка обновления', Interrupted: 'Обновление приостановлено' };
    const boundaryLabels = { ProcessStarted: 'Процесс запущен', ProcessUpdated: 'Процесс обновлён', ProcessSwitched: 'Процесс изменён',
      HistoricalRun: 'Сохранённый запуск процесса', Unassigned: 'Без привязки к запуску этапа', StageExecution: 'Этап', ProcessRefresh: 'Обновление процесса' };
    return {
      id: entry.id, kind: entry.kind, runLabel: `${entry.processName} · запуск ${entry.runId.slice(0, 8)}`,
      historyNote: entry.historical ? 'Исторические данные: порядок запусков восстановлен; точное время и причина перехода не сохранены.' : null,
      timing: this.toTimingViewModel(refresh?.timing ?? execution?.timing ?? null),
      chatUrl: refresh?.chatUrl ?? execution?.chatUrl ?? null,
      refresh: refresh ? { statusLabel: refreshStatus[refresh.status], error: refresh.error,
        countsLabel: refresh.progress ? `Субагенты: ${refresh.progress.completedSubagents} из ${refresh.progress.plannedSubagents}. Сессии: ${refresh.progress.createdSessions} из ${refresh.progress.plannedSessions}.` : null,
        endedAtLabel: ['Completed', 'Failed', 'Interrupted'].includes(refresh.status) && refresh.timing
          ? new Date(refresh.timing.updatedAt).toLocaleString('ru-RU') : null } : null,
      title: refresh ? `Обновление процесса · попытка №${refresh.id}` : execution ? `${execution.stagePosition} ${execution.stageTitle ?? 'Этап без названия'}` : boundaryLabels[entry.kind],
      executionLabel: refresh ? 'Оценка продолжения в актуальной версии процесса' : execution ? `Запуск этапа ${execution.executionNumber} · выполнение №${execution.sequence}`
        : entry.previousRunId ? `Предыдущий запуск: ${entry.previousRunId.slice(0, 8)}`
        : entry.kind === 'Unassigned' ? 'Этап возникновения не записан' : 'Начало запуска',
      timestamp: entry.occurredAt ? {
        iso: entry.occurredAt,
        date: new Date(entry.occurredAt).toLocaleDateString('ru-RU', { day: '2-digit', month: '2-digit', year: 'numeric' }),
        time: new Date(entry.occurredAt).toLocaleTimeString('ru-RU', { hour: '2-digit', minute: '2-digit', second: '2-digit' }),
        label: entry.kind === 'StageExecution' ? 'Начало этапа' : 'Дата и время события',
      } : null,
      current: entry.current,
      artifacts: [...entry.artifacts].sort((left, right) => Date.parse(right.artifact.createdAt) - Date.parse(left.artifact.createdAt)).map(({ artifact: item, sourceName, sourceKind, isReplaced }) => {
        return { id: item.id, name: item.name, content: item.content,
          images: item.kind === 'Image' ? [{ id: item.id, fileName: item.name, role: item.role ?? null, url: this.artifactImageUrl(entry.runId, item.id) }] : [],
          kindLabel: item.documentType ? documentLabels[item.documentType] : kindLabels[item.kind],
          createdAt: new Date(item.createdAt).toLocaleString('ru-RU'),
          editionLabel: item.kind === 'Markdown' ? isReplaced ? 'Предыдущая редакция' : 'Актуальная редакция' : null,
          sourceLabel: sourceName ? `${item.kind === 'Markdown' && sourceKind === 'Markdown' ? 'Обновляет' : 'Связан с'} «${sourceName}»` : null };
      }),
      decisions: [...entry.decisions].sort((left, right) => right.sequence - left.sequence).map(item => ({ sequence: item.sequence, executionNumber: item.executionNumber, kind: item.kind,
        kindLabel: this.logLabel(item), text: this.logText(item.kind, item.text), stageLabel: execution?.stageTitle ?? 'Этап не записан' })),
    };
  }

  private toWorkArtifacts(run: ProcessRunModel): ArtifactReviewItemViewModel[] {
    const markdown = run.artifacts.filter(item => item.kind === 'Markdown');
    const replacedIds = new Set(markdown.flatMap(item => item.sourceArtifactId ? [item.sourceArtifactId] : []));
    const comments = this.model().artifactComments[run.id] ?? [];
    const selected = new Set(this.model().selectedArtifactCommentIds);
    const byId = new Map(markdown.map(item => [item.id, item]));
    const ancestry = (item: ProcessArtifactModel): string[] => {
      const ids: string[] = []; let parent: ProcessArtifactModel | undefined = item;
      while (parent && !ids.includes(parent.id)) { ids.push(parent.id); parent = parent.sourceArtifactId ? byId.get(parent.sourceArtifactId) : undefined; }
      return ids;
    };
    const submitted = new Set(markdown.filter(item => item.documentType === 'ReviewFeedback').flatMap(item => item.reviewDetails?.commentIds ?? []));
    for (const entry of run.taskLog.filter(item => item.kind === 'UserComment' && item.text.includes('Внутреннее ревью Markdown-артефактов')))
      for (const match of entry.text.matchAll(/Comment ID:\s*([0-9a-f-]{36})/gi)) submitted.add(match[1].toLowerCase());
    const outcomeLabels = { Planned: 'Принято к исправлению', Addressed: 'Обработано', Rejected: 'Не принято — есть обоснование', NeedsClarification: 'Нужны уточнения' };
    const responses = new Map(markdown.filter(item => !replacedIds.has(item.id) && item.documentType === 'ReviewResolution')
      .flatMap(item => (item.reviewDetails?.responses ?? []).map(response => [response.commentId,
        { ...response, outcome: outcomeLabels[response.outcome], documentRootId: ancestry(item).at(-1)! }] as const)));
    return markdown.filter(item => !replacedIds.has(item.id)).map(item => {
      const ids = ancestry(item); const lineage = new Set(ids); const rootId = ids.at(-1)!;
      if (!this.artifactLines.has(item.id)) this.artifactLines.set(item.id, item.content.replace(/\r\n?/g, '\n').split('\n').map((text, index) => ({ number: index + 1, text })));
      return { id: item.id, rootId, documentType: item.documentType ?? null, role: item.role ?? null, name: item.name, markdown: item.content,
        lines: this.artifactLines.get(item.id)!, createdAt: new Date(item.createdAt).toLocaleString('ru-RU'),
        comments: comments.filter(comment => lineage.has(comment.artifactId)).map(comment => ({ ...comment, anchor: comment.anchor ?? null,
          images: (comment.images ?? []).map(image => ({ ...image, url: `/api/projects/${this.projectId}/tasks/${this.taskId}/process-runs/${run.id}/artifact-comments/${comment.id}/images/${image.id}` })),
          submittedForReview: submitted.has(comment.id), response: responses.get(comment.id) ?? null,
          currentEdition: comment.artifactId === item.id, createdAt: new Date(comment.createdAt).toLocaleString('ru-RU'), selected: selected.has(comment.id) })),
      };
    });
  }

  private async loadArtifactComments(runs: ProcessRunModel[]): Promise<void> {
    const values = await Promise.all(runs.filter(run => run.artifacts.some(item => item.kind === 'Markdown')).map(async run =>
      ({ runId: run.id, comments: await this.api.listArtifactComments(this.projectId, this.taskId, run.id) })));
    for (const value of values) {
      // Comments are append-only. Preserve a locally saved comment if an older poll finishes after the POST.
      const byId = new Map([...(this.model().artifactComments[value.runId] ?? []), ...value.comments].map(item => [item.id, item]));
      const comments = [...byId.values()].sort((left, right) => left.createdAt.localeCompare(right.createdAt));
      this.update({ artifactComments: { ...this.model().artifactComments, [value.runId]: comments } });
    }
  }

  private toStageExecutionViewModel(execution: ProcessRunStageExecutionModel): StageExecutionViewModel {
    return {
      timing: this.toTimingViewModel(execution.timing),
      executionId: execution.executionId,
      stagePosition: execution.stagePosition ?? null,
      stageTitle: execution.stageTitle ?? null,
      sequence: execution.sequence,
      executionNumber: execution.executionNumber,
      chatUrl: execution.chatUrl,
    };
  }

  private toTimingViewModel(timing: ProcessStageTimingModel | null): StageTimingViewModel | null {
    if (!timing) return null;
    const elapsed = Math.max(0, this.now() - Date.parse(timing.updatedAt));
    return {
      startedAt: timing.startedAt, startedAtLabel: new Date(timing.startedAt).toLocaleString('ru-RU'),
      processingLabel: this.durationLabel(timing.processingMilliseconds + (timing.state === 'Processing' ? elapsed : 0)),
      waitingLabel: this.durationLabel(timing.waitingMilliseconds + (timing.state === 'Waiting' ? elapsed : 0)),
      stateLabel: timing.state === 'Processing' ? 'Идёт обработка' : timing.state === 'Waiting' ? 'Ожидает ответа или разрешения'
        : timing.state === 'Finished' ? 'Подсчёт завершён' : 'Подсчёт приостановлен',
    };
  }

  private durationLabel(milliseconds: number): string {
    const seconds = Math.floor(Math.max(0, milliseconds) / 1000);
    const days = Math.floor(seconds / 86400);
    const clock = [Math.floor(seconds / 3600) % 24, Math.floor(seconds / 60) % 60, seconds % 60]
      .map(value => String(value).padStart(2, '0')).join(':');
    return days > 0 ? `${days} д ${clock}` : clock;
  }

  private toLogEntryViewModel(entry: ProcessRunLogEntryModel, run: ProcessRunModel): TaskLogEntryViewModel {
    const stage = run.stages.find(item => item.stageId === entry.stageId);
    return {
      sequence: entry.sequence,
      executionNumber: entry.executionNumber,
      kind: entry.kind,
      kindLabel: this.logLabel(entry),
      text: this.logText(entry.kind, entry.text),
      stageLabel: stage ? `${stage.position} ${stage.title}` : 'Этап не указан',
    };
  }
}
