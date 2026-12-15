import { Component, input } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ButtonComponent } from '../../../../../core/components/button/button.component';
import { ProjectApplicationPanelViewModel } from '../../../entities/project-application-panel.view-model';

@Component({
  selector: 'app-project-application-panel', imports: [FormsModule, ButtonComponent],
  templateUrl: './project-application-panel.components.html', styleUrl: './project-application-panel.components.scss',
})
export class ProjectApplicationPanelComponent { readonly vm = input.required<ProjectApplicationPanelViewModel>(); }
