import { Component, ElementRef, Injector, afterNextRender, effect, inject, input } from '@angular/core';
import { ButtonComponent } from '../../../../../core/components/button/button.component';
import { IconComponent } from '../../../../../core/components/icon/icon.component';
import { TaskFileCommentsViewModel } from '../../../entities/task-file-comments.view-model';

@Component({ selector: 'app-task-file-comment-composer', imports: [ButtonComponent, IconComponent],
  templateUrl: './task-file-comment-composer.components.html', styleUrl: './task-file-comment-composer.components.scss' })
export class TaskFileCommentComposerComponent {
  readonly vm = input.required<TaskFileCommentsViewModel>();
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly injector = inject(Injector);
  constructor() {
    effect(() => {
      const sequence = this.vm().focusRequest();
      if (sequence) afterNextRender(() => {
        const field = this.host.nativeElement.querySelector<HTMLTextAreaElement>('textarea');
        if (field?.getClientRects().length && this.vm().consumeEditorFocus(sequence)) { field.scrollIntoView({ block: 'center' }); field.focus({ preventScroll: true }); }
      }, { injector: this.injector });
    });
  }
}
