import { Component, OnDestroy, inject } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { ProjectNavigationComponent } from '../../shared/components/project-navigation/project-navigation.components';
import { PluginSlotComponent } from '../../shared/plugins/plugin-slot/plugin-slot.components';
import { PluginService } from '../../shared/plugins/plugin.service';
import { PLUGINS } from '../../shared/plugins/plugin.service.interface';
import { TODO_GRAPH_API } from '../../shared/services/todo-graph-api.service.interface';
import { ProjectExtensionViewModel } from './entities/project-extension.view-model';

@Component({ selector: 'app-project-extension-page', imports: [RouterLink, ProjectNavigationComponent, PluginSlotComponent],
  providers: [{ provide: PLUGINS, useExisting: PluginService }], templateUrl: './project-extension.page.html', styleUrl: './project-extension.page.scss' })
export class ProjectExtensionPage implements OnDestroy {
  readonly vm = new ProjectExtensionViewModel(inject(TODO_GRAPH_API), inject(PLUGINS), inject(ActivatedRoute));
  ngOnDestroy(): void { this.vm.dispose(); }
}
