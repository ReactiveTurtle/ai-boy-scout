import { computed, signal } from '@angular/core';
import { ActivatedRoute, Router } from '@angular/router';
import { Subscription } from 'rxjs';
import { ProcessModel, ProcessRunModel, ProcessRunStatus, ProjectModel, ProjectTaskImageViewModel } from '../../../shared/models/todo-graph.models';
import { TodoGraphApiServiceInterface } from '../../../shared/services/todo-graph-api.service.interface';
import { apiErrorMessage } from '../../../shared/utils/api-error-message';
import { ProjectPageModel, ProjectTaskRowState } from './project.model';

export interface ProjectHeaderViewModel {
  id: string;
  name: string;
  fullPath: string;
  initial: string;
}

export interface ProcessChoiceViewModel {
  id: string;
  name: string;
  ready: boolean;
}

export interface ProcessRunBadgeViewModel {
  status: ProcessRunStatus;
  statusLabel: string;
  processName: string;
  statusIcon: string;
  currentStageLabel: string | null;
  currentStageTitle: string | null;
  progressPercent: number;
}

export interface ProjectTaskRowViewModel {
  id: string;
  taskLink: string[];
  title: string;
  taskNumber: string | null;
  description: string;
  gitLabMergeRequestUrl: string | null;
  isArchived: boolean;
  images: ProjectTaskImageViewModel[];
  run: ProcessRunBadgeViewModel | null;
  selectedProcessId: string;
  starting: boolean;
}

const emptyState = (): ProjectPageModel => ({
  project: null,
  tasks: [],
  processes: [],
  taskDescription: '',
  taskImages: [],
  showArchived: false,
  activeCount: 0,
  archivedCount: 0,
  searchQuery: '',
  statusFilter: '',
  showFilters: false,
  pathCopied: false,
  openTaskMenuId: null,
  addingTask: false,
  loading: true,
  error: null,
});

export class ProjectViewModel {
  readonly navigation = computed(() => ({ projectName: this.project()?.name ?? null }));
  private readonly model = signal(emptyState());
  private readonly projectId: string;
  private readonly viewSubscription: Subscription;
  readonly project = computed(() => this.model().project ? this.toProjectHeader(this.model().project!) : null);
  readonly tasks = computed(() => this.model().tasks.map((row) => this.toTaskRow(row)));
  readonly visibleTasks = computed(() => {
    const query = this.model().searchQuery.trim().toLocaleLowerCase('ru');
    const status = this.model().statusFilter;
    return this.tasks().filter(row => (!status || (row.run?.status ?? 'not-started') === status)
      && (!query || [row.title, row.taskNumber, row.description, row.run?.processName, row.run?.currentStageTitle]
        .some(value => value?.toLocaleLowerCase('ru').includes(query))));
  });
  readonly activeCount = computed(() => this.model().activeCount);
  readonly archivedCount = computed(() => this.model().archivedCount);
  readonly searchQuery = computed(() => this.model().searchQuery);
  readonly statusFilter = computed(() => this.model().statusFilter);
  readonly showFilters = computed(() => this.model().showFilters);
  readonly pathCopied = computed(() => this.model().pathCopied);
  readonly openTaskMenuId = computed(() => this.model().openTaskMenuId);
  readonly statusChoices = [
    { value: 'not-started', label: 'Не запущена' },
    { value: 'Running', label: 'Выполняется' },
    { value: 'WaitingForUser', label: 'Ожидает ответа' },
    { value: 'WaitingForGitLabReview', label: 'Ожидает ревью' },
    { value: 'Blocked', label: 'Приостановлена' },
    { value: 'Completed', label: 'Завершена' },
    { value: 'Stopping', label: 'Останавливается' },
    { value: 'Stopped', label: 'Остановлена' },
    { value: 'Superseded', label: 'Заменена новым запуском' },
  ];
  readonly processes = computed(() => this.model().processes.map((process) => this.toProcessChoice(process)));
  readonly taskDescription = computed(() => this.model().taskDescription);
  readonly showArchived = computed(() => this.model().showArchived);
  readonly taskImages = computed(() => this.model().taskImages);
  readonly addingTask = computed(() => this.model().addingTask);
  readonly loading = computed(() => this.model().loading);
  readonly error = computed(() => this.model().error);
  readonly readyProcessCount = computed(() => this.model().processes.filter((process) => this.isProfileReady(process)).length);
  readonly unconfiguredProcessCount = computed(() => this.model().processes.length - this.readyProcessCount());

