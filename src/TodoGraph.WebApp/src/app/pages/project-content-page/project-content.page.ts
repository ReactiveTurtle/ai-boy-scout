import { Component, OnDestroy, inject } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { IconComponent } from '../../core/components/icon/icon.component';
import { PluginSlotComponent } from '../../shared/plugins/plugin-slot/plugin-slot.components';
import { ProjectContentViewModel } from './entities/project-content.view-model';

@Component({ selector: 'app-project-content-page', imports: [RouterLink, IconComponent, PluginSlotComponent],
  templateUrl: './project-content.page.html', styleUrl: './project-content.page.scss' })
export class ProjectContentPage implements OnDestroy {
  readonly vm = new ProjectContentViewModel(inject(ActivatedRoute));
  ngOnDestroy(): void { this.vm.dispose(); }
}
