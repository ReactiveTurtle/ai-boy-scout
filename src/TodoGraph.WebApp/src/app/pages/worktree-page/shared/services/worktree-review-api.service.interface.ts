import { InjectionToken } from '@angular/core';
import { OpenCodeModelModel } from '../../../../shared/models/todo-graph.models';
import { AddReviewComment, DecideComment, DecisionReceipt, ReplyPage, ReviewDetail, ReviewReceipt, ReviewState, StartReview, StartCommentReview } from '../../entities/worktree-review.model';
import { CommentActionRequest, CommentDiscussion, CommentExecution } from '../../entities/worktree-review.model';
import { CommentLineRelevance } from '../../../../shared/git-diff/entities/comment-line-relevance';
import { WorktreeComment } from '../../entities/worktree-review.model';
export interface WorktreeReviewApiServiceInterface {
  read(projectId: string, directory: string, before: number | null): Promise<ReviewState>;
  add(projectId: string, request: AddReviewComment): Promise<ReviewDetail>;
  detail(projectId: string, id: string): Promise<ReviewDetail>;
  replies(projectId: string, id: string, before: number | null): Promise<ReplyPage>;
  decide(projectId: string, id: string, request: DecideComment): Promise<DecisionReceipt>;
  start(projectId: string, request: StartReview): Promise<ReviewReceipt>;
  startComment(projectId: string, id: string, request: StartCommentReview): Promise<ReviewReceipt>;
  discussion(projectId: string, id: string, directory: string): Promise<CommentDiscussion>;
  commentAction(projectId: string, id: string, request: CommentActionRequest): Promise<unknown>;
  controlCommentExecution(projectId: string, id: number, request: { requestId: string; action: string; expectedRevision: number }): Promise<CommentExecution>;
  models(): Promise<OpenCodeModelModel[]>;
  lineRelevance(projectId: string, directory: string, comments: WorktreeComment[]): Promise<Record<string, CommentLineRelevance>>;
}
export const WORKTREE_REVIEW_API = new InjectionToken<WorktreeReviewApiServiceInterface>('WORKTREE_REVIEW_API');