  constructor(
    private readonly api: TodoGraphApiServiceInterface,
    route: ActivatedRoute,
    private readonly router: Router,
  ) {
    this.projectId = route.snapshot.paramMap.get('projectId') ?? '';
    this.update({ showArchived: route.snapshot.queryParamMap.get('view') === 'archive' });
    this.viewSubscription = route.queryParamMap.subscribe(params => {
      void this.setArchivedView(params.get('view') === 'archive');
    });
  }

  async load(): Promise<void> {
    this.update({ loading: true, error: null });
    try {
      const [projects, activeTasks, archivedTasks, processes] = await Promise.all([
        this.api.listProjects(),
        this.api.listTasks(this.projectId),
        this.api.listArchivedTasks(this.projectId),
        this.api.listProcesses(),
      ]);
      const project = projects.find((item) => item.id === this.projectId) ?? null;
      const tasks = this.model().showArchived ? archivedTasks : activeTasks;
      const taskRows = await Promise.all(tasks.map(async (task): Promise<ProjectTaskRowState> => ({
        task,
        run: await this.api.getProcessRun(this.projectId, task.id),
        selectedProcessId: '',
        starting: false,
      })));
      this.update({ project, tasks: taskRows, activeCount: activeTasks.length, archivedCount: archivedTasks.length, processes, loading: false });
    } catch (error) {
      this.update({ loading: false, error: apiErrorMessage(error, 'Не удалось загрузить проект.') });
    }
  }

  setTaskDescription(value: string): void { this.update({ taskDescription: value }); }
  setTaskImages(files: readonly File[]): void { this.update({ taskImages: files }); }

  setSearchQuery(value: string): void { this.update({ searchQuery: value }); }
  setStatusFilter(value: string): void { this.update({ statusFilter: value }); }
  toggleFilters(): void { this.update({ showFilters: !this.model().showFilters }); }
  toggleTaskMenu(taskId: string): void { this.update({ openTaskMenuId: this.model().openTaskMenuId === taskId ? null : taskId }); }
  closeTaskMenu(): void { this.update({ openTaskMenuId: null }); }
  clearFilters(): void { this.update({ searchQuery: '', statusFilter: '' }); }

  async copyProjectPath(): Promise<void> {
    const path = this.project()?.fullPath;
    if (!path) return;
    try {
      await navigator.clipboard.writeText(path);
      this.update({ pathCopied: true });
    } catch {
      this.update({ error: 'Не удалось скопировать путь. Его можно выделить и скопировать вручную.' });
    }
  }

  async setArchivedView(archived: boolean): Promise<void> {
    if (this.model().showArchived === archived) return;
    this.update({ showArchived: archived, openTaskMenuId: null });
    await this.load();
  }

  async archiveTask(taskId: string): Promise<void> {
    if (!window.confirm('Архивировать задачу?\n\nОна будет перенесена в архив. Позже её можно будет вернуть в список задач.')) return;
    await this.setTaskArchived(taskId, true);
  }
  async restoreTask(taskId: string): Promise<void> { await this.setTaskArchived(taskId, false); }

  private async setTaskArchived(taskId: string, archived: boolean): Promise<void> {
    this.update({ error: null, openTaskMenuId: null });
    try {
      await this.api.setTaskArchived(this.projectId, taskId, archived);
      await this.load();
    } catch (error) {
      this.update({ error: apiErrorMessage(error, archived ? 'Не удалось архивировать задачу.' : 'Не удалось восстановить задачу.') });
    }
  }

  selectProcess(taskId: string, processId: string): void {
    this.update({ tasks: this.model().tasks.map((row) => row.task.id === taskId ? { ...row, selectedProcessId: processId } : row) });
  }

  async createTask(): Promise<void> {
    const { addingTask, showArchived, taskDescription, taskImages } = this.model();
    if (addingTask || showArchived) return;
    const description = taskDescription.trim();
    if (!description) {
      this.update({ error: 'Укажите описание задачи.' });
      return;
    }

    this.update({ addingTask: true, error: null });
    try {
      const task = await this.api.createTask(this.projectId, { description, images: [...taskImages] });
      this.update({ tasks: [{ task, run: null, selectedProcessId: '', starting: false }, ...this.model().tasks], activeCount: this.model().activeCount + 1, taskDescription: '', taskImages: [], addingTask: false });
    } catch (error) {
      this.update({ addingTask: false, error: apiErrorMessage(error, 'Не удалось создать задачу.') });
    }
  }

