export interface TaskGitSnapshotModel {
  state: 'Ready' | 'NoDirectory' | 'MissingDirectory' | 'NotGit' | 'WrongRepository' | 'ProjectCheckout' | 'NotWorktree' | 'ChangedDuringRead' | 'Unavailable';
  message: string | null;
  worktreePath: string | null;
  branch: string | null;
  detached: boolean;
  isDirty: boolean;
  hasConflicts: boolean;
  operation: 'Rebase' | 'Merge' | 'CherryPick' | 'Revert' | null;
  originBaseRef: string | null;
  ahead: number | null;
  behind: number | null;
  originFetchedAt: string | null;
  originError: string | null;
  observedAt: string;
}

export interface TaskGitModel {
  snapshot: TaskGitSnapshotModel | null;
  busy: boolean;
  fetching: boolean;
  error: string | null;
}
