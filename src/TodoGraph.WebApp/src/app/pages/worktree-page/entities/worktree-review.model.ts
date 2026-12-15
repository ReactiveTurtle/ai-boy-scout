import { TaskDiffVersionModel } from '../../../shared/git-diff/entities/task-diff.model';
export interface ReviewLine { side: 'Old' | 'New'; number: number; endNumber?: number | null; }
export interface ReviewTarget {
  observedAt: string; comparison: 'Staged' | 'Unstaged' | 'Parent'; baseRef: string; baseCommit: string | null; snapshotVersion: TaskDiffVersionModel;
  fileId: string; path: string; oldPath: string | null; status: string; source: string; fileKind: string; limitation: string | null;
  fileVersion: TaskDiffVersionModel; line: (ReviewLine & { text: string }) | null;
}
export interface ReviewReply { sequence: number; jobId: string; commentId: string; status: string; reply: string | null; error: string | null; chatId: string | null; completedAt: string | null; }
export interface WorktreeComment { id: string; text: string; createdAt: string; resolved: boolean; revision: number; target: ReviewTarget; latestReply: ReviewReply | null; }
export interface ReviewJob { id: string; status: string; model: string; createdAt: string; completedAt: string | null; total: number; completed: number; failed: number; needsAttention: number; }
export interface ReviewState { items: WorktreeComment[]; nextBefore: number | null; openCount: number; totalCount: number; activeJob: ReviewJob | null; latestJob: ReviewJob | null; }
export interface ReviewDetail { comment: WorktreeComment; patch: string | null; }
export interface ReplyPage { items: ReviewReply[]; nextBefore: number | null; }
export interface AddReviewComment { requestId: string; directory: string; comparison: 'Staged' | 'Unstaged' | 'Parent'; fileId: string; expectedVersion: TaskDiffVersionModel; text: string; line?: ReviewLine; }
export interface StartReview { requestId: string; directory: string; model: string; variant: string | null; }
export interface StartCommentReview { requestId: string; expectedRevision: number; model: string; variant: string | null; }
export interface CommentActionRequest { requestId: string; action: 'Reply' | 'Reject' | 'Accept'; expectedRevision: number; replySequence: number; text: string; model: string; variant: string | null; expectedRunId: string | null; }
export interface CommentExecution { id: number; requestId: string; status: string; revision: number; error: string | null; result: { outcome: string; summary: string; evidence: string } | null; }
export interface CommentAction { request: CommentActionRequest; createdAt: string; error: string | null; replyText: string; receipt: { id?: number; requestId: string } | null; execution: CommentExecution | null; }
export interface CommentDiscussion { items: CommentAction[]; runId: string | null; }
export interface DecideComment { requestId: string; expectedRevision: number; resolved: boolean; }
export interface ReviewReceipt { jobId: string; requestId: string; commentIds: string[]; createdAt: string; }
export interface DecisionReceipt { commentId: string; requestId: string; resolved: boolean; revision: number; }
export interface ReviewDraft { directory: string; comparison: 'Staged' | 'Unstaged'; path: string; fileId: string; version: TaskDiffVersionModel; text: string; line: (ReviewLine & { text: string }) | null; }
export type PendingReviewMutation = { kind: 'comment'; request: AddReviewComment } | { kind: 'job'; request: StartReview } | { kind: 'comment-job'; id: string; request: StartCommentReview } | { kind: 'decision'; id: string; request: DecideComment };
