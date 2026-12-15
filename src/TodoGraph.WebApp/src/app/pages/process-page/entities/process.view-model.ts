import { computed, signal } from '@angular/core';
import { ProcessModel, ProcessStageModel, ProcessStageWorkflowModel } from '../../../shared/models/todo-graph.models';
import { TodoGraphApiServiceInterface } from '../../../shared/services/todo-graph-api.service.interface';
import { apiErrorMessage } from '../../../shared/utils/api-error-message';
import { emptyCreateProcessDraft, emptyProcessPageModel, ProcessPageModel, StageDraftModel } from './process.model';
import { buildProcessGraph, GraphPoint, GraphPositions } from './process-graph.view-model';
import { ProcessGraphLayoutServiceInterface } from '../shared/services/process-graph-layout.service.interface';
import { ProcessAuthoringViewModel } from './process-authoring.view-model';
import { emptyGraphEditor, GraphConnectionDraft, ProcessGraphEditorViewModel } from './process-graph-editor.model';
import { writeProcessSource } from './process-source';
import { ProcessGraphRoutingServiceInterface } from '../shared/services/process-graph-routing.service.interface';
import { withConditionalRoute, withoutConditionalRoute } from './conditional-routes';
import { StageRoutingAction, StageRoutingPanelViewModel } from './stage-routing.model';

export interface ProcessListItemViewModel {
  id: string;
  name: string;
  isBuiltInDefault: boolean;
  blocksSummary: string;
  ready: boolean;
}

export interface ProcessProfileViewModel {
  model: string | null;
  variant: string | null;
  prompt: string | null;
  ready: boolean;
}

export interface ProcessStageOptionViewModel {
  id: string;
  label: string;
}

export interface OpenCodeModelOptionViewModel {
  id: string;
  providerId: string;
  name: string;
}

export interface OpenCodeModelGroupViewModel {
  providerId: string;
  models: OpenCodeModelOptionViewModel[];
}

export interface OpenCodeVariantOptionViewModel {
  id: string;
  label: string;
}

export interface ProcessStageEditorViewModel {
  transitionTargets: ProcessStageOptionViewModel[];
  id: string;
  position: number;
  title: string;
  instructions: string;
  backwardLinkLabel: string | null;
  backwardTargets: ProcessStageOptionViewModel[];
  canMoveUp: boolean;
  canMoveDown: boolean;
  canDelete: boolean;
}

export interface ProcessBlockEditorViewModel {
  id: string;
  position: number;
  label: string;
  stages: ProcessStageEditorViewModel[];
  canMoveUp: boolean;
  canMoveDown: boolean;
  canDelete: boolean;
}

export interface ProcessEditorViewModel {
  revision: number;
  budgetLabel: string;
  id: string;
  name: string;
  isBuiltInDefault: boolean;
  profile: ProcessProfileViewModel;
  blocks: ProcessBlockEditorViewModel[];
}

export class ProcessViewModel {
  private loadRequest = 0;
  private versionRequest = 0;
  private readonly model = signal(emptyProcessPageModel());
  readonly processes = computed(() => this.model().processes.map((process) => this.toProcessListItem(process)));
  readonly modelCatalogError = computed(() => this.model().modelCatalogError);
  readonly selectedProcessId = computed(() => this.model().selectedProcessId);
  readonly selectedStageId = computed(() => this.model().selectedStageId);
  readonly stageFocusRequest = signal<{ id: string } | null>(null);
  readonly graphLayoutError = computed(() => this.graphRouting.error() || this.model().graphLayoutError);
  readonly routingPending = computed(() => this.graphRouting.pending());
  readonly graphLoadingError = computed(() => this.error() || this.graphRouting.error());
  readonly graphLoading = computed(() => {
    if (!this.selectedProcessModel()) return this.loading() || !!this.error();
    this.graph(); // Request the initial geometry even while the loader owns the view.
    return !this.graphRouting.isReady(this.selectedProcessId());
  });
  readonly graphExpanded = computed(() => this.model().graphExpanded &&
    (this.model().loading || this.model().error !== null || this.selectedProcessModel() !== null));
  readonly graphFocusRequest = signal<{ id: string } | null>(null);
  readonly graphProfile = computed(() => ({
    name: this.nameDraft(), model: this.modelDraft(), variant: this.variantDraft(), prompt: this.promptDraft(),
    groups: this.modelGroups(this.modelDraft()), variants: this.variantOptions(this.modelDraft(), this.variantDraft()), busy: this.saving(),
  }));
  readonly selectedEdgeId = computed(() => this.model().graphEditor.selectedEdgeId);
  readonly graphDetailsOpen = computed(() => this.model().graphDetailsOpen);
  readonly connectingSourceId = computed(() => this.model().graphEditor.connectingSourceId);
  readonly graphEditor = computed<ProcessGraphEditorViewModel | null>(() => {
    const editor = this.model().graphEditor;
    const process = this.selectedProcessModel();
    if (!editor.mode || !process) return null;
    const sourceId = editor.mode === 'connection' ? editor.connection.sourceId : editor.stageId;
    const block = process.blocks.find(block => block.stages.some(stage => stage.id === sourceId));
    const stages = [...(block?.stages ?? [])].sort((a, b) => a.position - b.position);
    const source = stages.find(stage => stage.id === sourceId);
    const draft = source ? this.stageDraft(sourceId) : null;
    return {
      routingOpen: editor.mode === 'stage' && this.model().routingEditorStageId === sourceId,
      routingPanel: editor.mode === 'stage' && draft ? this.stageRoutingPanel(sourceId) : null,
      mode: editor.mode, busy: this.saving(), error: editor.error, result: editor.result,
      stage: editor.mode === 'stage' && draft ? { id: sourceId, position: source!.position, ...draft } : null,
      stageSubtitle: source ? editor.mode === 'connection' ? `Из этапа «${draft?.title || source.title}»`
        : this.graph()?.nodes.find(node => node.id === sourceId)?.start ? 'Стартовый этап' : 'Редактирование этапа' : '',
      isStartStage: this.graph()?.nodes.some(node => node.id === sourceId && node.start) ?? false,
      connections: editor.mode === 'stage' ? (this.graph()?.edges ?? []).filter(edge => edge.sourceId === sourceId).map(edge => ({
        id: edge.id, label: edge.label, revision: edge.kind === 'revision',
        targetLabel: edge.targetId === 'process-finish' ? 'Завершить процесс' : this.stageDraft(edge.targetId).title,
      })) : [],
      models: this.modelGroups(draft?.modelOverride ?? ''),
      variants: this.variantOptions(draft?.modelOverride || process.openCodeModel, draft?.variantOverride ?? ''),
      targets: stages.map(stage => ({ id: stage.id, label: this.stageDraft(stage.id).title || stage.title })),
      backwardTargets: stages.filter(stage => stage.position < (source?.position ?? 0)).map(stage => ({ id: stage.id, label: stage.title })),
      stages: process.blocks.flatMap(block => block.stages.map(stage => ({ id: stage.id, label: stage.title }))),
      connection: editor.connection,
      canDeleteStage: stages.length > 1,
      canMoveStageUp: (source?.position ?? 0) > 0,
      canMoveStageDown: source !== undefined && source.position < stages.length - 1,
      canDeleteConnection: editor.connection.legacyRepeat || (draft?.workflow?.transitions.length ?? 0) > 1,
      conditionRequired: (draft?.workflow?.transitions.length ?? 0) > 1,
      missingConditions: draft?.workflow?.routing === 'OutgoingCount' && draft.workflow.transitions.length > 1
        ? draft.workflow.transitions.filter(route => !route.condition?.trim()).map(route => ({ id: `${sourceId}:${route.id}`,
          targetLabel: route.targetStageId ? this.stageDraft(route.targetStageId).title : 'Завершить процесс' })) : [],
    };
  });
  readonly graph = computed(() => {
    const process = this.graphDefinition();
    return process ? buildProcessGraph(process, this.model().stageDrafts, this.model().graphPositions,
      (nodes, edges) => this.graphRouting.route(nodes, edges, process.id),
      (edges, ids, layout) => this.graphRouting.spacing(edges, ids, layout), 'compact') : null;
  });
  readonly selectedProcess = computed(() => {
    const process = this.selectedProcessModel();
    return process ? this.toProcessEditor(process) : null;
  });
  readonly nameDraft = computed(() => this.model().nameDraft);
  readonly modelDraft = computed(() => this.model().modelDraft);
  readonly variantDraft = computed(() => this.model().variantDraft);
  readonly promptDraft = computed(() => this.model().promptDraft);
  readonly newBlockInstructions = computed(() => this.model().newBlockInstructions);
  readonly newStageTitle = (blockId: string): string => this.model().newStageTitles[blockId] ?? '';
  readonly newStageInstructions = (blockId: string): string => this.model().newStageInstructions[blockId] ?? '';
  readonly createDraft = computed(() => this.model().createDraft);
  readonly showCreateForm = computed(() => this.model().showCreateForm);
  readonly loading = computed(() => this.model().loading);
  readonly saving = computed(() => this.model().saving || this.model().deleting);
  readonly deleting = computed(() => this.model().deleting);
  readonly deletionError = computed(() => this.model().deletionError);
  readonly error = computed(() => this.model().error);
  readonly graphMessage = computed(() => this.model().graphMessage);
  readonly graphError = computed(() => this.model().graphError);
  readonly graphIssues = computed(() => this.model().graphIssues);
  readonly invalidStageIds = computed(() => this.graphIssues().map(issue => issue.stageId));
  readonly sourceDraft = computed(() => this.model().sourceDraft);
  readonly authoringError = computed(() => this.model().authoringError);
  readonly authoringResult = computed(() => this.model().authoringResult);
  readonly versionsLoading = computed(() => this.model().versionsLoading);
  readonly versionsError = computed(() => this.model().versionsError);
  readonly versions = computed(() => this.model().versions.map(version => ({
    ...version, dateLabel: new Date(version.createdAt).toLocaleString('ru-RU'),
    originLabel: version.origin === 'ai' ? 'ИИ' : version.origin === 'baseline' ? 'Исходная' : 'Редактор',
  })));
  readonly versionPreview = computed(() => this.model().versionPreview);
  readonly hasFormChanges = computed(() => {
    const process = this.savedProcessModel();
    if (!process) return false;
    return this.model().routeConversion !== null || writeProcessSource(this.graphDefinition()!) !== writeProcessSource(process);
  });
  readonly hasUnsavedGraphChanges = computed(() => {
    const process = this.savedProcessModel();
    return !!process && (this.hasFormChanges() || this.sourceDraft() !== (process.sourceText ?? ''));
  });
  readonly authoringState = computed<ProcessAuthoringViewModel>(() => ({
    processId: this.selectedProcessId(),
    sourceText: this.sourceDraft(), revision: this.selectedProcess()?.revision ?? 0,
    budgetLabel: this.selectedProcess()?.budgetLabel ?? '', saving: this.saving(), hasFormChanges: this.hasFormChanges(),
    profileLabel: `${this.selectedProcessModel()?.openCodeModel || 'Модель не настроена'} · ${this.selectedProcessModel()?.openCodeVariant || 'по умолчанию'}`,
    error: this.authoringError(), result: this.authoringResult(), versionsLoading: this.versionsLoading(),
    versionsError: this.versionsError(), versions: this.versions(),
    preview: this.versionPreview() ? { revision: this.versionPreview()!.version.revision, sourceText: this.versionPreview()!.sourceText } : null,
  }));

