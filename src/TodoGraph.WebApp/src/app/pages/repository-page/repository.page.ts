import { Component, OnDestroy, OnInit, inject } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { ButtonComponent } from '../../core/components/button/button.component';
import { IconComponent } from '../../core/components/icon/icon.component';
import { ProjectNavigationComponent } from '../../shared/components/project-navigation/project-navigation.components';
import { TODO_GRAPH_API } from '../../shared/services/todo-graph-api.service.interface';
import { RepositoryViewModel } from './entities/repository.view-model';
import { PluginSlotComponent } from '../../shared/plugins/plugin-slot/plugin-slot.components';

@Component({ selector: 'app-repository-page', imports: [RouterLink, ButtonComponent, IconComponent, ProjectNavigationComponent, PluginSlotComponent],
  templateUrl: './repository.page.html', styleUrl: './repository.page.scss' })
export class RepositoryPage implements OnInit, OnDestroy {
  readonly vm = new RepositoryViewModel(inject(TODO_GRAPH_API), inject(ActivatedRoute));
  ngOnInit(): void { void this.vm.load(); }
  ngOnDestroy(): void { this.vm.dispose(); }
}
