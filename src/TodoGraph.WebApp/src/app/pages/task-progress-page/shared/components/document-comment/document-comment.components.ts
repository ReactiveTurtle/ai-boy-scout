import { Component, input, output } from '@angular/core';
import type { ArtifactReviewCommentViewModel } from '../artifact-review/artifact-review.components';
import { CommentResponseComponent } from '../comment-response/comment-response.components';
import { TaskImageListComponent } from '../../../../../shared/components/task-image-list/task-image-list.component';

@Component({ selector: 'app-document-comment', imports: [CommentResponseComponent, TaskImageListComponent], templateUrl: './document-comment.components.html', styleUrl: './document-comment.components.scss' })
export class DocumentCommentComponent {
  readonly comment = input.required<ArtifactReviewCommentViewModel>();
  readonly readOnly = input(false);
  readonly busy = input(false);
  readonly selectComment = output<{ id: string; selected: boolean }>();
  readonly openReport = output<string>();
}
