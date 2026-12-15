import { computed, signal } from '@angular/core';
import { ActivatedRoute, Router } from '@angular/router';
import { Subscription } from 'rxjs';
import { TodoGraphApiServiceInterface } from '../../../shared/services/todo-graph-api.service.interface';
import { RepositoryGitApiServiceInterface } from '../../../shared/services/repository-git-api.service.interface';
import { apiErrorMessage } from '../../../shared/utils/api-error-message';
import { WorktreePageModel } from './worktree.model';
import { WorktreeWorkApi } from '../shared/services/worktree-work-api.service.interface';
import { WorktreeWorkViewModel } from './worktree-work.view-model';
import { WorktreePluginTabsViewModel, WorktreeSection } from './worktree-plugin-tabs.view-model';
import { PluginServiceInterface } from '../../../shared/plugins/plugin.service.interface';
import { ProjectContributionsViewModel } from '../../../shared/plugins/project-contributions.view-model';
import { PluginNavigationRequest, readPluginNavigationIntent } from '../../../shared/plugins/plugin-navigation';

export class WorktreeViewModel {
  readonly projectId: string;
  readonly work: WorktreeWorkViewModel;
  private readonly query: Subscription;
  private readonly model = signal<WorktreePageModel>({ project: null, status: null, directory: '', comparison: 'Unstaged', loading: true, error: null });
  private disposed = false;
  private started = false;
  private revision = 0;
  readonly project = computed(() => this.model().project);
  readonly navigation = computed(() => ({ projectName: this.project()?.name ?? null }));
  readonly directory = computed(() => this.model().directory);
  readonly comparison = computed(() => this.model().comparison);
  readonly pluginChangesManaged = signal(true);
  setPluginChangesManaged(managed: boolean): void { this.pluginChangesManaged.set(managed); }
  private readonly requestedSection = signal<WorktreeSection>('work');
  readonly section = computed(() => this.pluginTabs.resolved());
  readonly pluginTabs: WorktreePluginTabsViewModel;
  readonly panels: ProjectContributionsViewModel;
  readonly processPickerRequest = signal(0);
  readonly actionNotice = signal<string | null>(null);
  readonly navigationNotice = signal<string | null>(null);
  private navigationPending = false;
  readonly openingFolder = signal(false);
  readonly workNeedsAttention = computed(() => { const run = this.work.run(); return !!run?.currentUserPrompt || !!run?.error || run?.status === 'Blocked' || run?.status === 'WaitingForUser' || !!run?.isWaitingForRoute || this.work.uncertain() || this.work.commandUncertain() || !!this.work.error(); });
  showSection(section: WorktreeSection): void {
    this.navigationNotice.set(null);
    this.pluginTabs.visit(this.requestedSection());
    this.requestedSection.set(section); this.pluginTabs.visit(section);
    void this.router.navigate([], { queryParams: { tab: section === 'work' ? null : section }, queryParamsHandling: 'merge', preserveFragment: true, replaceUrl: true });
  }
  async copyDirectory(): Promise<void> { try { await navigator.clipboard.writeText(this.directory()); this.actionNotice.set('Путь скопирован.'); } catch { this.actionNotice.set('Не удалось скопировать путь.'); } }
  async openFolder(): Promise<void> { if (this.openingFolder()) return; this.openingFolder.set(true); try { const result = await this.git.openWorktreeFolder(this.projectId, this.directory()); this.actionNotice.set(result.started ? 'Папка открыта.' : 'Открытие папки недоступно.'); } catch (error) { this.actionNotice.set(apiErrorMessage(error, 'Не удалось открыть папку.')); } finally { this.openingFolder.set(false); } }
  async refreshAll(): Promise<void> { await this.load(); this.pluginEpoch.update(value => value + 1); }
  private readonly pluginEpoch = signal(0);
  readonly pluginContext = computed(() => ({ projectId: this.projectId, directory: this.directory(), epoch: this.pluginEpoch() }));
  readonly changesContext = computed(() => ({ ...this.pluginContext(), active: this.section() === 'changes' }));
  readonly panelContext = computed(() => ({ ...this.pluginContext(), active: true }));
  private readonly tabContexts = computed(() => new Map(this.pluginTabs.entries().map(tab => [tab.key, { ...this.pluginContext(), active: this.section() === tab.key }])));
  tabContext(key: WorktreeSection) { return this.tabContexts().get(key) ?? this.pluginContext(); }
  readonly dialogContext = computed(() => ({ ...this.pluginContext(), active: this.section() === 'work', decisionAnchor: '#worktree-process-actions', hostProcess: true }));
  navigateContribution(request: PluginNavigationRequest): void {
    const intent = readPluginNavigationIntent(request.intent), scope = request.scope;
    if (!intent || this.disposed || scope.active === false || scope.projectId !== this.projectId || !scope.directory || scope.directory !== this.directory() || scope.epoch !== this.pluginEpoch() ||
      this.route.snapshot.paramMap.get('projectId') !== this.projectId || this.route.snapshot.queryParamMap.get('directory') !== this.directory()) return;
    request.accept();
    if (this.navigationPending) { this.navigationNotice.set('Переход к вкладке уже выполняется.'); return; }
    const target = this.pluginTabs.navigationTarget(intent.alias);
    if (!target.tab) { this.navigationNotice.set(target.reason); return; }
    this.navigationNotice.set(null); this.navigationPending = true;
    const directory = this.directory();
    let transition: Promise<boolean>;
    try { transition = this.router.navigate([], { queryParams: { ...intent.query, tab: intent.alias }, queryParamsHandling: 'merge',
      ...(intent.fragment === undefined ? { preserveFragment: true } : { fragment: intent.fragment }) }); }
    catch { this.navigationPending = false; this.navigationNotice.set('Не удалось открыть вкладку. Исходный ввод сохранён; проверьте доступность и повторите переход.'); return; }
    void transition
      .then(done => { if (!this.disposed && directory === this.directory()) this.navigationNotice.set(done ? null : 'Переход отменён. Исходный ввод сохранён; повторите переход, когда будете готовы.'); })
      .catch(() => { if (!this.disposed && directory === this.directory()) this.navigationNotice.set('Не удалось открыть вкладку. Исходный ввод сохранён; проверьте доступность и повторите переход.'); })
      .finally(() => { this.navigationPending = false; });
  }
  pluginChanged(kind: string): void {
    if (kind === 'development-start-process') { this.showSection('work'); this.work.openPanel('start'); this.processPickerRequest.update(value => value + 1); return; }
    this.pluginEpoch.update(value => value + 1); void this.refreshStatus();
  }
  readonly loading = computed(() => this.model().loading);
  readonly error = computed(() => this.model().error);
  readonly ready = computed(() => this.model().status?.state === 'Ready');
  readonly branch = computed(() => this.ready() ? this.model().status!.branch ?? 'Detached HEAD' : 'Worktree');
  readonly state = computed(() => {
    const status = this.model().status;
    if (status?.state !== 'Ready') return null;
    return { conflicts: status.hasConflicts,
      operation: status.operation, ahead: status.ahead, behind: status.behind };
  });

