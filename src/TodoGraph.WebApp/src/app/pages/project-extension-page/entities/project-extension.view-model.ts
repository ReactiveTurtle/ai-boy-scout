import { computed, signal } from '@angular/core';
import { ActivatedRoute } from '@angular/router';
import { PluginServiceInterface } from '../../../shared/plugins/plugin.service.interface';
import { ProjectContributionsViewModel } from '../../../shared/plugins/project-contributions.view-model';
import { TodoGraphApiServiceInterface } from '../../../shared/services/todo-graph-api.service.interface';
import { ProjectExtensionModel } from './project-extension.model';

export class ProjectExtensionViewModel {
  private readonly model = signal<ProjectExtensionModel>({ projectId: '', pluginId: '', element: '', epoch: 0,
    projectName: null, repositoryPath: null, projectError: null });
  readonly projectId = computed(() => this.model().projectId);
  readonly extensions: ProjectContributionsViewModel;
  readonly selected = computed(() => this.extensions.entries().find(item => item.pluginId === this.model().pluginId && item.element === this.model().element) ?? null);
  readonly title = computed(() => this.selected()?.title ?? 'Раздел плагина недоступен');
  readonly projectName = computed(() => this.model().projectName ?? 'Проект');
  readonly navigation = computed(() => ({ projectName: this.model().projectName, extensionTitle: this.title() }));
  readonly context = computed(() => ({ projectId: this.projectId(), directory: this.model().repositoryPath ?? undefined,
    repositoryPath: this.model().repositoryPath ?? undefined, epoch: this.model().epoch, active: true }));
  readonly mounted = computed(() => this.unavailable() || this.extensions.loading() || !this.model().repositoryPath ? [] : this.selected() ? [this.selected()!] : []);
  readonly unavailable = computed(() => {
    if (this.model().projectError) return this.model().projectError;
    if (this.extensions.loading()) return null;
    if (this.extensions.error() && !this.extensions.confirmed()) return this.extensions.error();
    const selected = this.selected();
    return !selected ? 'Раздел не установлен или недоступен для этого проекта. Проверьте принадлежность пакета и настройки плагинов.'
      : !selected.enabled ? selected.reason : null;
  });
  private disposed = false;
  private readonly subscription;
  constructor(private readonly api: TodoGraphApiServiceInterface, service: PluginServiceInterface, route: ActivatedRoute) {
    this.extensions = new ProjectContributionsViewModel(service, () => this.projectId(), 'project.tab');
    this.subscription = route.paramMap.subscribe(params => {
      this.model.update(model => ({ ...model, projectId: params.get('projectId') ?? '', pluginId: params.get('pluginId') ?? '',
        element: params.get('element') ?? '', epoch: model.epoch + 1, projectName: null, repositoryPath: null, projectError: null }));
      this.extensions.activate(); void this.loadProject();
    });
  }
  private async loadProject(): Promise<void> {
    const epoch = this.model().epoch;
    try {
      const projects = await this.api.listProjects();
      if (this.disposed || epoch !== this.model().epoch) return;
      const project = projects.find(project => project.id === this.projectId());
      this.model.update(model => ({ ...model, projectName: project?.name ?? null, repositoryPath: project?.fullPath ?? null,
        projectError: project ? null : 'Проект не найден. Вернитесь к списку проектов.' }));
    } catch { if (!this.disposed && epoch === this.model().epoch) this.model.update(model => ({ ...model, projectError: 'Не удалось загрузить проект. Повторите проверку.' })); }
  }
  retry(): void { this.model.update(model => ({ ...model, epoch: model.epoch + 1, projectError: null })); this.extensions.activate(); void this.loadProject(); }
  dispose(): void { this.disposed = true; this.subscription.unsubscribe(); }
}