  constructor(private readonly api: TodoGraphApiServiceInterface, private readonly graphLayout: ProcessGraphLayoutServiceInterface,
    private readonly graphRouting: ProcessGraphRoutingServiceInterface) {}

  async retryGraph(): Promise<void> {
    if (this.graphRouting.error() && this.selectedProcessModel()) {
      try { await this.graphRouting.retry(); }
      catch { /* The routing port exposes the error to the graph loader. */ }
    } else await this.load();
  }

  async load(selectId?: string): Promise<void> {
    const request = ++this.loadRequest;
    this.update({ loading: true, error: null });
    void this.loadModelCatalog(request);
    try {
      const processes = await this.api.listProcesses();
      await this.graphRouting.initialize();
      if (request !== this.loadRequest) return;
      const selectedId = selectId ?? (processes.some((item) => item.id === this.model().selectedProcessId)
        ? this.model().selectedProcessId
        : processes[0]?.id ?? '');
      this.update({ processes, loading: false });
      if (selectedId) this.selectProcess(selectedId);
       else this.update({ selectedProcessId: '', nameDraft: '', modelDraft: '', variantDraft: '', promptDraft: '', stageDrafts: {} });
    } catch (error) {
      if (request === this.loadRequest) this.update({ loading: false, error: apiErrorMessage(error, 'Не удалось загрузить процессы.') });
    }
  }

  private async loadModelCatalog(request: number): Promise<void> {
    try {
      const openCodeModels = await this.api.listOpenCodeModels();
      if (request === this.loadRequest) this.update({ openCodeModels, modelCatalogError: null });
    } catch (error) {
      if (request === this.loadRequest) this.update({ modelCatalogError: apiErrorMessage(error, 'Не удалось получить список моделей OpenCode.') });
    }
  }

  selectProcess(processId: string): void {
    if (this.saving()) return;
    if (processId !== this.selectedProcessId() && this.hasUnsavedGraphChanges() &&
        !window.confirm('Переключить процесс и отбросить весь несохранённый черновик графа?')) return;
    const process = this.model().processes.find((item) => item.id === processId);
    if (!process) return;
    const stageDrafts: Record<string, StageDraftModel> = {};
    for (const block of process.blocks) {
      for (const stage of block.stages) {
        stageDrafts[stage.id] = {
          completionCriteria: stage.completionCriteria ?? '',
          workflow: stage.workflow ? structuredClone(stage.workflow) : null,
          title: stage.title,
          instructions: stage.instructions,
          beforeInstructions: stage.beforeInstructions ?? '',
          afterInstructions: stage.afterInstructions ?? '',
          modelOverride: stage.openCodeModelOverride ?? '',
          variantOverride: stage.openCodeVariantOverride ?? '',
          backwardTargetStageId: stage.backwardLink?.targetStageId ?? '',
          maxRepeats: stage.backwardLink?.maxRepeats ?? 1,
        };
      }
    }
    let graphPositions: GraphPositions = {};
    let graphLayoutError: string | null = null;
    try { graphPositions = this.graphLayout.load(process.id); }
    catch { graphLayoutError = 'Хранилище браузера недоступно: раскладка сохранится только до смены страницы.'; }
    // Saving/reloading a definition must not replace the layout currently on screen
    // with an older storage snapshot (or with automatic topology-dependent ranks).
    if (this.model().selectedProcessId === process.id)
      graphPositions = { ...graphPositions, ...this.model().graphPositions };
    const stageIds = new Set(Object.keys(stageDrafts));
    graphPositions = Object.fromEntries(Object.entries(graphPositions).filter(([id]) => stageIds.has(id) || id === 'process-finish'));
    this.update({
      graphDraft: null, graphMessage: null, graphError: null, graphIssues: [],
      routingEditorStageId: '', routeConversion: null,
      graphDetailsOpen: this.model().selectedProcessId === process.id && this.model().graphDetailsOpen,
      selectedProcessId: process.id,
      graphEditor: this.model().selectedProcessId === process.id ? this.model().graphEditor : emptyGraphEditor(),
      sourceDraft: process.sourceText ?? '', versions: [], versionPreview: null,
      authoringError: null, authoringResult: null,
      selectedStageId: this.model().selectedProcessId === process.id && stageIds.has(this.model().selectedStageId) ? this.model().selectedStageId : '',
      graphPositions,
      graphLayoutError,
      nameDraft: process.name,
      modelDraft: process.openCodeModel ?? '',
      variantDraft: process.openCodeVariant ?? '',
      promptDraft: process.openCodePrompt ?? '',
      stageDrafts,
      newBlockInstructions: '',
      newStageTitles: {},
      newStageInstructions: {},
      error: null,
      deletionError: null,
    });
    // Pin the first automatic layout too. Until explicitly arranging the graph,
    // only new nodes may receive automatic positions; editing edges routes lines,
    // not cards. Keep the full map so reload has the same baseline.
    const graph = this.graph();
    if (graph) {
      this.update({ graphPositions: Object.fromEntries(graph.nodes.map(node => [node.id, { x: node.x, y: node.y }])) });
      this.saveGraphLayout();
    }
    void this.loadVersions();
  }

  async deleteProcess(): Promise<void> {
    const process = this.selectedProcessModel();
    if (!process || process.isBuiltInDefault || this.saving()) return;
    if (!window.confirm(`Удалить процесс «${process.name}» из каталога?\n\nОн станет недоступен для новых запусков. Существующие задачи, запуски, история и чаты сохранятся. Вернуть процесс через интерфейс пока нельзя.`)) return;
    this.update({ deleting: true, deletionError: null });
    try {
      await this.api.deleteProcess(process.id);
      ++this.loadRequest;
      ++this.versionRequest;
      const processes = this.model().processes.filter(item => item.id !== process.id);
      this.update({ processes, deleting: false, selectedProcessId: '', selectedStageId: '', graphDraft: null,
        graphEditor: emptyGraphEditor(), graphPositions: {}, graphLayoutError: null,
        nameDraft: '', modelDraft: '', variantDraft: '', promptDraft: '', stageDrafts: {},
        sourceDraft: '', versions: [], versionsLoading: false, versionsError: null, versionPreview: null,
        authoringError: null, authoringResult: null, error: null });
      if (processes.length) this.selectProcess(processes[0].id);
    } catch (error) {
      this.update({ deleting: false, deletionError: apiErrorMessage(error, 'Не удалось удалить процесс. Попробуйте ещё раз.') });
    }
  }

