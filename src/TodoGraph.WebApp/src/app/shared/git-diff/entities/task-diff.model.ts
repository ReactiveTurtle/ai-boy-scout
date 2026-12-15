// Shared Git snapshot contract. The legacy Task prefix is retained for source compatibility.
export interface TaskDiffVersionModel { id: string; kind: 'ContentFingerprint' | 'MetadataOnly'; }

export interface TaskDiffFileModel {
  id: string;
  path: string;
  oldPath: string | null;
  status: 'Added' | 'Deleted' | 'Renamed' | 'Copied' | 'TypeChanged' | 'Conflicted' | 'Modified';
  source: 'Tracked' | 'Untracked';
  kind: 'Text' | 'Binary' | 'Unavailable';
  message: string | null;
  patch: string | null;
  version?: TaskDiffVersionModel | null;
}

export interface TaskDiffSnapshotModel {
  comparison?: 'Base' | 'Staged' | 'Unstaged';
  state: string;
  message: string | null;
  warning: string | null;
  baseRef: string | null;
  baseCommit: string | null;
  originFetchedAt: string | null;
  capturedAt: string;
  files: TaskDiffFileModel[];
  version?: TaskDiffVersionModel | null;
}

export interface TaskDiffModel {
  snapshot: TaskDiffSnapshotModel | null;
  selectedId: string | null;
  busy: boolean;
  fetching: boolean;
  stale: boolean;
  error: string | null;
  feedStart: number;
  feedCount: number;
}
