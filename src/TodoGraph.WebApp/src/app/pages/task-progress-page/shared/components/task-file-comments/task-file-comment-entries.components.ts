import { Component, input } from '@angular/core';
import { ButtonComponent } from '../../../../../core/components/button/button.component';
import { TaskFileCommentsViewModel } from '../../../entities/task-file-comments.view-model';

@Component({ selector: 'app-task-file-comment-entries', imports: [ButtonComponent],
  templateUrl: './task-file-comment-entries.components.html', styleUrl: './task-file-comment-entries.components.scss' })
export class TaskFileCommentEntriesComponent {
  readonly vm = input.required<TaskFileCommentsViewModel>();
  readonly items = input.required<readonly ReturnType<TaskFileCommentsViewModel['items']>[number][]>();
}