  setSourceDraft(value: string): void { this.update({ sourceDraft: value, authoringResult: null }); }

  async loadVersions(): Promise<void> {
    const processId = this.selectedProcessId();
    const request = ++this.versionRequest;
    this.update({ versionsLoading: true, versionsError: null });
    try {
      const versions = await this.api.listProcessVersions(processId);
      if (this.selectedProcessId() === processId && request === this.versionRequest) this.update({ versions, versionsLoading: false });
    } catch (error) {
      if (this.selectedProcessId() === processId && request === this.versionRequest) this.update({ versionsLoading: false, versionsError: apiErrorMessage(error, 'Не удалось получить журнал версий.') });
    }
  }

  async previewVersion(revision: number): Promise<void> {
    const processId = this.selectedProcessId();
    try {
      const versionPreview = await this.api.getProcessVersion(processId, revision);
      if (this.selectedProcessId() === processId) this.update({ versionPreview, versionsError: null });
    } catch (error) { this.update({ versionsError: apiErrorMessage(error, 'Не удалось открыть версию.') }); }
  }

  closeVersionPreview(): void { this.update({ versionPreview: null }); }

  async restoreVersion(): Promise<void> {
    const preview = this.versionPreview();
    if (preview) await this.applySource(preview.sourceText, `Восстановлена версия ${preview.version.revision}`);
  }

  async saveSource(): Promise<void> { await this.saveGraphProcess(); }
  private async applySource(sourceText: string, summary: string): Promise<void> {
    const process = this.selectedProcessModel();
    if (!process || this.saving()) return;
    if (this.hasFormChanges()) {
      this.update({ authoringError: 'Сначала сохраните несохранённые настройки этапов и профиля или загрузите актуальную версию.' }); return;
    }
    if (!sourceText.trim() || !summary) {
      this.update({ authoringError: 'Заполните описание процесса и запрос на изменение.' }); return;
    }
    this.update({ saving: true, authoringError: null, authoringResult: null });
    try {
      const updated = await this.api.saveProcessText(process.id, process.definitionRevision, sourceText, summary);
      this.update({ processes: this.model().processes.map(item => item.id === updated.id ? updated : item), saving: false });
      this.selectProcess(updated.id);
      this.update({ authoringResult: updated.definitionRevision === process.definitionRevision
        ? 'Определение уже соответствует описанию; новая версия не требуется.'
        : `Версия ${updated.definitionRevision} применена: этапы и граф обновлены. Текущие запуски сохраняют свои снимки.` });
    } catch (error) {
      this.update({ saving: false, authoringError: apiErrorMessage(error, 'Не удалось изменить процесс.') });
    }
  }

  async reloadSource(): Promise<void> {
    if (this.saving()) return;
    if (this.hasUnsavedGraphChanges() && !window.confirm('Отбросить весь черновик и загрузить актуальную версию процесса?')) return;
    const processId = this.selectedProcessId();
    this.update({ saving: true });
    try {
      const latest = await this.api.getProcess(processId);
      if (latest && this.selectedProcessId() === processId) {
        this.update({ saving: false, processes: this.model().processes.map(item => item.id === latest.id ? latest : item) });
        this.selectProcess(latest.id);
      }
      else this.update({ saving: false });
    } catch (error) { this.update({ saving: false, authoringError: apiErrorMessage(error, 'Не удалось обновить описание.') }); }
  }

  selectStage(stageId: string): void {
    if (this.saving()) return;
    const editor = this.model().graphEditor;
    if (editor.connectingSourceId) {
      this.updateGraphConnection({ targetId: stageId === 'process-finish' ? '' : stageId });
      return;
    }
    if (stageId === 'process-finish') return;
    this.update({ selectedStageId: stageId, graphExpanded: true, graphDetailsOpen: true });
    this.patchGraphEditor({ mode: 'stage', stageId, selectedEdgeId: '', error: null, result: null });
  }

  showGraph(): void { this.update({ graphExpanded: true }); }
  showProcessSettings(): void { this.update({ graphExpanded: false }); }

  openGraphStage(): void {
    const process = this.selectedProcessModel();
    const id = this.selectedStageId() || process?.startStageId || process?.blocks[0]?.stages[0]?.id;
    if (!id || this.saving()) return;
    this.patchGraphEditor({ connectingSourceId: '' });
    this.selectStage(id);
    this.graphFocusRequest.set({ id });
  }

  openGraphProcess(): void {
    this.update({ graphExpanded: true, graphDetailsOpen: true });
    this.patchGraphEditor({ mode: 'process', selectedEdgeId: '', connectingSourceId: '', error: null, result: null });
  }

  async saveGraphProcess(): Promise<void> {
    await this.submitGraph(false);
  }

  async validateGraph(): Promise<void> { await this.submitGraph(true); }

  private async submitGraph(validateOnly: boolean): Promise<void> {
    const saved = this.savedProcessModel();
    const process = this.graphDefinition();
    if (!saved || !process || this.saving()) return;
    if (this.model().routeConversion) {
      const id = this.model().routeConversion!.stageId;
      this.update({ graphIssues: [{ stageId: id, message: 'Завершите или отмените перевод этапа на независимые условия.' }],
        graphError: 'Перевод этапа не завершён. Все его выходы должны быть настроены вместе; черновик сохранён.', graphMessage: null }); return;
    }
    const sourceEdited = this.sourceDraft() !== (saved.sourceText ?? '');
    if (sourceEdited && this.hasFormChanges()) {
      this.update({ graphError: 'Текст и полотно изменены одновременно. Сохраните одну версию описания: несохранённые правки не перезаписаны.' }); return;
    }
    const issues = sourceEdited ? [] : process.blocks.flatMap(block => block.stages.flatMap(stage => {
      const messages: string[] = [];
      if (!stage.title.trim()) messages.push('Укажите название этапа.');
      if (!stage.instructions.trim()) messages.push('Заполните инструкции этапа.');
      if (stage.workflow && !stage.workflow.routing && !stage.completionCriteria?.trim()) messages.push('Заполните условие завершения этапа.');
      if ((stage.workflow?.routing === 'Conditions' || stage.workflow?.routing === 'OutgoingCount' && stage.workflow.transitions.length > 1) &&
        stage.workflow.transitions.some(route => !route.condition?.trim())) messages.push('Заполните отдельное условие каждой связи.');
      if (stage.workflow?.routing !== 'OutgoingCount' && stage.workflow?.transitions.some(route => !route.label?.trim())) messages.push('Укажите название каждой связи.');
      return messages.map(message => ({ stageId: stage.id, message: `${stage.title || 'Этап без названия'}: ${message}` }));
    }));
    if (issues.length) {
      this.update({ graphIssues: issues, graphError: 'Граф содержит незаполненные элементы. Черновик не изменён.', graphMessage: null }); return;
    }
    this.update({ saving: true, graphError: null, graphMessage: null, graphIssues: [] });
    try {
      const source = sourceEdited ? this.sourceDraft() : writeProcessSource(process);
      if (validateOnly) {
        await this.api.validateProcessText(saved.id, saved.definitionRevision, source);
        this.update({ saving: false, graphMessage: 'Граф проверен. Ошибок нет; изменения ещё не сохранены.' });
      } else {
        const updated = await this.api.saveProcessText(saved.id, saved.definitionRevision, source, 'Граф: сохранён единый черновик процесса');
        const editor = this.model().graphEditor;
        this.update({ saving: false, processes: this.model().processes.map(item => item.id === updated.id ? updated : item) });
        this.selectProcess(updated.id);
        this.update({ graphMessage: updated.definitionRevision === saved.definitionRevision
          ? 'Граф уже сохранён; новая версия не требуется.' : `Граф сохранён · версия ${updated.definitionRevision}. Текущие запуски не изменены.` });
        const stageIds = new Set(updated.blocks.flatMap(block => block.stages).map(stage => stage.id));
        if (editor.mode === 'stage' && !stageIds.has(editor.stageId)) this.closeGraphEditor();
      }
    } catch (error) {
      this.update({ saving: false, graphError: apiErrorMessage(error, validateOnly ? 'Не удалось проверить граф. Черновик сохранён в редакторе.' : 'Не удалось сохранить граф.') });
    }
  }

