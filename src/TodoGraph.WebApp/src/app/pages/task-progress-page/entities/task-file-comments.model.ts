import { TaskDiffFileModel, TaskDiffVersionModel } from './task-diff.model';

export interface TaskFileCommentLineModel { side: 'Old' | 'New'; number: number; }
export interface TaskFileCommentLineContextModel extends TaskFileCommentLineModel { text: string; }

export interface TaskFileCommentTargetModel {
  runId: string | null; observedAt: string; baseRef: string; baseCommit: string; snapshotVersion: TaskDiffVersionModel;
  fileId: string; path: string; oldPath: string | null; status: TaskDiffFileModel['status']; source: TaskDiffFileModel['source'];
  fileKind: TaskDiffFileModel['kind']; limitation: string | null; fileVersion: TaskDiffVersionModel;
  line?: TaskFileCommentLineContextModel | null;
}
export interface TaskFileCommentModel { id: string; text: string; createdAt: string; target: TaskFileCommentTargetModel; }
export interface TaskFileCommentDetailModel extends TaskFileCommentModel { patch: string | null; }
export interface TaskFileCommentPageModel { items: TaskFileCommentModel[]; nextBefore: number | null; }
export interface SubmitTaskFileCommentModel {
  requestId: string; expectedRunId: string | null; fileId: string; expectedVersion: TaskDiffVersionModel; text: string;
  line?: TaskFileCommentLineModel | null;
}
export interface TaskFileCommentDraftModel {
  path: string; fileId: string; fileKind: TaskDiffFileModel['kind']; limitation: string | null;
  version: TaskDiffVersionModel; runId: string | null; text: string;
  line?: TaskFileCommentLineContextModel | null;
}
export interface PendingTaskFileCommentModel { request: SubmitTaskFileCommentModel; draft: TaskFileCommentDraftModel; }
export interface TaskFileCommentsModel {
  items: TaskFileCommentModel[]; nextBefore: number | null; loaded: boolean; loading: boolean;
  historyOpen: boolean; filter: string | null; historyError: string | null;
  draft: TaskFileCommentDraftModel | null; pending: PendingTaskFileCommentModel | null; sending: boolean;
  requiresRebind: boolean; error: string | null; notice: string | null;
}
