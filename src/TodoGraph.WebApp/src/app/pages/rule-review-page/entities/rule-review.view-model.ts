import { computed, signal } from '@angular/core';
import { ActivatedRoute } from '@angular/router';
import { TodoGraphApiServiceInterface } from '../../../shared/services/todo-graph-api.service.interface';
import { apiErrorMessage } from '../../../shared/utils/api-error-message';
import { RuleReviewApiInterface } from '../shared/services/rule-review-api.service.interface';
import { DecisionKind, ReviewEvidence, ReviewFinding, ReviewGeneration, ReviewRule, RuleReport, RuleReviewModel, RuleSource, ReviewPolicy, TaskReview } from './rule-review.model';
import { RuleCollectionViewModel } from './rule-collection.view-model';
import { RuleCollectionApiInterface } from '../shared/services/rule-collection-api.service.interface';

export class RuleReviewViewModel {
  readonly navigation = signal<{ projectName: string | null; taskTitle: string | null }>({ projectName: null, taskTitle: null });
  private readonly model = signal<RuleReviewModel>({ project: null, task: null, processes: [], run: null, loading: true, error: null });
  readonly projectId: string; readonly taskId: string | null; private readonly sourceTaskId: string | null;
  readonly loading = computed(() => this.model().loading); readonly error = computed(() => this.model().error);
  readonly project = computed(() => this.model().project); readonly task = computed(() => this.model().task);
  readonly processes = computed(() => this.model().processes.map(p => ({ id: p.id, label: p.name })));
  readonly stageOptions = computed(() => this.taskId ? (this.model().run?.stages ?? []).map(s => ({ id: s.stageId, label: s.title })) :
    (this.model().processes.find(p => p.id === this.processId())?.blocks ?? []).flatMap(b => b.stages.map(s => ({ id: s.id, label: s.title }))));
  readonly busy = signal(false); readonly notice = signal<string | null>(null);
  readonly sourcePaths = signal('AGENTS.md'); readonly sources = signal<RuleSource[]>([]);
  readonly rules = signal<ReviewRule[]>([]); readonly approvedSources = signal(false); readonly emptyApproved = signal(false);
  readonly enabled = signal(false); readonly processId = signal(''); readonly entryStageId = signal('');
  readonly explicitBoundary = signal(true);
  readonly protectedStageIds = signal<string[]>([]);
  readonly completionOnlyConfirmed = signal(false);
  readonly boundaryLocked = computed(() => this.taskId ? this.task()?.explicitBoundary ?? false : this.project()?.policy?.explicitBoundary ?? false);
  readonly canSaveBoundary = computed(() => !this.explicitBoundary() || this.protectedStageIds().length > 0 || this.completionOnlyConfirmed());
  readonly boundaryStages = computed(() => {
    const options = this.stageOptions();
    return [...options, ...this.protectedStageIds().filter(id => !options.some(stage => stage.id === id)).map(id => ({ id, label: `Недоступный этап · ${id}` }))];
  });
  private readonly settingsKey = signal('');
  private readonly settingsRevision = signal(0);
  readonly taskSettingsChanged = computed(() => !!this.taskId && !!this.task()?.required && this.taskSettingsKey(this.task()!) !== this.settingsKey());
  readonly modelId = signal(''); readonly variant = signal(''); readonly inputPaths = signal('src');
  readonly reason = signal(''); readonly reworkRouteId = signal(''); readonly evidenceText = signal<string | null>(null);
  readonly reconciliationChatId = signal('');
  readonly collection: RuleCollectionViewModel;
  readonly progress = computed(() => { const task = this.task(); const g = task?.generations.find(g => g.id === task.currentGenerationId);
    return g ? `Получено результатов: ${g.reports.length} из ${new Set(g.attempts.map(a => a.ruleId)).size}` : 'Набор проверок ещё не сформирован'; });
  readonly outcomeLabel = (value: string): string => ({ NoViolation: 'Нарушений не найдено — заключение ИИ', Violation: 'Обнаружены нарушения', NotApplicable: 'Заявлена неприменимость', Blocked: 'Проверка заблокирована' } as Record<string, string>)[value] ?? value;
  readonly phaseLabel = (value: string): string => ({ Queued: 'В очереди', CreatingChat: 'Создание чата', Reviewing: 'Проверяется', Reported: 'Ответ сохранён', Blocked: 'Заблокировано', NeedsReconciliation: 'Требуется сверка чата', Superseded: 'Заменена новой попыткой' } as Record<string, string>)[value] ?? value;
  readonly decisionLabel = (value: string): string => ({ NotApplicableConfirmed: 'Неприменимость подтверждена человеком', FindingRejected: 'Находка отклонена человеком', RiskAccepted: 'Риск явно принят человеком', FixVerified: 'Исправление подтверждено человеком' } as Record<string, string>)[value] ?? value;
  private disposed = false; private timer: ReturnType<typeof setInterval> | null = null;
  constructor(private readonly api: RuleReviewApiInterface, private readonly todo: TodoGraphApiServiceInterface, route: ActivatedRoute, collections: RuleCollectionApiInterface) {
    this.projectId = route.snapshot.paramMap.get('projectId') ?? ''; this.taskId = route.snapshot.paramMap.get('taskId');
    this.sourceTaskId = this.taskId ?? route.snapshot.queryParamMap.get('taskId');
    this.collection = new RuleCollectionViewModel(collections, api, this.projectId);
  }
  async load(): Promise<void> {
    try {
      const [project, processes, task, run, projects, projectTask] = await Promise.all([this.api.project(this.projectId), this.todo.listProcesses(),
        this.taskId ? this.api.task(this.projectId, this.taskId) : null, this.taskId ? this.todo.getProcessRun(this.projectId, this.taskId) : null,
        this.todo.listProjects().catch(() => []), this.taskId ? this.todo.getTask(this.projectId, this.taskId).catch(() => null) : null]);
      if (this.disposed) return; this.model.set({ project, processes, task, run, loading: false, error: null });
      this.navigation.set({ projectName: projects.find(project => project.id === this.projectId)?.name ?? null, taskTitle: projectTask?.title ?? null });
      const p = project.policy;
      this.rules.set(project.ruleSet?.rules ?? []); this.emptyApproved.set(project.ruleSet?.emptySetApproved ?? false);
      this.sourcePaths.set(project.ruleSet?.sources.map(s => s.path).join('\n') || 'AGENTS.md');
      this.enabled.set(p?.enabled ?? false); this.processId.set(p?.processId ?? processes[0]?.id ?? ''); this.entryStageId.set(task?.required ? task.entryStageId ?? '' : p?.entryStageId ?? '');
      this.modelId.set(task?.required ? task.model ?? '' : p?.model ?? processes.find(p => p.id === this.processId())?.openCodeModel ?? '');
      this.variant.set(task?.required ? task.variant ?? '' : p?.variant ?? ''); this.inputPaths.set(task?.required ? task.inputPaths.join('\n') : p?.inputPaths.join('\n') ?? 'src');
      this.readBoundary(task?.required ? task : p ?? null);
      if (task?.required) { this.settingsKey.set(this.taskSettingsKey(task)); this.settingsRevision.set(task.revision); }
      if (this.taskId) this.timer = setInterval(() => { if (!this.busy()) void this.reloadTask(); }, 5000);
      else await this.collection.load(processes);
    } catch (error) { if (!this.disposed) this.model.update(m => ({ ...m, loading: false, error: apiErrorMessage(error, 'Не удалось загрузить правила ревью.') })); }
  }
  private async reloadTask(): Promise<void> {
    if (!this.taskId) return;
    try { const task = await this.api.task(this.projectId, this.taskId); if (!this.disposed) {
      if (this.taskSettingsKey(task) === this.settingsKey()) this.settingsRevision.set(task.revision);
      this.model.update(m => ({ ...m, task, error: null }));
    } }
    catch (error) { if (!this.disposed) this.model.update(m => ({ ...m, error: apiErrorMessage(error, 'Не удалось обновить состояние ревью.') })); }
  }
  private async act(action: () => Promise<void>): Promise<void> {
    if (this.busy()) return; this.busy.set(true); this.notice.set(null); this.model.update(m => ({ ...m, error: null }));
    try { await action(); } catch (error) { if (!this.disposed) this.model.update(m => ({ ...m, error: apiErrorMessage(error, 'Действие не выполнено.') })); }
    finally { if (!this.disposed) this.busy.set(false); }
  }
  setSourcePaths(value: string): void { this.sourcePaths.set(value); this.sources.set([]); this.approvedSources.set(false); }
  private lines(value: string): string[] { return value.split(/\r?\n/).map(x => x.trim()).filter(Boolean); }
  preview(): Promise<void> { return this.act(async () => { this.sources.set(await this.api.sources(this.projectId, this.lines(this.sourcePaths()), this.sourceTaskId)); this.approvedSources.set(false); }); }
  addRule(): void { this.rules.update(rules => [...rules, { id: '', instruction: '', sourcePath: this.sources()[0]?.path ?? 'AGENTS.md', sourceQuote: '', verificationKind: 'Source' }]); }
  removeRule(index: number): void { this.rules.update(rules => rules.filter((_, i) => i !== index)); this.approvedSources.set(false); }
  setRule(index: number, key: keyof ReviewRule, value: string): void { this.rules.update(rules => rules.map((rule, i) => i === index ? { ...rule, [key]: value } : rule)); this.approvedSources.set(false); }
  approve(): Promise<void> { return this.act(async () => {
    if (!this.approvedSources() || !this.sources().length) throw new Error('Сначала прочитайте источники и подтвердите состав правил.');
    const set = await this.api.approve(this.projectId, this.project()?.ruleSet?.version ?? 0, this.rules(), this.sources(), this.emptyApproved(), this.sourceTaskId);
    this.model.update(m => ({ ...m, project: { ruleSet: set, policy: m.project?.policy ?? null } })); this.approvedSources.set(false); this.notice.set(`Утверждена версия правил ${set.version}. Действующие задачи не изменены.`);
  }); }
  selectProcess(id: string): void {
    this.processId.set(id); this.entryStageId.set(''); this.explicitBoundary.set(true); this.protectedStageIds.set([]); this.completionOnlyConfirmed.set(false);
    const p = this.model().processes.find(p => p.id === id); this.modelId.set(p?.openCodeModel ?? ''); this.variant.set(p?.openCodeVariant ?? '');
  }
  setExplicitBoundary(value: boolean): void { if (!value && this.boundaryLocked()) return; this.explicitBoundary.set(value); this.completionOnlyConfirmed.set(false); }
  isProtected(id: string): boolean { return this.protectedStageIds().includes(id); }
  setProtected(id: string, value: boolean): void {
    this.protectedStageIds.update(ids => value ? [...new Set([...ids, id])].sort() : ids.filter(item => item !== id));
    this.completionOnlyConfirmed.set(false);
  }
  private readBoundary(scope: ReviewPolicy | TaskReview | null): void {
    this.explicitBoundary.set(scope?.explicitBoundary ?? !scope);
    this.protectedStageIds.set([...(scope?.protectedStageIds ?? [])]);
    this.completionOnlyConfirmed.set(!!scope?.explicitBoundary && !scope.protectedStageIds.length);
  }
  private taskSettingsKey(task: TaskReview): string {
    return JSON.stringify([task.runId, task.ruleSetId, task.entryStageId, task.model, task.variant, task.inputPaths,
      task.explicitBoundary, [...(task.protectedStageIds ?? [])].sort()]);
  }
  reloadSettings(): Promise<void> {
    if (!window.confirm('Перечитать настройки ревью и процесс этой задачи? Несохранённые правки настроек будут отброшены.')) return Promise.resolve();
    return this.act(async () => {
      const [task, run] = await Promise.all([this.api.task(this.projectId, this.taskId!), this.todo.getProcessRun(this.projectId, this.taskId!)]);
      this.model.update(m => ({ ...m, task, run })); this.entryStageId.set(task.entryStageId ?? '');
      this.modelId.set(task.model ?? ''); this.variant.set(task.variant ?? ''); this.inputPaths.set(task.inputPaths.join('\n'));
      this.readBoundary(task); this.settingsKey.set(this.taskSettingsKey(task)); this.settingsRevision.set(task.revision);
    });
  }
  savePolicy(): Promise<void> { return this.act(async () => {
    if (!this.canSaveBoundary()) return;
    const set = this.project()?.ruleSet; if (!set) throw new Error('Сначала утвердите правила.');
    await this.api.policy(this.projectId, { expectedRevision: this.project()?.policy?.revision ?? 0, enabled: this.enabled(), ruleSetId: set.id, processId: this.processId(), entryStageId: this.entryStageId(), model: this.modelId(), variant: this.variant().trim() || null, inputPaths: this.lines(this.inputPaths()), protectedStageIds: this.explicitBoundary() ? this.protectedStageIds() : null });
    const project = await this.api.project(this.projectId); this.model.update(m => ({ ...m, project })); this.readBoundary(project.policy); this.notice.set('Политика сохранена только для будущих новых задач.');
  }); }
  refresh(): Promise<void> { return this.act(async () => { await this.api.refresh(this.projectId, this.taskId!); await this.reloadTask(); }); }
  adopt(): Promise<void> { return this.act(async () => { const t = this.task(); const set = this.project()?.ruleSet; if (!t || !set) return;
    if (!this.canSaveBoundary() || this.taskSettingsChanged()) return;
    await this.api.adopt(this.projectId, this.taskId!, this.settingsRevision(), set.id, this.entryStageId(), this.lines(this.inputPaths()), this.modelId(), this.variant().trim() || null, this.explicitBoundary() ? this.protectedStageIds() : null);
    await this.reloadTask(); const latest = this.task()!; this.readBoundary(latest); this.settingsKey.set(this.taskSettingsKey(latest)); this.settingsRevision.set(latest.revision);
    this.notice.set('Подтверждены правила, привязка, входы и модель. Прежние находки сохранены.'); }); }
  decide(g: ReviewGeneration, r: RuleReport, f: ReviewFinding | null, kind: DecisionKind): Promise<void> { return this.act(async () => {
    if (!this.reason().trim()) throw new Error('Укажите основание решения.');
    await this.api.decide(this.projectId, this.taskId!, g.id, g.revision, { ruleId: r.ruleId, findingId: f?.id ?? null, kind, reason: this.reason() }); await this.reloadTask();
  }); }
  retry(g: ReviewGeneration, ruleId: string): Promise<void> { return this.act(async () => { await this.api.retry(this.projectId, this.taskId!, g.id, g.revision, ruleId); await this.reloadTask(); }); }
  reconcile(g: ReviewGeneration, attemptId: string): Promise<void> { return this.act(async () => { await this.api.reconcile(this.projectId, this.taskId!, attemptId, this.reconciliationChatId(), g.revision); await this.reloadTask(); }); }
  read(g: ReviewGeneration, evidence: ReviewEvidence): Promise<void> { return this.act(async () => { const m = await this.api.material(this.projectId, this.taskId!, g.id, evidence); this.evidenceText.set(`${m.path}\nSHA-256: ${m.sha256}\n\n${m.text}`); }); }
  requestFix(g: ReviewGeneration, r: RuleReport, f: ReviewFinding): Promise<void> { return this.act(async () => {
    const t = this.task(); if (!t?.runId || !t.stageExecutionId) throw new Error('Нет активного этапа задачи.');
    await this.api.requestFix(this.projectId, this.taskId!, { expectedRunId: t.runId, expectedExecutionId: t.stageExecutionId, generationId: g.id, expectedGenerationRevision: g.revision, ruleId: r.ruleId, findingId: f.id, transitionId: this.reworkRouteId(), comment: this.reason() });
    await this.reloadTask(); this.notice.set('Находка передана в цикл доработки с настоящим Comment ID.');
  }); }
  dispose(): void { this.disposed = true; if (this.timer) clearInterval(this.timer); this.collection.dispose(); }
}
