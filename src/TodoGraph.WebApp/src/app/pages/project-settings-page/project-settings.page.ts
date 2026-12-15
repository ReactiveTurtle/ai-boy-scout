import { Component, OnDestroy, OnInit, inject } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { TODO_GRAPH_API } from '../../shared/services/todo-graph-api.service.interface';
import { ProjectNavigationComponent } from '../../shared/components/project-navigation/project-navigation.components';
import { ProjectSettingsViewModel } from './entities/project-settings.view-model';
import { APPLICATION_API } from '../../shared/services/application-api.service.interface';
import { ProjectApplicationComponent } from './shared/components/project-application/project-application.components';
import { ProjectStageScriptsComponent } from './shared/components/project-stage-scripts/project-stage-scripts.components';
import { STAGE_AUTOMATION_API } from '../../shared/services/stage-automation-api.service.interface';
import { StageAutomationApiService } from '../../shared/services/stage-automation-api.service';
import { ProjectApplicationPanelComponent } from './shared/components/project-application-panel/project-application-panel.components';
import { ProjectPluginsComponent } from './shared/components/project-plugins/project-plugins.components';
import { PluginService } from '../../shared/plugins/plugin.service';
import { PLUGINS } from '../../shared/plugins/plugin.service.interface';
import { AiProfilesService } from '../../shared/services/ai-profiles.service';
import { AI_PROFILES } from '../../shared/services/ai-profiles.service.interface';
import { ProjectAiDefaultsComponent } from './shared/components/project-ai-defaults/project-ai-defaults.components';
import { IconComponent } from '../../core/components/icon/icon.component';
import { ProjectLaunchProviderComponent } from './shared/components/project-launch-provider/project-launch-provider.components';

@Component({
  selector: 'app-project-settings-page',
  imports: [RouterLink, ProjectNavigationComponent, ProjectApplicationComponent, ProjectStageScriptsComponent, ProjectApplicationPanelComponent, ProjectPluginsComponent, ProjectAiDefaultsComponent, IconComponent, ProjectLaunchProviderComponent],
  providers: [{ provide: STAGE_AUTOMATION_API, useExisting: StageAutomationApiService }, { provide: PLUGINS, useExisting: PluginService }, { provide: AI_PROFILES, useExisting: AiProfilesService }],
  templateUrl: './project-settings.page.html',
  styleUrl: './project-settings.page.scss',
})
export class ProjectSettingsPage implements OnInit, OnDestroy {
  readonly vm = new ProjectSettingsViewModel(inject(TODO_GRAPH_API), inject(APPLICATION_API), inject(ActivatedRoute), inject(STAGE_AUTOMATION_API), inject(PLUGINS), inject(AI_PROFILES));
  ngOnInit(): void { void this.vm.load(); }
  ngOnDestroy(): void { this.vm.dispose(); }
}