  openSelectedStageSettings(): void {
    const id = this.model().graphEditor.stageId;
    this.showProcessSettings();
    this.closeGraphEditor();
    if (id) this.stageFocusRequest.set({ id });
  }

  openGraphDetails(): void { this.update({ graphDetailsOpen: true }); }

  routeEditorAction(action: StageRoutingAction): void {
    if (this.saving()) return;
    if (action.kind === 'begin' && this.model().graphEditor.mode === 'connection') this.selectStage(this.model().graphEditor.connection.sourceId);
    const stageId = this.model().graphEditor.stageId;
    if (action.kind === 'selection') {
      const process = this.graphMutationBase();
      const stage = process?.blocks.flatMap(block => block.stages).find(stage => stage.id === stageId);
      if (!stage?.workflow?.routing || !process) return;
      if (action.value === 'Manual' && stage.workflow.transitions.length > 32) {
        this.patchGraphEditor({ error: 'Ручной выбор через AInbox поддерживает до 32 связей. Связи не удалены и режим не изменён.' }); return;
      }
      if (action.value === 'Manual') stage.workflow.selection = 'Manual';
      else delete stage.workflow.selection;
      this.applyGraphMutation(process); return;
    }
    if (action.kind === 'select') { this.selectGraphEdge(action.edgeId); return; }
    if (action.kind === 'toggle') {
      this.update({ routingEditorStageId: this.model().routingEditorStageId === stageId ? '' : stageId, graphDetailsOpen: true });
      this.graphFocusRequest.set({ id: stageId }); return;
    }
    if (action.kind === 'add') { this.beginGraphConnection(stageId); return; }
    if (action.kind === 'cancel') { this.update({ routeConversion: null, graphError: null, graphIssues: [] }); return; }
    if (action.kind === 'route' || action.kind === 'confirm') {
      const current = this.model().routeConversion;
      if (!current || current.stageId !== stageId) return;
      this.update({ routeConversion: action.kind === 'confirm' ? { ...current, replaceApprovalConfirmed: action.value }
        : { ...current, routes: current.routes.map(route => route.id === action.id ? { ...route, ...action.patch } : route) } });
      return;
    }
    const process = this.graphMutationBase();
    if (!process) return;
    const seed = this.stageRoutingSeed(stageId, process);
    if (!seed || seed.stage.workflow?.routing === 'OutgoingCount') return;
    if (action.kind === 'begin') {
      if (seed.blockedReason) { this.patchGraphEditor({ error: seed.blockedReason }); return; }
      const existing = this.model().routeConversion;
      if (existing && existing.stageId !== stageId) {
        this.patchGraphEditor({ error: 'Сначала завершите или отмените перевод другого этапа. Его поля сохранены.' }); return;
      }
      if (!existing) this.update({ routeConversion: { stageId, baseKey: seed.baseKey, replaceApprovalConfirmed: false,
        routes: seed.routes.map(route => ({ id: route.id, label: route.label ?? '', targetStageId: route.targetStageId,
          condition: seed.stage.workflow?.routing === 'Conditions' && seed.routes.length > 1 ? route.condition ?? '' : '',
          approval: seed.stage.workflow?.routing === 'Conditions' ? route.requiresApproval ? 'required' as const : 'none' as const : '' as const })) } });
      this.update({ routingEditorStageId: stageId, graphDetailsOpen: true, graphError: null, graphIssues: [] });
      this.graphFocusRequest.set({ id: stageId }); return;
    }
    if (action.kind === 'apply') {
      const conversion = this.model().routeConversion;
      const panel = this.stageRoutingPanel(stageId);
      if (!conversion || conversion.stageId !== stageId || !panel?.canApply) {
        this.patchGraphEditor({ error: panel?.error ?? 'Заполните условия и выберите одобрение каждого выхода.' }); return;
      }
      let workflow: ProcessStageWorkflowModel = { routing: 'OutgoingCount',
        ...(seed.stage.workflow?.selection ? { selection: seed.stage.workflow.selection } : {}),
        fields: structuredClone(seed.stage.workflow?.fields ?? []),
        actions: structuredClone(seed.stage.workflow?.actions.filter(item => !item.isApproval || seed.stage.workflow?.routing === 'Conditions') ?? []),
        transitions: conversion.routes.map(route => ({ id: route.id, targetStageId: route.targetStageId,
          ...(conversion.routes.length > 1 ? { condition: route.condition } : {}), requiresApproval: route.approval === 'required' })) };
      for (const route of conversion.routes) workflow = withConditionalRoute(workflow, route.id, { requiresApproval: route.approval === 'required' });
      seed.stage.workflow = workflow;
      this.update({ routeConversion: null, graphIssues: [], graphError: null });
      this.applyGraphMutation(process);
      this.update({ graphMessage: 'Этап переведён в черновике. Проверьте граф и сохраните все изменения общей кнопкой.' });
    }
  }

  private stageRoutingSeed(stageId: string, process: ProcessModel) {
    const block = process.blocks.find(block => block.stages.some(stage => stage.id === stageId));
    const stage = block?.stages.find(stage => stage.id === stageId);
    if (!stage || !block) return null;
    const stages = process.blocks.flatMap(block => [...block.stages].sort((a, b) => a.position - b.position));
    const next = stages[stages.findIndex(stage => stage.id === stageId) + 1];
    const routes: ProcessStageWorkflowModel['transitions'] = stage.workflow?.transitions ?? [{ id: 'next', label: next ? 'Далее' : 'Завершить', targetStageId: next?.id ?? null }];
    const blockedReason = stage.backwardLink ? 'Сначала явно удалите ограниченный повтор: его лимит нельзя автоматически превратить в условие связи.'
      : !stage.workflow && next && !block.stages.some(stage => stage.id === next.id)
        ? 'Этот последовательный выход ведёт в другой блок. Условные связи пока соединяют только этапы одного блока; порядок блоков не изменён.' : null;
    return { stage, routes, blockedReason, baseKey: JSON.stringify([stage.workflow, stage.backwardLink, stage.workflow ? null : next?.id ?? null]) };
  }

  private stageRoutingPanel(stageId: string): StageRoutingPanelViewModel | null {
    const process = this.graphDefinition();
    if (!process) return null;
    const seed = this.stageRoutingSeed(stageId, process);
    if (!seed) return null;
    const conversion = this.model().routeConversion?.stageId === stageId ? this.model().routeConversion : null;
    const countBased = seed.stage.workflow?.routing === 'OutgoingCount';
    const conditional = seed.stage.workflow?.routing === 'Conditions';
    const legacyApprovalLabels = conditional || countBased ? [] : seed.stage.workflow?.actions.filter(action => action.isApproval).map(action => action.label) ?? [];
    const replacesApproval = !conditional && !countBased && (seed.stage.workflow?.requiresApproval === true || legacyApprovalLabels.length > 0);
    let error: string | null = null;
    if (conversion) {
      if (seed.baseKey !== conversion.baseKey) error = 'Выходы или действия этапа изменились во время настройки. Отмените перевод и начните его заново; введённые поля пока сохранены.';
      else if (conversion.routes.length > 1 && conversion.routes.some(route => !route.condition.trim())) error = 'Заполните отдельное условие каждого выхода.';
      else if (conversion.routes.some(route => route.approval === '')) error = 'Явно выберите, требуется ли одобрение каждого выхода.';
      else if (!conversion.replaceApprovalConfirmed) error = 'Подтвердите явную замену прежних правил выхода этого этапа.';
      const actionCount = (seed.stage.workflow?.actions.filter(action => !action.isApproval).length ?? 0) + conversion.routes.filter(route => route.approval === 'required').length;
      if (!error && actionCount > 16) error = 'У этапа допускается не более 16 кнопок. Уточните выбранные одобрения или прежние действия.';
      if (!error && (seed.stage.workflow?.fields.length ?? 0) > 0 && actionCount === 0) error = 'Существующие поля ответа требуют кнопки. Сохраните хотя бы одно одобрение или сначала добавьте обычную кнопку в действия этапа.';
    }
    const routes = conversion?.routes ?? seed.routes.map(route => ({ ...route, condition: route.condition ?? '',
      approval: route.requiresApproval ? 'required' as const : 'none' as const }));
    return { conditional, countBased, selection: seed.stage.workflow?.selection ?? '', blockedReason: seed.blockedReason, commonCriterion: seed.stage.completionCriteria ?? '',
      previousConditions: seed.routes.flatMap(route => route.condition ? [route.condition] : []), legacyApprovalLabels,
      replacesApproval, converting: !!conversion, routes: routes.map(route => ({ id: route.id, edgeId: `${stageId}:${route.id}`, label: route.label ?? '',
        targetLabel: route.targetStageId ? process.blocks.flatMap(block => block.stages).find(stage => stage.id === route.targetStageId)?.title ?? 'Этап недоступен' : 'Завершить процесс',
        condition: route.condition, approval: route.approval, requiresApproval: route.approval === 'required' })),
      replacementConfirmed: conversion?.replaceApprovalConfirmed ?? false, canApply: !!conversion && !error && !seed.blockedReason, error };
  }

