import { Component, input, output } from '@angular/core';
export interface CommentResponseViewModel {
  outcome: string; explanation: string; evidence: string; prevention: string; documentRootId: string;
}
@Component({ selector: 'app-comment-response', templateUrl: './comment-response.components.html', styleUrl: './comment-response.components.scss' })
export class CommentResponseComponent {
  readonly response = input.required<CommentResponseViewModel>();
  readonly openReport = output<string>();
}
