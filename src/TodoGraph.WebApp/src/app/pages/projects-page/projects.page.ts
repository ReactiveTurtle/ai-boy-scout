import { Component, OnDestroy, OnInit, inject } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import { ButtonComponent } from '../../core/components/button/button.component';
import { IconComponent } from '../../core/components/icon/icon.component';
import { TODO_GRAPH_API } from '../../shared/services/todo-graph-api.service.interface';
import { ProjectsViewModel } from './entities/projects.view-model';

@Component({
  selector: 'app-projects-page',
  imports: [FormsModule, ButtonComponent, IconComponent],
  templateUrl: './projects.page.html',
  styleUrl: './projects.page.scss',
})
export class ProjectsPage implements OnInit, OnDestroy {
  readonly vm = new ProjectsViewModel(inject(TODO_GRAPH_API), inject(Router));

  ngOnInit(): void { void this.vm.load(); }
  ngOnDestroy(): void { this.vm.dispose(); }
}