  closeGraphEditor(): void {
    this.update({ graphDetailsOpen: false });
    this.patchGraphEditor({ mode: null, selectedEdgeId: '', connectingSourceId: '', error: null });
  }

  openGraphStageCreation(): void {
    const process = this.graphMutationBase();
    if (!process || this.saving()) return;
    const block = process.blocks.find(block => block.stages.some(stage => stage.id === this.selectedStageId())) ?? process.blocks[0];
    const id = crypto.randomUUID();
    block.stages.push({ id, position: block.stages.length, title: 'Новый этап', instructions: '', completionCriteria: null,
      role: 'Standard', workflow: { routing: 'OutgoingCount', fields: [], actions: [], transitions: [{ id: 'next', targetStageId: null, requiresApproval: false }] },
      beforeInstructions: null, afterInstructions: null, backwardLink: null, openCodeModelOverride: null, openCodeVariantOverride: null, rules: [] });
    this.applyGraphMutation(process);
    this.selectStage(id);
    this.graphFocusRequest.set({ id });
  }

  openGraphConnection(): void {
    const sourceId = this.selectedStageId() || this.selectedProcessModel()?.blocks[0]?.stages[0]?.id;
    if (sourceId) this.beginGraphConnection(sourceId);
  }

  beginGraphConnection(sourceId: string): void {
    if (this.saving()) return;
    const process = this.graphDefinition();
    const block = process?.blocks.find(block => block.stages.some(stage => stage.id === sourceId));
    const stage = block?.stages.find(stage => stage.id === sourceId);
    if (!stage) return;
    if (stage.workflow?.routing !== 'OutgoingCount') {
      this.selectStage(sourceId);
      this.routeEditorAction({ kind: 'begin' });
      return;
    }
    if (stage.backwardLink) {
      this.update({ graphError: 'Перед настройкой условных переходов удалите ограниченный повтор исходного этапа.' }); return;
    }
    const ordered = process!.blocks.flatMap(block => [...block.stages].sort((a, b) => a.position - b.position));
    const next = ordered[ordered.findIndex(stage => stage.id === sourceId) + 1];
    if (!stage.workflow && next && !block!.stages.some(stage => stage.id === next.id)) {
      this.update({ graphError: 'Переход между блоками задаётся их порядком. Для ветвления используйте этапы одного блока.' }); return;
    }
    this.update({ graphDetailsOpen: true });
    this.patchGraphEditor({ mode: 'connection', selectedEdgeId: '', connectingSourceId: sourceId, error: null, result: null,
      connection: { sourceId, targetId: '', routeKey: '', label: 'Новый переход', requiresCompletion: true,
        criteria: this.stageDraft(sourceId).completionCriteria || 'Инструкции этапа выполнены.', maxRepeats: 1, isNew: true, legacyRepeat: false,
        conditional: false, countBased: true, condition: '', requiresApproval: false, beforeTargetInstructions: '', afterSourceInstructions: '' } });
    this.saveGraphConnection();
    this.patchGraphEditor({ connectingSourceId: sourceId });
  }

  updateGraphConnection(patch: Partial<GraphConnectionDraft>): void {
    if (this.saving()) return;
    const current = this.model().graphEditor.connection;
    if (patch.targetId === '' && current.beforeTargetInstructions?.trim()) {
      this.patchGraphEditor({ error: 'Сначала явно очистите инструкции перед целевым этапом: у завершения процесса нет целевого этапа.' }); return;
    }
    if (patch.sourceId && patch.sourceId !== this.model().graphEditor.connection.sourceId) {
      this.beginGraphConnection(patch.sourceId); return;
    }
    this.patchGraphEditor({ connection: { ...this.model().graphEditor.connection, ...patch }, connectingSourceId: '' });
    this.saveGraphConnection();
  }

  selectGraphEdge(edgeId: string): void {
    const edge = this.graph()?.edges.find(edge => edge.id === edgeId);
    const stage = this.selectedProcessModel()?.blocks.flatMap(block => block.stages).find(stage => stage.id === edge?.sourceId);
    if (!edge || !stage || this.saving()) return;
    const draft = this.stageDraft(stage.id);
    const route = draft.workflow?.transitions.find(route => route.id === edge.routeKey);
    this.update({ selectedStageId: stage.id, graphDetailsOpen: true });
    this.patchGraphEditor({ mode: 'connection', selectedEdgeId: edgeId, connectingSourceId: '', error: null, result: null,
      connection: { sourceId: stage.id, targetId: edge.targetId === 'process-finish' ? '' : edge.targetId, routeKey: edge.routeKey,
        beforeTargetInstructions: route?.beforeTargetInstructions ?? '', afterSourceInstructions: route?.afterSourceInstructions ?? '',
        label: route?.label ?? edge.label, requiresCompletion: route?.requiresCompletion ?? edge.routeKey !== 'repeat',
        criteria: draft.workflow?.routing === 'Conditions' ? route?.condition ?? '' : draft.completionCriteria || 'Инструкции этапа выполнены.', maxRepeats: draft.maxRepeats,
        conditional: draft.workflow?.routing === 'Conditions', countBased: draft.workflow?.routing === 'OutgoingCount', requiresApproval: route?.requiresApproval ?? false,
        condition: route?.condition ?? '',
        isNew: false, legacyRepeat: !draft.workflow && edge.routeKey === 'repeat' } });
  }

  async setGraphStartStage(): Promise<void> {
    const process = this.graphMutationBase();
    const id = this.model().graphEditor.stageId;
    const stage = process?.blocks.flatMap(block => block.stages).find(stage => stage.id === id);
    if (!process || !stage || this.graphEditor()?.isStartStage) return;
    process.startStageId = id;
    await this.applyGraphMutation(process);
  }

  async moveGraphStage(direction: -1 | 1): Promise<void> {
    const process = this.graphMutationBase();
    const id = this.model().graphEditor.stageId;
    const block = process?.blocks.find(block => block.stages.some(stage => stage.id === id));
    if (!process || !block) return;
    const ordered = [...block.stages].sort((a, b) => a.position - b.position);
    const index = ordered.findIndex(stage => stage.id === id);
    const target = index + direction;
    if (index < 0 || target < 0 || target >= ordered.length) return;
    this.applyStageDraft(ordered[index]);
    [ordered[index], ordered[target]] = [ordered[target], ordered[index]];
    block.stages = ordered.map((stage, position) => ({ ...stage, position }));
    if (await this.applyGraphMutation(process)) this.graphFocusRequest.set({ id });
  }

  async deleteGraphStage(): Promise<void> {
    const process = this.graphMutationBase();
    const id = this.model().graphEditor.stageId;
    const block = process?.blocks.find(block => block.stages.some(stage => stage.id === id));
    if (!process || !block || block.stages.length <= 1) return;
    if (process.startStageId === id) {
      this.patchGraphEditor({ error: 'Сначала выберите другой стартовый этап, затем удалите этот.' }); return;
    }
    if (process.blocks.flatMap(block => block.stages).some(stage => stage.id !== id &&
        (stage.backwardLink?.targetStageId === id || stage.workflow?.transitions.some(route => route.targetStageId === id)))) {
      this.patchGraphEditor({ error: 'Сначала перенаправьте или удалите входящие условные связи этого этапа.' }); return;
    }
    block.stages = block.stages.filter(stage => stage.id !== id).map((stage, position) => ({ ...stage, position }));
    if (await this.applyGraphMutation(process)) this.closeGraphEditor();
  }

