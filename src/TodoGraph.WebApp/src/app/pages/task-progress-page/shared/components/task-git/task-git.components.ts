import { Component, input } from '@angular/core';
import { ButtonComponent } from '../../../../../core/components/button/button.component';
import { TaskGitViewModel } from '../../../entities/task-git.view-model';

@Component({ selector: 'app-task-git', imports: [ButtonComponent],
  templateUrl: './task-git.components.html', styleUrl: './task-git.components.scss' })
export class TaskGitComponent { readonly vm = input.required<TaskGitViewModel>(); }
