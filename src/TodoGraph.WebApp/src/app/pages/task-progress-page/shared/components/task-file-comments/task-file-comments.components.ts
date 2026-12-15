import { Component, ElementRef, Injector, afterNextRender, effect, inject, input } from '@angular/core';
import { ButtonComponent } from '../../../../../core/components/button/button.component';
import { IconComponent } from '../../../../../core/components/icon/icon.component';
import { TaskFileCommentsViewModel } from '../../../entities/task-file-comments.view-model';
import { TaskFileCommentEntriesComponent } from './task-file-comment-entries.components';

@Component({ selector: 'app-task-file-comments', imports: [ButtonComponent, IconComponent, TaskFileCommentEntriesComponent],
  templateUrl: './task-file-comments.components.html', styleUrl: './task-file-comments.components.scss' })
export class TaskFileCommentsComponent {
  readonly vm = input.required<TaskFileCommentsViewModel>();
  readonly historyVisible = input(true);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly injector = inject(Injector);
  constructor() {
    effect(() => {
      if (this.vm().historyFocusRequest()) afterNextRender(() => {
        const history = this.host.nativeElement.querySelector<HTMLDetailsElement>('.comment-history');
        if (history?.getClientRects().length) history.scrollIntoView({ block: 'start' });
      }, { injector: this.injector });
    });
  }
}