  saveGraphConnection(): void {
    const process = this.graphMutationBase();
    const draft = this.model().graphEditor.connection;
    const block = process?.blocks.find(block => block.stages.some(stage => stage.id === draft.sourceId));
    const stage = block?.stages.find(stage => stage.id === draft.sourceId);
    if (!process || !stage || !block) return;
    this.applyStageDraft(stage);
    if (draft.legacyRepeat) {
      stage.backwardLink = { targetStageId: draft.targetId, maxRepeats: draft.maxRepeats };
    } else {
      if (stage.backwardLink) { this.patchGraphEditor({ error: 'Перед настройкой условных переходов удалите ограниченный повтор исходного этапа.' }); return; }
      let workflow = stage.workflow ? structuredClone(stage.workflow) : null;
      if (!workflow) {
        const ordered = process.blocks.flatMap(block => [...block.stages].sort((a, b) => a.position - b.position));
        const next = ordered[ordered.findIndex(item => item.id === stage.id) + 1];
        if (draft.isNew && next && !block.stages.some(item => item.id === next.id)) {
          this.patchGraphEditor({ error: 'Переход между блоками задаётся их порядком. Для ветвления используйте этапы одного блока.' }); return;
        }
        workflow = { requiresApproval: false, fields: [], actions: [], transitions: draft.isNew
          ? [{ id: 'next', label: next ? 'Далее' : 'Завершить', targetStageId: next?.id ?? null, requiresCompletion: true }] : [] };
      }
      let routeKey = draft.routeKey;
      if (draft.isNew) {
        let suffix = 1;
        while (workflow.transitions.some(route => route.id === `route_${suffix}`)) suffix++;
        routeKey = `route_${suffix}`;
      }
      const route = workflow.routing === 'OutgoingCount'
        ? { id: routeKey || 'next', targetStageId: draft.targetId || null, requiresApproval: draft.requiresApproval ?? false,
          ...(workflow.transitions.length > 1 || draft.isNew ? { condition: draft.condition ?? '' } : {}),
          beforeTargetInstructions: draft.beforeTargetInstructions?.trim() ? draft.beforeTargetInstructions : undefined,
          afterSourceInstructions: draft.afterSourceInstructions?.trim() ? draft.afterSourceInstructions : undefined }
        : workflow.routing === 'Conditions'
        ? { id: routeKey || 'next', label: draft.label.trim(), targetStageId: draft.targetId || null, condition: draft.condition ?? '', requiresApproval: draft.requiresApproval ?? false }
        : { id: routeKey || 'next', label: draft.label.trim(), targetStageId: draft.targetId || null, requiresCompletion: draft.requiresCompletion };
      const previousRoute = workflow.transitions.find(item => item.id === route.id);
      workflow.transitions = draft.isNew || !workflow.transitions.length ? [...workflow.transitions, route]
        : workflow.transitions.map(item => item.id === draft.routeKey ? route : item);
      if (workflow.routing === 'Conditions' || workflow.routing === 'OutgoingCount') {
        // Reconcile route-specific actions without changing another route, its
        // custom labels, the Stage criterion, or non-approval form actions.
        workflow = withConditionalRoute({ ...workflow, transitions: workflow.transitions.map(item => item.id === route.id ? previousRoute ?? item : item) }, route.id, route);
      } else stage.completionCriteria = draft.criteria.trim();
      stage.workflow = workflow;
      if (this.applyGraphMutation(process)) {
        this.patchGraphEditor({ selectedEdgeId: `${stage.id}:${route.id}`, connection: { ...draft, routeKey: route.id, isNew: false } });
      }
      return;
    }
    this.applyGraphMutation(process);
  }

  async deleteGraphConnection(): Promise<void> {
    const process = this.graphMutationBase();
    const draft = this.model().graphEditor.connection;
    const stage = process?.blocks.flatMap(block => block.stages).find(stage => stage.id === draft.sourceId);
    if (!process || !stage || draft.isNew || !this.selectedEdgeId()) return;
    this.applyStageDraft(stage);
    if (!draft.legacyRepeat && (!stage.workflow || stage.workflow.transitions.length <= 1)) {
      this.patchGraphEditor({ error: 'У этапа должен оставаться хотя бы один переход.' }); return;
    }
    const edge = this.graph()?.edges.find(edge => edge.id === this.selectedEdgeId());
    const becomesSingle = stage.workflow?.routing === 'OutgoingCount' && stage.workflow.transitions.length === 2;
    if (!window.confirm(`Удалить связь «${edge?.label ?? draft.label}» из черновика?\n\n${becomesSingle ? 'Оставшаяся связь станет безусловной, её условие будет удалено. Инструкции и одобрение сохранятся.\n\n' : ''}Для применения нажмите «Сохранить граф». Текущие запуски не изменятся.`)) return;
    if (draft.legacyRepeat) stage.backwardLink = null;
    else if (stage.workflow && stage.workflow.transitions.length > 1) {
      if (stage.workflow.routing === 'Conditions' || stage.workflow.routing === 'OutgoingCount') stage.workflow = withoutConditionalRoute(stage.workflow, draft.routeKey);
      else stage.workflow.transitions = stage.workflow.transitions.filter(route => route.id !== draft.routeKey);
      if (becomesSingle) {
        const remaining = stage.workflow.transitions[0];
        stage.workflow = withConditionalRoute(stage.workflow, remaining.id, { condition: undefined });
      }
    }
    else { this.patchGraphEditor({ error: 'У этапа должен оставаться хотя бы один переход.' }); return; }
    if (await this.applyGraphMutation(process)) this.closeGraphEditor();
  }

  private graphMutationBase(): ProcessModel | null {
    if (this.saving()) return null;
    const process = this.selectedProcessModel();
    if (!process) return null;
    if (this.sourceDraft() !== process.sourceText) {
      this.patchGraphEditor({ error: 'В текстовом описании есть несохранённые изменения. Примените их в настройках процесса перед изменением графа.' }); return null;
    }
    return this.graphDefinition();
  }

  private applyStageDraft(stage: ProcessStageModel): void {
    const draft = this.stageDraft(stage.id);
    Object.assign(stage, { title: draft.title.trim(), instructions: draft.instructions.trim(), completionCriteria: draft.completionCriteria.trim() || null,
      beforeInstructions: draft.beforeInstructions.trim() ? draft.beforeInstructions : null,
      afterInstructions: draft.afterInstructions.trim() ? draft.afterInstructions : null,
      openCodeModelOverride: draft.modelOverride.trim() || null, openCodeVariantOverride: draft.variantOverride.trim() || null,
      workflow: structuredClone(draft.workflow), backwardLink: draft.workflow || !draft.backwardTargetStageId ? null
        : { targetStageId: draft.backwardTargetStageId, maxRepeats: draft.maxRepeats } });
  }

  private applyGraphMutation(process: ProcessModel): boolean {
    const pending = this.model().routeConversion;
    if (pending && !process.blocks.some(block => block.stages.some(stage => stage.id === pending.stageId))) {
      this.patchGraphEditor({ error: 'Сначала завершите или отмените перевод удаляемого этапа. Его условия сохранены в карточке.' }); return false;
    }
    const positions = Object.fromEntries((this.graph()?.nodes ?? []).map(node => [node.id, { x: node.x, y: node.y }]));
    const stageDrafts = Object.fromEntries(process.blocks.flatMap(block => block.stages.map(stage => [stage.id, {
      title: stage.title, instructions: stage.instructions, completionCriteria: stage.completionCriteria ?? '',
      beforeInstructions: stage.beforeInstructions ?? '', afterInstructions: stage.afterInstructions ?? '',
      modelOverride: stage.openCodeModelOverride ?? '', variantOverride: stage.openCodeVariantOverride ?? '',
      workflow: stage.workflow ? structuredClone(stage.workflow) : null,
      backwardTargetStageId: stage.backwardLink?.targetStageId ?? '', maxRepeats: stage.backwardLink?.maxRepeats ?? 1,
    }])));
    this.update({ graphDraft: process, stageDrafts, graphPositions: positions });
    const graph = this.graph();
    if (graph) this.update({ graphPositions: Object.fromEntries(graph.nodes.map(node => [node.id, { x: node.x, y: node.y }])) });
    this.saveGraphLayout();
    this.patchGraphEditor({ error: null, result: null });
    return true;
  }

  private graphDefinition(): ProcessModel | null {
    const selected = this.selectedProcessModel();
    if (!selected) return null;
    const process = structuredClone(selected);
    process.name = this.nameDraft().trim();
    process.openCodeModel = this.modelDraft().trim() || null;
    process.openCodeVariant = this.variantDraft().trim() || null;
    process.openCodePrompt = this.promptDraft().trim() || null;
    for (const block of process.blocks) for (const stage of block.stages) this.applyStageDraft(stage);
    return process;
  }

  private patchGraphEditor(patch: Partial<ProcessPageModel['graphEditor']>): void {
    if (patch.error) this.update({ graphError: patch.error, graphMessage: null });
    this.update({ graphEditor: { ...this.model().graphEditor, ...patch } });
  }

  moveGraphNode(change: { id: string; point: GraphPoint }): void {
    const positions = Object.fromEntries((this.graph()?.nodes ?? []).map(node => [node.id, { x: node.x, y: node.y }]));
    this.update({ graphPositions: { ...positions, [change.id]: change.point } });
  }

  saveGraphLayout(): void {
    try {
      this.graphLayout.save(this.model().selectedProcessId, this.model().graphPositions);
      this.update({ graphLayoutError: null });
    } catch {
      this.update({ graphLayoutError: 'Не удалось сохранить раскладку в браузере. Текущее расположение узлов остаётся на экране.' });
    }
  }