  constructor(private readonly api: TodoGraphApiServiceInterface, private readonly git: RepositoryGitApiServiceInterface,
    private readonly route: ActivatedRoute, private readonly router: Router, workApi: WorktreeWorkApi, plugins: PluginServiceInterface) {
    this.projectId = route.snapshot.paramMap.get('projectId') ?? '';
    this.pluginTabs = new WorktreePluginTabsViewModel(plugins, this.projectId, () => this.requestedSection());
    this.panels = new ProjectContributionsViewModel(plugins, () => this.projectId, 'worktree.panel');
    this.work = new WorktreeWorkViewModel(workApi, this.projectId, () => this.directory(), () => this.ready());
    this.query = route.queryParamMap.subscribe(params => {
      this.pluginTabs.visit(this.requestedSection());
      const section = WorktreePluginTabsViewModel.parse(params.get('tab'));
      const directory = params.get('directory') ?? '', comparison = params.get('changes') === 'staged' ? 'Staged' : 'Unstaged';
      if (section !== this.requestedSection() || directory !== this.directory()) this.navigationNotice.set(null);
      this.requestedSection.set(section); this.pluginTabs.visit(section);
      if (this.started && directory === this.directory() && comparison === this.comparison()) return;
      if (directory !== this.directory()) this.pluginEpoch.update(value => value + 1);
      this.revision++;
      this.model.update(model => ({ ...model, directory, comparison, status: null }));
      this.work.activate();
      if (this.started) void this.load();
    });
  }
  async load(): Promise<void> {
    this.started = true;
    const revision = ++this.revision;
    this.model.update(model => ({ ...model, loading: true, error: null, status: null }));
    try {
      if (!this.directory()) throw new Error('Выберите worktree в списке репозитория.');
      const [projects, status] = await Promise.all([this.api.listProjects(), this.git.status(this.projectId, this.directory(), null)]);
      if (this.disposed || revision !== this.revision) return;
      const project = projects.find(project => project.id === this.projectId) ?? null;
      this.model.update(model => ({ ...model, project, status, loading: false, error: status.state === 'Ready' ? null : status.message ?? 'Worktree недоступен.' }));
    } catch (error) {
      if (!this.disposed && revision === this.revision) this.model.update(model => ({ ...model, loading: false,
        error: error instanceof Error && !(error as { status?: number }).status ? error.message : apiErrorMessage(error, 'Не удалось открыть worktree. Проверьте каталог и принадлежность репозиторию.') }));
    }
  }
  async selectComparison(comparison: 'Staged' | 'Unstaged'): Promise<void> {
    await this.router.navigate([], { queryParams: { directory: this.directory(), changes: comparison === 'Staged' ? 'staged' : 'unstaged' }, queryParamsHandling: 'merge', preserveFragment: true, replaceUrl: true });
  }
  private async refreshStatus(): Promise<void> {
    const revision = this.revision;
    try {
      const status = await this.git.status(this.projectId, this.directory(), null);
      if (!this.disposed && revision === this.revision) this.model.update(model => ({ ...model, status,
        error: status.state === 'Ready' ? null : status.message ?? 'Worktree недоступен.' }));
    } catch (error) { if (!this.disposed && revision === this.revision) this.model.update(model => ({ ...model, error: apiErrorMessage(error, 'Не удалось перечитать Git-состояние.') })); }
  }
  dispose(): void { this.disposed = true; this.revision++; this.query.unsubscribe(); this.work.dispose(); }
}
