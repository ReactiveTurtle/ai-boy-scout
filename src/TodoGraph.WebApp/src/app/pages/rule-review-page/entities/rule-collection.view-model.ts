import { computed, signal } from '@angular/core';
import { ProcessModel } from '../../../shared/models/todo-graph.models';
import { apiErrorMessage } from '../../../shared/utils/api-error-message';
import { RuleCollectionApiInterface } from '../shared/services/rule-collection-api.service.interface';
import { RuleReviewApiInterface } from '../shared/services/rule-review-api.service.interface';
import { RuleCollectionModel, RuleCollectionRequest, RuleCollectionApproval, RuleApprovalEditor, ProjectStageRuleBinding, ProjectStageRuleVersion, RuleCollectionView } from './rule-collection.model';

export class RuleCollectionViewModel {
  private readonly model = signal<RuleCollectionModel>({ history: [], selectedId: null, detail: null, sources: [], error: null });
  private readonly definitions = signal<ProcessModel[]>([]);
  readonly history = computed(() => this.model().history); readonly detail = computed(() => this.model().detail);
  readonly sources = computed(() => this.model().sources); readonly error = computed(() => this.model().error);
  readonly processes = computed(() => this.definitions().map(p => ({ id: p.id, name: p.name })));
  readonly busy = signal(false); readonly sourcePaths = signal('AGENTS.md'); readonly processId = signal('');
  readonly modelId = signal(''); readonly variant = signal(''); readonly chatId = signal('');
  readonly canCancel = computed(() => ['Queued', 'CreatingChat', 'Collecting', 'NeedsReconciliation'].includes(this.detail()?.collection.status ?? ''));
  private pending: { signature: string; request: RuleCollectionRequest } | null = null;
  private pendingApproval: { signature: string; request: RuleCollectionApproval } | null = null;
  readonly binding = signal<ProjectStageRuleBinding | null>(null);
  readonly historicalVersion = signal<ProjectStageRuleVersion | null>(null);
  readonly displayedVersion = computed(() => this.historicalVersion() ?? this.binding()?.current ?? null);
  readonly editor = signal<RuleApprovalEditor | null>(null); readonly approvalNotice = signal('');
  readonly canApprove = computed(() => {
    const d = this.detail(), e = this.editor();
    return !this.busy() && !this.approvalNotice() && !!d && d.collection.status === 'Draft' && d.freshness === 'Current' && !!e &&
      e.key === `${d.collection.id}:${d.collection.revision}` && e.bindingRevision === this.binding()?.revision &&
      e.rules.every(r => ['accept', 'reject'].includes(r.choice) && !!r.reason.trim() && (r.choice === 'reject' || r.stages.some(s => s.selected) && r.stages.filter(s => s.selected).every(s => !!s.reason.trim()))) &&
      e.issues.every(i => !!i.resolution && !!i.reason.trim() && (i.resolution !== 'ResolvedBySelection' ||
        d.draft!.issues[i.issueIndex].ruleIds.some(id => e.rules.some(r => r.ruleId === id && r.choice === 'reject')))) &&
      (e.rules.some(r => r.choice === 'accept') ? !e.emptySetApproved : e.emptySetApproved);
  });
  private timer: ReturnType<typeof setInterval> | null = null; private disposed = false; private refreshing = false;
  readonly statusLabel = (status: string): string => ({ Queued: 'В очереди', CreatingChat: 'Создание чата', Collecting: 'Агент собирает правила',
    Draft: 'Черновик собран', PartialDraft: 'Частичный черновик', Failed: 'Сбор не завершён', NeedsReconciliation: 'Нужна сверка чата', Cancelled: 'Сбор отменён' } as Record<string, string>)[status] ?? status;
  readonly sourceStatusLabel = (status: string): string => ({ RulesExtracted: 'Предложены правила', NoRules: 'Агент не выделил правил', Blocked: 'Разбор заблокирован' } as Record<string, string>)[status] ?? status;
  readonly issueLabel = (kind: string): string => ({ Conflict: 'Противоречие', DuplicateCandidate: 'Возможное совпадение', Unclear: 'Неоднозначность' } as Record<string, string>)[kind] ?? kind;
  stageLabel(id: string): string { return this.detail()?.stages.find(stage => stage.id === id)?.title ?? id; }
  constructor(private readonly api: RuleCollectionApiInterface, private readonly review: RuleReviewApiInterface, private readonly projectId: string) {}
  async load(processes: ProcessModel[]): Promise<void> {
    this.definitions.set(processes); this.selectProcess(processes[0]?.id ?? '');
    await this.refresh();
    if (!this.disposed) this.timer = setInterval(() => { if (!this.busy()) void this.refresh(); }, 3000);
  }
  selectProcess(id: string): void { this.processId.set(id); const process = this.definitions().find(p => p.id === id); this.modelId.set(process?.openCodeModel ?? ''); this.variant.set(process?.openCodeVariant ?? ''); }
  setSourcePaths(value: string): void { this.sourcePaths.set(value); this.model.update(m => ({ ...m, sources: [] })); }
  private async act(action: () => Promise<void>): Promise<void> {
    if (this.busy()) return; this.busy.set(true); this.model.update(m => ({ ...m, error: null }));
    try { await action(); } catch (error) { if (!this.disposed) this.model.update(m => ({ ...m, error: apiErrorMessage(error, 'Действие сборщика не выполнено.') })); }
    finally { if (!this.disposed) this.busy.set(false); }
  }
  preview(): Promise<void> { return this.act(async () => {
    const paths = this.sourcePaths().split(/\r?\n/).map(path => path.trim()).filter(Boolean);
    const sources = await this.review.sources(this.projectId, paths, null); if (!this.disposed) this.model.update(m => ({ ...m, sources }));
  }); }
  start(): Promise<void> { return this.act(async () => {
    const process = this.definitions().find(p => p.id === this.processId());
    if (!process || !this.sources().length) throw new Error('Выберите процесс и прочитайте источники.');
    const data = { processId: process.id, expectedRevision: process.definitionRevision, sources: this.sources().map(({ path, sha256 }) => ({ path, sha256 })), model: this.modelId(), variant: this.variant().trim() || null };
    const signature = JSON.stringify(data);
    if (this.pending?.signature !== signature) this.pending = { signature, request: { requestId: crypto.randomUUID(), ...data } };
    const created = await this.api.request(this.projectId, this.pending.request); this.pending = null;
    this.editor.set(null); this.binding.set(null); this.historicalVersion.set(null); this.approvalNotice.set('');
    this.model.update(m => ({ ...m, selectedId: created.id, detail: null })); await this.refresh();
  }); }
  select(id: string): Promise<void> { return this.act(async () => { this.editor.set(null); this.binding.set(null); this.historicalVersion.set(null); this.approvalNotice.set(''); this.model.update(m => ({ ...m, selectedId: id, detail: null })); await this.refresh(); }); }
  private async refresh(): Promise<void> {
    if (this.refreshing || this.disposed) return; this.refreshing = true;
    try {
      const history = await this.api.list(this.projectId);
      if (this.disposed) return;
      const id = this.model().selectedId ?? history[0]?.id ?? null;
      this.model.update(m => ({ ...m, history, selectedId: id }));
      const detail = id ? await this.api.get(this.projectId, id) : null;
      const binding = detail ? await this.api.binding(this.projectId, detail.collection.processId) : null;
      if (!this.disposed && this.model().selectedId === id) {
        this.model.update(m => ({ ...m, detail })); this.binding.set(binding);
        if (detail && binding && this.editor()?.key !== `${detail.collection.id}:${detail.collection.revision}`) this.initializeEditor(detail, binding.revision);
      }
    } catch (error) { if (!this.disposed) this.model.update(m => ({ ...m, error: apiErrorMessage(error, 'Не удалось обновить сбор правил.') })); }
    finally { this.refreshing = false; }
  }
  cancel(): Promise<void> { return this.act(async () => { const d = this.detail(); if (!d) return; await this.api.cancel(this.projectId, d.collection.id, d.collection.revision); await this.refresh(); }); }
  reconcile(): Promise<void> { return this.act(async () => { const d = this.detail(); if (!d) return; await this.api.reconcile(this.projectId, d.collection.id, d.collection.revision, this.chatId()); await this.refresh(); }); }
  private initializeEditor(detail: RuleCollectionView, revision: number): void {
    this.editor.set(detail.draft ? { key: `${detail.collection.id}:${detail.collection.revision}`, bindingRevision: revision, emptySetApproved: false,
      rules: detail.draft.rules.map(rule => ({ ruleId: rule.id, choice: '', reason: '', stages: detail.stages.map(stage => ({ stageId: stage.id, title: stage.title,
        selected: rule.stages.some(s => s.stageId === stage.id), reason: rule.stages.find(s => s.stageId === stage.id)?.reason ?? '' })) })),
      issues: detail.draft.issues.map((_, issueIndex) => ({ issueIndex, resolution: '', reason: '' })) } : null);
  }
  ruleDecision(id: string): RuleApprovalEditor['rules'][number] | undefined { return this.editor()?.rules.find(r => r.ruleId === id); }
  setRule(id: string, field: 'choice' | 'reason', value: string): void { this.approvalNotice.set(''); this.editor.update(e => e && ({ ...e, rules: e.rules.map(r => r.ruleId === id ? { ...r, [field]: value } : r) })); }
  setStage(id: string, stageId: string, field: 'selected' | 'reason', value: boolean | string): void {
    this.approvalNotice.set('');
    this.editor.update(e => e && ({ ...e, rules: e.rules.map(r => r.ruleId === id ? { ...r, stages: r.stages.map(s => s.stageId === stageId ? { ...s, [field]: value } : s) } : r) }));
  }
  setIssue(index: number, field: 'resolution' | 'reason', value: string): void { this.approvalNotice.set(''); this.editor.update(e => e && ({ ...e, issues: e.issues.map(i => i.issueIndex === index ? { ...i, [field]: value } : i) })); }
  setEmpty(value: boolean): void { this.approvalNotice.set(''); this.editor.update(e => e && ({ ...e, emptySetApproved: value })); }
  rebaseDecisions(): void {
    // Explicit human action, never silently move a form to the revision another approver published.
    const binding = this.binding(); if (binding) this.editor.update(e => e && ({ ...e, bindingRevision: binding.revision }));
  }
  approve(): Promise<void> { if (!this.canApprove()) return Promise.resolve(); return this.act(async () => {
    const d = this.detail(), e = this.editor(); if (!d || !e) return;
    const data = { expectedCollectionRevision: d.collection.revision, expectedBindingRevision: e.bindingRevision, emptySetApproved: e.emptySetApproved,
      rules: e.rules.map(r => ({ ruleId: r.ruleId, accepted: r.choice === 'accept', reason: r.reason, stages: r.choice === 'accept' ? r.stages.filter(s => s.selected).map(({ stageId, reason }) => ({ stageId, reason })) : [] })),
      issues: e.issues.map(({ issueIndex, resolution, reason }) => ({ issueIndex, resolution, reason })) };
    const signature = JSON.stringify({ collectionId: d.collection.id, ...data });
    if (this.pendingApproval?.signature !== signature) this.pendingApproval = { signature, request: { requestId: crypto.randomUUID(), ...data } };
    const version = await this.api.approve(this.projectId, d.collection.id, this.pendingApproval.request); this.pendingApproval = null;
    this.editor.update(e => e && ({ ...e, bindingRevision: version.version.number }));
    this.approvalNotice.set(`Опубликована версия ${version.version.number}. Действующие запуски не изменены; проверки этапов ещё не запускались.`);
    await this.refresh();
  }); }
  showVersion(id: string): Promise<void> { return this.act(async () => { this.historicalVersion.set(await this.api.version(this.projectId, id)); }); }
  showCurrent(): void { this.historicalVersion.set(null); }
  versionStageLabel(version: ProjectStageRuleVersion, id: string): string { return version.ownStageRules.find(s => s.stageId === id)?.title ?? id; }
  dispose(): void { this.disposed = true; if (this.timer) clearInterval(this.timer); }
}
