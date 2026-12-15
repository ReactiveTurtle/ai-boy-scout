import { computed, signal } from '@angular/core';
import { StageAutomationApiServiceInterface } from '../../../shared/services/stage-automation-api.service.interface';
import { TodoGraphApiServiceInterface } from '../../../shared/services/todo-graph-api.service.interface';
import { StageScript, StageScriptBinding } from '../../../shared/models/stage-automation.models';
import { apiErrorMessage } from '../../../shared/utils/api-error-message';
import { ProjectStageScriptsModel } from './project-stage-scripts.model';

export class ProjectStageScriptsViewModel {
  private readonly model = signal<ProjectStageScriptsModel>({ revision: 0, draft: { scripts: [], bindings: [] }, processes: [],
    loading: true, saving: false, dirty: false, error: null, notice: null, expandedScriptId: null });
  private disposed = false;
  readonly loading = computed(() => this.model().loading);
  readonly saving = computed(() => this.model().saving);
  readonly dirty = computed(() => this.model().dirty);
  readonly error = computed(() => this.model().error);
  readonly notice = computed(() => this.model().notice);
  readonly revision = computed(() => this.model().revision);
  readonly scripts = computed(() => this.model().draft.scripts);
  readonly targets = computed(() => this.model().processes.flatMap(process => process.blocks.flatMap(block => block.stages.map(stage => ({
    value: `${process.id}/${stage.id}`, label: `${process.name} · ${stage.title}`,
  })))));
  readonly bindings = computed(() => this.model().draft.bindings.map(binding => ({ ...binding,
    target: `${binding.processId}/${binding.stageId}`,
    targetMissing: !this.targets().some(target => target.value === `${binding.processId}/${binding.stageId}`),
  })));
  readonly expandedScriptId = computed(() => this.model().expandedScriptId);
  readonly canSave = computed(() => this.dirty() && !this.loading() && !this.saving());
  readonly canBind = computed(() => this.scripts().length > 0 && this.targets().length > 0);

  constructor(private readonly api: StageAutomationApiServiceInterface, private readonly projects: TodoGraphApiServiceInterface,
    private readonly projectId: string) {}

  async load(): Promise<void> {
    this.model.update(model => ({ ...model, loading: true, error: null }));
    try {
      const [view, processes] = await Promise.all([this.api.read(this.projectId), this.projects.listProcesses()]);
      if (!this.disposed) this.model.update(model => ({ ...model, revision: view.revision, draft: view.definition, processes,
        loading: false, dirty: false, notice: null }));
    } catch (error) {
      if (!this.disposed) this.model.update(model => ({ ...model, loading: false, error: apiErrorMessage(error, 'Не удалось загрузить скрипты этапов.') }));
    }
  }
  addScript(): void {
    const script: StageScript = { id: crypto.randomUUID(), title: 'Новый скрипт', command: '', timeoutSeconds: 600 };
    this.model.update(model => ({ ...model, draft: { ...model.draft, scripts: [...model.draft.scripts, script] },
      dirty: true, notice: null, expandedScriptId: script.id }));
  }
  editScript(id: string, change: Partial<Pick<StageScript, 'title' | 'command' | 'timeoutSeconds'>>): void {
    this.model.update(model => ({ ...model, draft: { ...model.draft, scripts: model.draft.scripts.map(script => script.id === id ? { ...script, ...change } : script) }, dirty: true, notice: null }));
  }
  removeScript(id: string): void {
    if (!window.confirm('Удалить скрипт и все его привязки из черновика? Сохранённые результаты исполнения останутся в задачах.')) return;
    this.model.update(model => ({ ...model, draft: { scripts: model.draft.scripts.filter(script => script.id !== id),
      bindings: model.draft.bindings.filter(binding => binding.scriptId !== id) }, dirty: true, notice: null }));
  }
  addBinding(): void {
    const [processId, stageId] = this.targets()[0].value.split('/');
    this.model.update(model => ({ ...model, draft: { ...model.draft, bindings: [...model.draft.bindings,
      { scriptId: model.draft.scripts[0].id, processId, stageId, phase: 'Before' }] }, dirty: true, notice: null }));
  }
  editBinding(index: number, change: Partial<StageScriptBinding>): void {
    this.model.update(model => ({ ...model, draft: { ...model.draft, bindings: model.draft.bindings.map((binding, i) => i === index ? { ...binding, ...change } : binding) }, dirty: true, notice: null }));
  }
  selectTarget(index: number, value: string): void {
    const [processId, stageId] = value.split('/'); this.editBinding(index, { processId, stageId });
  }
  removeBinding(index: number): void {
    this.model.update(model => ({ ...model, draft: { ...model.draft, bindings: model.draft.bindings.filter((_, i) => i !== index) }, dirty: true, notice: null }));
  }
  async reload(): Promise<void> {
    if (!this.dirty() || window.confirm('Отменить несохранённые изменения и перечитать настройку проекта?')) await this.load();
  }
  async save(): Promise<void> {
    if (!this.canSave()) return;
    const { revision, draft } = this.model();
    this.model.update(model => ({ ...model, saving: true, error: null, notice: null }));
    try {
      const view = await this.api.save(this.projectId, revision, draft);
      if (!this.disposed) this.model.update(model => ({ ...model, saving: false, dirty: false, revision: view.revision, draft: view.definition,
        notice: 'Сохранено. Привязки будут автоматически применяться к новым исполнениям этапов.' }));
    } catch (error) {
      if (!this.disposed) this.model.update(model => ({ ...model, saving: false, error: apiErrorMessage(error, 'Не удалось сохранить. Черновик сохранён в форме.') }));
    }
  }
  dispose(): void { this.disposed = true; }
}
