import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { firstValueFrom } from 'rxjs';
import { OpenCodeModelModel } from '../../../../shared/models/todo-graph.models';
import { AddReviewComment, DecideComment, DecisionReceipt, ReplyPage, ReviewDetail, ReviewReceipt, ReviewState, StartReview, StartCommentReview } from '../../entities/worktree-review.model';
import { CommentActionRequest, CommentDiscussion, CommentExecution } from '../../entities/worktree-review.model';
import { WorktreeReviewApiServiceInterface } from './worktree-review-api.service.interface';
import { checkCommentLines, CommentLineRelevance, CommentLineSources } from '../../../../shared/git-diff/entities/comment-line-relevance';
import { WorktreeComment } from '../../entities/worktree-review.model';

@Injectable({ providedIn: 'root' })
export class WorktreeReviewApiService implements WorktreeReviewApiServiceInterface {
  private readonly http = inject(HttpClient);
  private path(projectId: string): string { return `/api/projects/${encodeURIComponent(projectId)}/git/review`; }
  read(projectId: string, directory: string, before: number | null): Promise<ReviewState> {
    return firstValueFrom(this.http.get<ReviewState>(this.path(projectId) + '/comments', { params: before === null ? { directory } : { directory, before } }));
  }
  add(projectId: string, request: AddReviewComment): Promise<ReviewDetail> { return firstValueFrom(this.http.post<ReviewDetail>(this.path(projectId) + '/comments', request)); }
  detail(projectId: string, id: string): Promise<ReviewDetail> { return firstValueFrom(this.http.get<ReviewDetail>(this.path(projectId) + '/comments/' + encodeURIComponent(id))); }
  replies(projectId: string, id: string, before: number | null): Promise<ReplyPage> {
    return firstValueFrom(this.http.get<ReplyPage>(this.path(projectId) + '/comments/' + encodeURIComponent(id) + '/replies', { params: before === null ? {} : { before } }));
  }
  decide(projectId: string, id: string, request: DecideComment): Promise<DecisionReceipt> { return firstValueFrom(this.http.post<DecisionReceipt>(this.path(projectId) + '/comments/' + encodeURIComponent(id) + '/decision', request)); }
  start(projectId: string, request: StartReview): Promise<ReviewReceipt> { return firstValueFrom(this.http.post<ReviewReceipt>(this.path(projectId) + '/jobs', request)); }
  startComment(projectId: string, id: string, request: StartCommentReview): Promise<ReviewReceipt> {
    return firstValueFrom(this.http.post<ReviewReceipt>(`/api/plugins/git-changes/projects/${encodeURIComponent(projectId)}/comments/${encodeURIComponent(id)}/review`, request));
  }
  models(): Promise<OpenCodeModelModel[]> { return firstValueFrom(this.http.get<OpenCodeModelModel[]>('/api/opencode/models')); }
  lineRelevance(projectId: string, directory: string, comments: WorktreeComment[]): Promise<Record<string, CommentLineRelevance>> {
    return checkCommentLines(comments, directory, id => this.detail(projectId, id), request => firstValueFrom(this.http.post<CommentLineSources>(`/api/plugins/git-changes/projects/${encodeURIComponent(projectId)}/line-sources`, request)));
  }
  discussion(projectId: string, id: string, directory: string): Promise<CommentDiscussion> {
    return firstValueFrom(this.http.get<CommentDiscussion>(`/api/plugins/git-changes/projects/${encodeURIComponent(projectId)}/comments/${encodeURIComponent(id)}/discussion`, { params: { directory } }));
  }
  commentAction(projectId: string, id: string, request: CommentActionRequest): Promise<unknown> {
    return firstValueFrom(this.http.post(`/api/plugins/git-changes/projects/${encodeURIComponent(projectId)}/comments/${encodeURIComponent(id)}/actions`, request));
  }
  controlCommentExecution(projectId: string, id: number, request: { requestId: string; action: string; expectedRevision: number }): Promise<CommentExecution> {
    return firstValueFrom(this.http.post<CommentExecution>(`/api/plugins/git-changes/projects/${encodeURIComponent(projectId)}/comment-executions/${id}/control`, request));
  }
}