  async startProcess(taskId: string): Promise<void> {
    const row = this.model().tasks.find((item) => item.task.id === taskId);
    if (!row || row.run) return;
    const process = this.model().processes.find((item) => item.id === row.selectedProcessId);
    if (!process) {
      this.update({ error: 'Выберите процесс для запуска задачи.' });
      return;
    }
    if (!this.isProfileReady(process)) {
      this.update({ error: `Перед запуском настройте модель OpenCode и общий промпт процесса «${process.name}».` });
      return;
    }

    this.update({
      error: null,
      tasks: this.model().tasks.map((item) => item.task.id === taskId ? { ...item, starting: true } : item),
    });
    try {
      await this.api.startProcessRun(this.projectId, taskId, process.id);
      await this.router.navigate(['/projects', this.projectId, 'tasks', taskId]);
    } catch (error) {
      this.update({ error: apiErrorMessage(error, 'Не удалось запустить процесс.') });
      this.update({ tasks: this.model().tasks.map((item) => item.task.id === taskId ? { ...item, starting: false } : item) });
    }
  }

  openTask(taskId: string): void { void this.router.navigate(['/projects', this.projectId, 'tasks', taskId]); }
  backToProjects(): void { void this.router.navigate(['/']); }

  dispose(): void {
    this.viewSubscription.unsubscribe();
  }

  private isProfileReady(process: ProcessModel): boolean {
    return Boolean(process.openCodeModel?.trim() && process.openCodePrompt?.trim());
  }

  private toProjectHeader(project: ProjectModel): ProjectHeaderViewModel {
    return { id: project.id, name: project.name, fullPath: project.fullPath, initial: project.name.slice(0, 1).toUpperCase() };
  }

  private toProcessChoice(process: ProcessModel): ProcessChoiceViewModel {
    return { id: process.id, name: process.name, ready: this.isProfileReady(process) };
  }

  private toTaskRow(row: ProjectTaskRowState): ProjectTaskRowViewModel {
    return {
      id: row.task.id,
      taskLink: ['/projects', this.projectId, 'tasks', row.task.id],
      title: row.task.title ?? 'Новая задача',
      taskNumber: row.task.taskNumber,
      description: row.task.description,
      gitLabMergeRequestUrl: row.task.gitLabMergeRequestUrl,
      isArchived: row.task.isArchived,
      images: row.task.images.map(image => ({
        id: image.id,
        fileName: image.fileName,
        url: `/api/projects/${this.projectId}/tasks/${row.task.id}/images/${image.id}`,
      })),
      run: row.run ? this.toRunBadge(row.run) : null,
      selectedProcessId: row.selectedProcessId,
      starting: row.starting,
    };
  }

  private toRunBadge(run: ProcessRunModel): ProcessRunBadgeViewModel {
    const index = run.stages.findIndex(stage => stage.stageId === run.currentStageId);
    return {
      status: run.status,
      statusLabel: this.statusLabel(run.status),
      statusIcon: run.status === 'Running' ? 'autorenew' : run.status === 'Completed' ? 'check_circle'
        : run.status === 'Blocked' ? 'pause' : run.status === 'Stopped' || run.status === 'Stopping' ? 'stop_circle'
        : run.status === 'Superseded' ? 'swap_horiz' : 'schedule',
      processName: run.processName,
      currentStageLabel: index >= 0 ? `Этап ${index + 1} из ${run.stages.length}` : null,
      currentStageTitle: index >= 0 ? run.stages[index].title : null,
      progressPercent: run.status === 'Completed' ? 100 : index >= 0 ? (index + 1) / run.stages.length * 100 : 0,
    };
  }

  private statusLabel(status: ProcessRunStatus): string {
    switch (status) {
      case 'Running': return 'Выполняется';
      case 'WaitingForUser': return 'Ожидает ответа';
      case 'WaitingForGitLabReview': return 'Ожидает ревью';
      case 'Completed': return 'Завершена';
      case 'Blocked': return 'Приостановлена';
      case 'Stopping': return 'Останавливается';
      case 'Stopped': return 'Остановлена';
      case 'Superseded': return 'Заменена новым запуском';
    }
  }

  private update(patch: Partial<ProjectPageModel>): void {
    this.model.update((current) => ({ ...current, ...patch }));
  }
}