  resetGraphLayout(): void {
    this.arrangeGraph('horizontal');
  }

  compactGraphLayout(): void { this.arrangeGraph('compact'); }

  private arrangeGraph(layout: 'compact' | 'horizontal'): void {
    const process = this.selectedProcessModel();
    if (!process) return;
    const arranged = buildProcessGraph(process, this.model().stageDrafts, {}, (nodes, edges) => this.graphRouting.route(nodes, edges, process.id),
      (edges, ids, mode) => this.graphRouting.spacing(edges, ids, mode), layout);
    this.update({ graphPositions: Object.fromEntries(arranged.nodes.map(node => [node.id, { x: node.x, y: node.y }])), graphLayoutError: null });
    this.saveGraphLayout();
  }

  createFormOpen(): void { this.update({ showCreateForm: true, error: null }); }
  createFormClose(): void { this.update({ showCreateForm: false, createDraft: emptyCreateProcessDraft(), error: null }); }

  setCreateDraft(field: keyof ReturnType<typeof this.createDraft>, value: string): void {
    const createDraft = { ...this.model().createDraft, [field]: value };
    if (field === 'model' && !this.supportsVariant(value, createDraft.variant)) createDraft.variant = '';
    this.update({ createDraft });
  }
  setNameDraft(value: string): void { this.update({ nameDraft: value }); }
  setModelDraft(value: string): void {
    const variantDraft = this.supportsVariant(value, this.model().variantDraft) ? this.model().variantDraft : '';
    const stageDrafts = Object.fromEntries(Object.entries(this.model().stageDrafts).map(([stageId, draft]) => [
      stageId,
      !draft.modelOverride && !this.supportsVariant(value, draft.variantOverride)
        ? { ...draft, variantOverride: '' }
        : draft,
    ]));
    this.update({ modelDraft: value, variantDraft, stageDrafts });
  }
  setVariantDraft(value: string): void { this.update({ variantDraft: value }); }

  modelOptions(currentValue: string | null): OpenCodeModelOptionViewModel[] {
    const models = this.model().openCodeModels.map((model) => ({
      id: model.id,
      providerId: model.providerId,
      name: model.name,
    }));
    const current = currentValue?.trim();
    if (current && !models.some((model) => model.id === current))
      models.push({ id: current, providerId: 'saved', name: `${current} · сохранённая модель` });
    return models;
  }

  modelGroups(currentValue: string | null): OpenCodeModelGroupViewModel[] {
    const groups = new Map<string, OpenCodeModelOptionViewModel[]>();
    for (const model of this.modelOptions(currentValue)) {
      const models = groups.get(model.providerId) ?? [];
      models.push(model);
      groups.set(model.providerId, models);
    }
    return [...groups.entries()]
      .sort(([left], [right]) => left.localeCompare(right))
      .map(([providerId, models]) => ({ providerId, models }));
  }

  variantOptions(modelId: string | null, currentVariant: string | null): OpenCodeVariantOptionViewModel[] {
    const variants = this.model().openCodeModels.find((model) => model.id === modelId)?.variants ?? [];
    const options = variants.map((id) => ({ id, label: id }));
    const current = currentVariant?.trim();
    if (current && !variants.includes(current)) options.push({ id: current, label: `${current} · сохранённый вариант` });
    return options;
  }

  setPromptDraft(value: string): void { this.update({ promptDraft: value }); }
  setNewBlockInstructions(value: string): void { this.update({ newBlockInstructions: value }); }
  setNewStageTitle(blockId: string, value: string): void {
    this.update({ newStageTitles: { ...this.model().newStageTitles, [blockId]: value } });
  }
  setNewStageInstructions(blockId: string, value: string): void {
    this.update({ newStageInstructions: { ...this.model().newStageInstructions, [blockId]: value } });
  }

  stageDraft(stageId: string): StageDraftModel {
    return this.model().stageDrafts[stageId] ?? { title: '', instructions: '', beforeInstructions: '', afterInstructions: '', completionCriteria: '', workflow: null, modelOverride: '', variantOverride: '', backwardTargetStageId: '', maxRepeats: 1 };
  }

  updateStageDraft(stageId: string, patch: Partial<StageDraftModel>): void {
    this.update({ stageDrafts: { ...this.model().stageDrafts, [stageId]: { ...this.stageDraft(stageId), ...patch } } });
  }

  setStageModelOverride(stageId: string, modelOverride: string): void {
    const draft = this.stageDraft(stageId);
    const effectiveModel = modelOverride || this.model().modelDraft;
    const variantOverride = this.supportsVariant(effectiveModel, draft.variantOverride) ? draft.variantOverride : '';
    this.updateStageDraft(stageId, { modelOverride, variantOverride });
  }

  stageEffectiveModel(stageId: string): string {
    return this.stageDraft(stageId).modelOverride || this.model().modelDraft;
  }

  async createProcess(): Promise<void> {
    const draft = this.model().createDraft;
    if (!draft.name.trim() || !draft.model.trim() || !draft.prompt.trim() || !draft.initialStageInstructions.trim()) {
      this.update({ error: 'Укажите название, модель, общий промпт и инструкции первого этапа.' });
      return;
    }
    this.update({ saving: true, error: null });
    try {
      const created = await this.api.createProcess({ name: draft.name.trim(), initialStageInstructions: draft.initialStageInstructions.trim() });
      const configured = await this.api.setProcessProfile(created.id, {
        model: draft.model.trim(),
        variant: draft.variant.trim() || null,
        prompt: draft.prompt.trim(),
      });
      this.update({ processes: [...this.model().processes, configured], saving: false, showCreateForm: false, createDraft: emptyCreateProcessDraft() });
      this.selectProcess(configured.id);
    } catch (error) {
      this.update({ saving: false, error: apiErrorMessage(error, 'Не удалось создать процесс.') });
      await this.load(this.model().selectedProcessId || undefined);
    }
  }

  async saveName(): Promise<void> {
    const process = this.model().processes.find((item) => item.id === this.model().selectedProcessId);
    if (!process || !this.model().nameDraft.trim()) {
      this.update({ error: 'Укажите название процесса.' });
      return;
    }
    await this.mutate(async () => this.api.renameProcess(process.id, this.model().nameDraft.trim()));
  }

  async createFromTemplate(): Promise<void> {
    if (this.saving()) return;
    this.update({ saving: true, error: null });
    try {
      const created = await this.api.createProcessFromTemplate();
      this.update({ processes: [...this.model().processes, created], saving: false });
      this.selectProcess(created.id);
    } catch (error) {
      this.update({ saving: false, error: apiErrorMessage(error, 'Не удалось создать процесс из шаблона.') });
    }
  }

  setStageWorkflow(stageId: string, workflow: ProcessStageWorkflowModel | null): void {
    this.updateStageDraft(stageId, { workflow, ...(workflow ? { backwardTargetStageId: '' } : {}) });
  }

  async saveProfile(): Promise<void> {
    const process = this.selectedProcessModel();
    const model = this.model().modelDraft.trim();
    const variant = this.model().variantDraft.trim() || null;
    const prompt = this.model().promptDraft.trim();
    if (!process) {
      this.update({ error: 'Сначала выберите процесс.' });
      return;
    }
    if (!model.includes('/')) {
      this.update({ error: 'Выберите модель OpenCode из списка.' });
      return;
    }
    if (!prompt) {
      this.update({ error: 'Укажите общий промпт процесса.' });
      return;
    }
    await this.mutate(async () => this.api.setProcessProfile(process.id, { model, variant, prompt }));
  }

  async addBlock(): Promise<void> {
    const process = this.graphMutationBase();
    const instructions = this.model().newBlockInstructions.trim();
    if (!process || !instructions) {
      this.update({ error: 'Добавьте инструкции первого этапа блока.' });
      return;
    }
    const stageId = crypto.randomUUID();
    process.blocks.push({ id: crypto.randomUUID(), position: process.blocks.length, stages: [{ id: stageId, position: 0,
      title: 'Новый этап', instructions, completionCriteria: null, role: 'Standard', workflow: null, backwardLink: null,
      openCodeModelOverride: null, openCodeVariantOverride: null, rules: [] }] });
    await this.applyGraphMutation(process);
    this.update({ newBlockInstructions: '' });
  }

  async removeBlock(blockId: string): Promise<void> {
    const process = this.graphMutationBase();
    if (!process || process.blocks.length <= 1) return;
    if (process.blocks.find(block => block.id === blockId)?.stages.some(stage => stage.id === process.startStageId)) {
      this.update({ graphError: 'Сначала выберите другой стартовый этап, затем удалите блок.' }); return;
    }
    process.blocks = process.blocks.filter(block => block.id !== blockId).map((block, position) => ({ ...block, position }));
    await this.applyGraphMutation(process);
    this.closeGraphEditor();
  }

