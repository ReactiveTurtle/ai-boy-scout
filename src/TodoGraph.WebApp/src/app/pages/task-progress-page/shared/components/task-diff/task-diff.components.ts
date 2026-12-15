import { Component, ElementRef, Injector, afterNextRender, effect, inject, input, untracked } from '@angular/core';
import { ButtonComponent } from '../../../../../core/components/button/button.component';
import { IconComponent } from '../../../../../core/components/icon/icon.component';
import { GitDiffComponent } from '../../../../../shared/git-diff/git-diff.components';
import { TaskDiffViewModel } from '../../../entities/task-diff.view-model';
import { TaskFileCommentsComponent } from '../task-file-comments/task-file-comments.components';
import { TaskFileCommentComposerComponent } from '../task-file-comments/task-file-comment-composer.components';
import { TaskFileCommentEntriesComponent } from '../task-file-comments/task-file-comment-entries.components';

@Component({ selector: 'app-task-diff', imports: [ButtonComponent, IconComponent, GitDiffComponent, TaskFileCommentsComponent, TaskFileCommentComposerComponent, TaskFileCommentEntriesComponent],
  templateUrl: './task-diff.components.html', styleUrl: './task-diff.components.scss' })
export class TaskDiffComponent {
  readonly vm = input.required<TaskDiffViewModel>();
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly injector = inject(Injector);
  constructor() {
    effect(() => { if (this.vm().comments.focusRequest()) untracked(() => this.vm().revealCommentEditor()); });
    effect(() => {
      if (!this.vm().comments.savedFocusRequest()) return;
      untracked(() => this.vm().revealSavedComment());
      afterNextRender(() => {
        const path = this.vm().comments.editorPath();
        if (path !== null) this.host.nativeElement.querySelector<HTMLElement>(`article[data-file-path="${CSS.escape(path)}"] .file-discussion`)
          ?.scrollIntoView({ block: 'nearest' });
      }, { injector: this.injector });
    });
    effect(() => { if (this.vm().comments.historyFocusRequest()) this.vm().activeView.set('comments'); });
  }
}
