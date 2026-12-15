import { Component, OnDestroy, OnInit, inject } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { ButtonComponent } from '../../core/components/button/button.component';
import { IconComponent } from '../../core/components/icon/icon.component';
import { ProjectNavigationComponent } from '../../shared/components/project-navigation/project-navigation.components';
import { TaskImageListComponent } from '../../shared/components/task-image-list/task-image-list.component';
import { TODO_GRAPH_API } from '../../shared/services/todo-graph-api.service.interface';
import { ProjectViewModel } from './entities/project.view-model';

@Component({
  selector: 'app-project-page',
  imports: [FormsModule, RouterLink, ButtonComponent, IconComponent, TaskImageListComponent, ProjectNavigationComponent],
  templateUrl: './project.page.html',
  styleUrl: './project.page.scss',
  host: {
    '(document:click)': 'vm.closeTaskMenu()',
    '(document:keydown.escape)': 'vm.closeTaskMenu()',
  },
})
export class ProjectPage implements OnInit, OnDestroy {
  readonly vm = new ProjectViewModel(inject(TODO_GRAPH_API), inject(ActivatedRoute), inject(Router));

  ngOnInit(): void { void this.vm.load(); }
  ngOnDestroy(): void { this.vm.dispose(); }
}
