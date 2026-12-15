import { Component, input } from '@angular/core';
import { ButtonComponent } from '../../../../../core/components/button/button.component';
import { ProjectApplicationViewModel } from '../../../entities/project-application.view-model';

@Component({
  selector: 'app-project-application',
  imports: [ButtonComponent],
  templateUrl: './project-application.components.html',
  styleUrl: './project-application.components.scss',
})
export class ProjectApplicationComponent { readonly vm = input.required<ProjectApplicationViewModel>(); }