  async moveBlock(blockId: string, direction: -1 | 1): Promise<void> {
    const process = this.graphMutationBase();
    if (!process) return;
    const ordered = [...process.blocks].sort((left, right) => left.position - right.position);
    const index = ordered.findIndex((block) => block.id === blockId);
    const target = index + direction;
    if (index < 0 || target < 0 || target >= ordered.length) return;
    [ordered[index], ordered[target]] = [ordered[target], ordered[index]];
    process.blocks = ordered.map((block, position) => ({ ...block, position }));
    await this.applyGraphMutation(process);
  }

  async addStage(blockId: string): Promise<void> {
    const process = this.selectedProcessModel();
    const title = this.model().newStageTitles[blockId]?.trim();
    const instructions = this.model().newStageInstructions[blockId]?.trim();
    if (!process || !title || !instructions) {
      this.update({ error: 'Укажите название и инструкции нового этапа.' });
      return;
    }
    await this.mutate(async () => this.api.addStage(process.id, blockId, title, instructions), {
      newStageTitles: { ...this.model().newStageTitles, [blockId]: '' },
      newStageInstructions: { ...this.model().newStageInstructions, [blockId]: '' },
    });
  }

  async saveStage(blockId: string, stageId: string): Promise<void> {
    const process = this.selectedProcessModel();
    const draft = this.stageDraft(stageId);
    if (!process || !draft.title.trim() || !draft.instructions.trim()) {
      this.update({ error: 'Название и инструкции этапа обязательны.' });
      return;
    }

    await this.mutate(async () => {
      let updated = await this.api.updateStage(process.id, blockId, stageId, draft.title.trim(), draft.instructions.trim());
      updated = await this.api.setStageModelOverride(
        process.id,
        blockId,
        stageId,
        draft.modelOverride.trim() || null,
        draft.variantOverride.trim() || null);
      if (draft.workflow) {
        if (this.stageFrom(updated, stageId)?.backwardLink) updated = await this.api.removeBackwardLink(process.id, blockId, stageId);
        return this.api.setStageBehavior(process.id, blockId, stageId, draft.completionCriteria.trim() || null, draft.workflow);
      }
      updated = await this.api.setStageBehavior(process.id, blockId, stageId, draft.completionCriteria.trim() || null, null);
      if (draft.backwardTargetStageId) {
        updated = await this.api.setBackwardLink(process.id, blockId, stageId, {
          targetStageId: draft.backwardTargetStageId,
          maxRepeats: Math.max(1, Math.floor(draft.maxRepeats || 1)),
        });
      } else if (this.stageFrom(updated, stageId)?.backwardLink) {
        updated = await this.api.removeBackwardLink(process.id, blockId, stageId);
      }
      return updated;
    });
  }

  async removeStage(blockId: string, stageId: string): Promise<void> {
    const process = this.selectedProcessModel();
    const block = process?.blocks.find((item) => item.id === blockId);
    if (!process || !block || block.stages.length <= 1) return;
    await this.mutate(async () => this.api.removeStage(process.id, blockId, stageId));
  }

  async moveStage(blockId: string, stageId: string, direction: -1 | 1): Promise<void> {
    const process = this.selectedProcessModel();
    const block = process?.blocks.find((item) => item.id === blockId);
    if (!process || !block) return;
    const ordered = [...block.stages].sort((left, right) => left.position - right.position);
    const index = ordered.findIndex((stage) => stage.id === stageId);
    const target = index + direction;
    if (index < 0 || target < 0 || target >= ordered.length) return;
    [ordered[index], ordered[target]] = [ordered[target], ordered[index]];
    await this.mutate(async () => this.api.reorderStages(process.id, blockId, ordered.map((stage) => stage.id)));
  }

  private stageFrom(process: ProcessModel, stageId: string): ProcessStageModel | undefined {
    return process.blocks.flatMap((block) => block.stages).find((stage) => stage.id === stageId);
  }

  private selectedProcessModel(): ProcessModel | null {
    return this.model().graphDraft ?? this.savedProcessModel();
  }

  private savedProcessModel(): ProcessModel | null {
    return this.model().processes.find((item) => item.id === this.model().selectedProcessId) ?? null;
  }

  confirmLeave(event: BeforeUnloadEvent): void {
    if (!this.hasUnsavedGraphChanges()) return;
    event.preventDefault();
    event.returnValue = '';
  }

  confirmNavigation(): boolean {
    if (this.saving()) return false;
    return !this.hasUnsavedGraphChanges() || window.confirm('Покинуть редактор и отбросить весь несохранённый черновик графа?');
  }

  private isProfileReady(process: ProcessModel): boolean {
    return Boolean(process.openCodeModel?.trim() && process.openCodePrompt?.trim());
  }

  private supportsVariant(modelId: string, variant: string): boolean {
    if (!variant) return true;
    return this.model().openCodeModels.find((model) => model.id === modelId)?.variants.includes(variant) ?? false;
  }

  private toProcessListItem(process: ProcessModel): ProcessListItemViewModel {
    const stageCount = process.blocks.reduce((count, block) => count + block.stages.length, 0);
    return {
      id: process.id,
      name: process.name,
      isBuiltInDefault: process.isBuiltInDefault,
      blocksSummary: `${process.blocks.length} ${this.russianCountWord(process.blocks.length, ['блок', 'блока', 'блоков'])} · ${stageCount} ${this.russianCountWord(stageCount, ['этап', 'этапа', 'этапов'])}`,
      ready: this.isProfileReady(process),
    };
  }

  private russianCountWord(count: number, words: [string, string, string]): string {
    const category = new Intl.PluralRules('ru').select(count);
    return words[category === 'one' ? 0 : category === 'few' ? 1 : 2];
  }

  private toProcessEditor(process: ProcessModel): ProcessEditorViewModel {
    const blocks = [...process.blocks].sort((left, right) => left.position - right.position);
    return {
      id: process.id,
      name: process.name,
      isBuiltInDefault: process.isBuiltInDefault,
      profile: { model: process.openCodeModel, variant: process.openCodeVariant, prompt: process.openCodePrompt, ready: this.isProfileReady(process) },
      revision: process.definitionRevision ?? 0,
      budgetLabel: `${((process.maxStageInstructionBytes ?? 0) / 1024).toFixed(1)} / 27 КБ на этап`,
      blocks: blocks.map((block, blockIndex) => {
        const stages = [...block.stages].sort((left, right) => left.position - right.position);
        return {
          id: block.id,
          position: blockIndex,
           label: `Блок ${blockIndex + 1}`,
          canMoveUp: blockIndex > 0,
          canMoveDown: blockIndex < blocks.length - 1,
          canDelete: blocks.length > 1,
          stages: stages.map((stage, stageIndex) => ({
            transitionTargets: stages.map(target => ({ id: target.id, label: target.title })),
            id: stage.id,
            position: stageIndex,
            title: stage.title,
            instructions: stage.instructions,
            backwardLinkLabel: stage.backwardLink
               ? `Повтор «${stages.find((target) => target.id === stage.backwardLink!.targetStageId)?.title || 'этап'}» · максимум ${stage.backwardLink.maxRepeats}`
              : null,
             backwardTargets: stages.slice(0, stageIndex).map((target) => ({ id: target.id, label: target.title })),
            canMoveUp: stageIndex > 0,
            canMoveDown: stageIndex < stages.length - 1,
            canDelete: stages.length > 1,
          })),
        };
      }),
    };
  }

  private async mutate(operation: () => Promise<ProcessModel>, statePatch: Partial<ProcessPageModel> = {}): Promise<void> {
    if (this.saving()) return;
    const selected = this.selectedProcessModel();
    if (selected && this.sourceDraft() !== selected.sourceText) {
      this.update({ error: 'В текстовом описании есть несохранённые изменения. Примените текст или загрузите актуальную версию.' }); return;
    }
    const processId = this.model().selectedProcessId;
    this.update({ saving: true, error: null, ...statePatch });
    try {
      const updated = await operation();
      const processes = this.model().processes.map((item) => item.id === updated.id ? updated : item);
      this.update({ processes, saving: false });
      this.selectProcess(updated.id);
    } catch (error) {
      this.update({ saving: false, error: apiErrorMessage(error, 'Не удалось сохранить процесс.') });
      if (processId) await this.load(processId);
    }
  }

  private update(patch: Partial<ProcessPageModel>): void {
    if (['graphDraft', 'stageDrafts', 'nameDraft', 'modelDraft', 'variantDraft', 'promptDraft', 'sourceDraft'].some(key => key in patch))
      patch = { graphMessage: null, graphError: null, graphIssues: [], ...patch };
    this.model.update((current) => ({ ...current, ...patch }));
  }
}
