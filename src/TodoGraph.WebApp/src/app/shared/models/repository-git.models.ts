import { TaskDiffSnapshotModel } from '../git-diff/entities/task-diff.model';

export interface RepositoryWorktreeModel {
  path: string;
  exists: boolean;
  head: string | null;
  branch: string | null;
  isMainWorktree: boolean;
  locked: boolean;
  prunable: boolean;
  summary?: WorktreeSummaryModel;
}
export interface WorktreeSummaryModel {
  state: string; message: string | null; accessible: boolean | null; isDirty: boolean | null; changedFileCount: number | null;
  hasConflicts: boolean | null; upstream: string | null; upstreamState: 'Ready' | 'None' | 'Missing' | 'Detached' | 'Unborn' | 'Unknown';
  ahead: number | null; behind: number | null; lastCommitAt: string | null; observedAt: string;
}
export interface RepositoryWorktreesModel { repositoryPath: string; observedAt: string; worktrees: RepositoryWorktreeModel[]; canOpenFolder?: boolean; }
export interface WorktreeStatusModel {
  state: string; message: string | null; worktreePath: string | null; branch: string | null; detached: boolean;
  isDirty: boolean; hasConflicts: boolean; operation: string | null; originBaseRef: string | null;
  ahead: number | null; behind: number | null; originFetchedAt: string | null; originError: string | null; observedAt: string;
}
export type RepositoryDiffModel = TaskDiffSnapshotModel;
