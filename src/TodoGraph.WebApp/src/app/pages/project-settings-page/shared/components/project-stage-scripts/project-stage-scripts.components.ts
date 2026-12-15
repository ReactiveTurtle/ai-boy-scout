import { Component, input } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ButtonComponent } from '../../../../../core/components/button/button.component';
import { ProjectStageScriptsViewModel } from '../../../entities/project-stage-scripts.view-model';

@Component({
  selector: 'app-project-stage-scripts', imports: [FormsModule, ButtonComponent],
  templateUrl: './project-stage-scripts.components.html', styleUrl: './project-stage-scripts.components.scss',
})
export class ProjectStageScriptsComponent { readonly vm = input.required<ProjectStageScriptsViewModel>(); }
