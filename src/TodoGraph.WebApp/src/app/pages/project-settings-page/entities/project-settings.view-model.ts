import { computed, signal } from '@angular/core';
import { ActivatedRoute } from '@angular/router';
import { TodoGraphApiServiceInterface } from '../../../shared/services/todo-graph-api.service.interface';
import { apiErrorMessage } from '../../../shared/utils/api-error-message';
import { ProjectSettingsModel } from './project-settings.model';
import { ApplicationApiServiceInterface } from '../../../shared/services/application-api.service.interface';
import { ProjectApplicationViewModel } from './project-application.view-model';
import { StageAutomationApiServiceInterface } from '../../../shared/services/stage-automation-api.service.interface';
import { ProjectStageScriptsViewModel } from './project-stage-scripts.view-model';
import { ProjectApplicationPanelViewModel } from './project-application-panel.view-model';
import { PluginServiceInterface } from '../../../shared/plugins/plugin.service.interface';
import { ProjectPluginsViewModel } from './project-plugins.view-model';
import { ProjectAiDefaultsViewModel } from './project-ai-defaults.view-model';
import { AiProfilesServiceInterface } from '../../../shared/services/ai-profiles.service.interface';
import { ProjectLaunchProviderViewModel } from './project-launch-provider.view-model';

export class ProjectSettingsViewModel {
  readonly navigation = computed(() => ({ projectName: this.project()?.name ?? null }));
  private readonly model = signal<ProjectSettingsModel>({ project: null, loading: true, error: null });
  readonly project = computed(() => {
    const project = this.model().project;
    return project ? { id: project.id, name: project.name, fullPath: project.fullPath } : null;
  });
  readonly loading = computed(() => this.model().loading);
  readonly error = computed(() => this.model().error);
  private readonly projectId: string;
  private disposed = false;
  readonly application: ProjectApplicationViewModel;
  readonly scripts: ProjectStageScriptsViewModel;
  readonly panel: ProjectApplicationPanelViewModel;
  readonly plugins: ProjectPluginsViewModel;
  readonly ai: ProjectAiDefaultsViewModel;
  readonly launchProvider: ProjectLaunchProviderViewModel;

  constructor(private readonly api: TodoGraphApiServiceInterface, applicationApi: ApplicationApiServiceInterface, route: ActivatedRoute, automationApi: StageAutomationApiServiceInterface, plugins: PluginServiceInterface, ai: AiProfilesServiceInterface) {
    this.projectId = route.snapshot.paramMap.get('projectId') ?? '';
    this.application = new ProjectApplicationViewModel(applicationApi, this.projectId);
    this.launchProvider = new ProjectLaunchProviderViewModel(applicationApi, this.projectId);
    this.panel = new ProjectApplicationPanelViewModel(applicationApi, this.projectId);
    this.scripts = new ProjectStageScriptsViewModel(automationApi, api, this.projectId);
    this.plugins = new ProjectPluginsViewModel(plugins, this.projectId);
    this.ai = new ProjectAiDefaultsViewModel(ai, this.projectId);
  }
  async load(): Promise<void> {
    void this.application.load();
    void this.launchProvider.load();
    void this.panel.load();
    void this.scripts.load();
    void this.plugins.load();
    void this.ai.load();
    this.model.update(model => ({ ...model, loading: true, error: null }));
    try {
      const projects = await this.api.listProjects();
      if (!this.disposed) this.model.set({ project: projects.find(project => project.id === this.projectId) ?? null, loading: false, error: null });
    } catch (error) {
      if (!this.disposed) this.model.update(model => ({ ...model, loading: false, error: apiErrorMessage(error, 'Не удалось загрузить настройки проекта.') }));
    }
  }
  dispose(): void { this.disposed = true; this.application.dispose(); this.scripts.dispose(); this.panel.dispose(); this.ai.dispose(); this.launchProvider.dispose(); }
}
