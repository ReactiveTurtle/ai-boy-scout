import { Component, input } from '@angular/core';
import { ButtonComponent } from '../../../../../core/components/button/button.component';
import { IconComponent } from '../../../../../core/components/icon/icon.component';
import { ProjectAiDefaultsViewModel } from '../../../entities/project-ai-defaults.view-model';

@Component({ selector: 'app-project-ai-defaults', imports: [ButtonComponent, IconComponent], templateUrl: './project-ai-defaults.components.html', styleUrl: './project-ai-defaults.components.scss' })
export class ProjectAiDefaultsComponent { readonly vm = input.required<ProjectAiDefaultsViewModel>(); }
