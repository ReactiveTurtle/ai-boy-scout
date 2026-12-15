import { afterRenderEffect, Component, ElementRef, input, signal, untracked, viewChild } from '@angular/core';
import { NgTemplateOutlet } from '@angular/common';
import { CommentDiscussionViewModel } from '../../../entities/comment-discussion.view-model';
import { ButtonComponent } from '../../../../../core/components/button/button.component';
import { MarkdownComponent } from '../../../../../shared/components/markdown/markdown.components';
import { IconComponent } from '../../../../../core/components/icon/icon.component';

@Component({ selector: 'app-comment-discussion', imports: [ButtonComponent, MarkdownComponent, IconComponent, NgTemplateOutlet],
  templateUrl: './comment-discussion.components.html', styleUrl: './comment-discussion.components.scss' })
export class CommentDiscussionComponent {
  readonly vm = input.required<CommentDiscussionViewModel>();
  readonly disabled = input(false);
  readonly followingLatest = signal(true);
  private readonly transcript = viewChild<ElementRef<HTMLElement>>('transcript');
  private readonly messages = viewChild<ElementRef<HTMLElement>>('messages');

  constructor() {
    afterRenderEffect(onCleanup => {
      const viewport = this.transcript()?.nativeElement, content = this.messages()?.nativeElement;
      if (!viewport || !content) return;
      const observer = new ResizeObserver(() => {
        if (untracked(this.followingLatest)) viewport.scrollTop = viewport.scrollHeight;
      });
      observer.observe(content);
      onCleanup(() => observer.disconnect());
    });
  }

  trackScroll(): void {
    const viewport = this.transcript()?.nativeElement;
    if (viewport) this.followingLatest.set(viewport.scrollHeight - viewport.clientHeight - viewport.scrollTop <= 24);
  }

  showLatest(): void {
    const viewport = this.transcript()?.nativeElement;
    this.followingLatest.set(true);
    if (viewport) viewport.scrollTop = viewport.scrollHeight;
  }
}
