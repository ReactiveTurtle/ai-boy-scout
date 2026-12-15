import { Component, ViewEncapsulation, input, output } from '@angular/core';
import { MarkdownReviewBlock } from '../artifact-review/markdown-review-blocks';

@Component({ selector: 'app-rendered-markdown-block', templateUrl: './rendered-markdown-block.components.html',
  styleUrl: './rendered-markdown-block.components.scss', encapsulation: ViewEncapsulation.None })
export class RenderedMarkdownBlockComponent {
  readonly block = input.required<MarkdownReviewBlock>();
  readonly readOnly = input(false);
  readonly commentCount = input(0);
  readonly comment = output<boolean>();
  selectContent(event: Event): void {
    if (!(event instanceof MouseEvent || event instanceof KeyboardEvent)) return;
    if (this.readOnly() || event.ctrlKey || event.metaKey || event.altKey) return;
    const target = event.target;
    if (target instanceof Element && target.closest('a, button, input, textarea, select, summary')) return;
    if (event instanceof MouseEvent && window.getSelection()?.isCollapsed === false) return;
    event.preventDefault();
    this.comment.emit(event.shiftKey);
  }
}
