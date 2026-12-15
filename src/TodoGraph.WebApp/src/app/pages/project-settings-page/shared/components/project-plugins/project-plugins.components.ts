import { Component, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import { ButtonComponent } from '../../../../../core/components/button/button.component';
import { IconComponent } from '../../../../../core/components/icon/icon.component';
import { ProjectPluginsViewModel } from '../../../entities/project-plugins.view-model';

@Component({
  selector: 'app-project-plugins', imports: [RouterLink, ButtonComponent, IconComponent],
  templateUrl: './project-plugins.components.html', styleUrl: './project-plugins.components.scss',
})
export class ProjectPluginsComponent { readonly vm = input.required<ProjectPluginsViewModel>(); }
