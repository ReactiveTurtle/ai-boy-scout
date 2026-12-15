import { Component, ViewEncapsulation, computed, input } from '@angular/core';
import { marked } from 'marked';

@Component({
  selector: 'app-markdown',
  templateUrl: './markdown.components.html',
  styleUrl: './markdown.components.scss',
  encapsulation: ViewEncapsulation.None,
})
export class MarkdownComponent {
  readonly source = input.required<string>();
  // Angular sanitizes this string at the innerHTML binding. Never mark LLM Markdown as trusted HTML.
  readonly html = computed(() => marked.parse(this.source(), { async: false, gfm: true }));
}
