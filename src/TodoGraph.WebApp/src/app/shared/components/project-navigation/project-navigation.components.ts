import { Component, effect, inject, input, untracked } from '@angular/core';
import { RouterLink, RouterLinkActive } from '@angular/router';
import { PluginService } from '../../plugins/plugin.service';
import { PLUGINS } from '../../plugins/plugin.service.interface';
import { ProjectContributionsViewModel } from '../../plugins/project-contributions.view-model';

@Component({
  selector: 'app-project-navigation',
  imports: [RouterLink, RouterLinkActive],
  providers: [{ provide: PLUGINS, useExisting: PluginService }],
  templateUrl: './project-navigation.components.html',
  styleUrl: './project-navigation.components.scss',
})
export class ProjectNavigationComponent {
  readonly projectId = input.required<string>();
  readonly extensions = new ProjectContributionsViewModel(inject(PLUGINS), () => this.projectId(), 'project.tab');
  constructor() { effect(() => { this.projectId(); untracked(() => this.extensions.activate()); }); }
}
