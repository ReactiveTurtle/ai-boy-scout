import { Component, input } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { IconComponent } from '../../../../../core/components/icon/icon.component';
import { ProjectLaunchProviderViewModel } from '../../../entities/project-launch-provider.view-model';

@Component({
  selector: 'app-project-launch-provider',
  imports: [FormsModule, RouterLink, IconComponent],
  templateUrl: './project-launch-provider.components.html',
  styleUrl: './project-launch-provider.components.scss',
})
export class ProjectLaunchProviderComponent { readonly vm = input.required<ProjectLaunchProviderViewModel>(); }
