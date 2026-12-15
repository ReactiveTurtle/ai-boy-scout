export type TaskAnalysisStatus = 'Queued' | 'Capturing' | 'ChatQueued' | 'CreatingChat' | 'Analyzing' | 'Pausing' | 'Paused' | 'Completed' | 'Partial' | 'Failed';

export interface TaskAnalysisModel {
  images?: { id: string; fileName: string }[];
  id: number;
  requestId: string;
  projectId: string;
  taskId: string;
  runId: string;
  automaticCompletionRunId: string | null;
  continuationOfId?: number | null;
  cumulative?: boolean;
  projectionVersion?: number;
  executionVersion?: number;
  mode?: 'Archive' | 'HistoryNavigation';
  revision?: number;
  pauseReason?: string | null;
  activeTaskId: string | null;
  source: 'Manual' | 'Automatic';
  comment: string | null;
  status: TaskAnalysisStatus;
  createdAt: string;
  startedAt: string | null;
  completedAt: string | null;
  snapshotId: string | null;
  chatId: string | null;
  chatUrl: string | null;
  error: string | null;
}

export interface TaskAnalysisPageModel {
  limits?: { passes: number; minutes: number } | null;
  items: TaskAnalysisModel[];
  nextCursor: number | null;
}

export interface TaskAnalysisDetailModel {
  navigation?: { historyPagesSeen: number; historyPages: number; openedResources: number; completedSteps: number;
    overviewUrl: string; openedLinks: string[]; currentSummary: string | null } | null;
  progress?: { totalFiles: number; processedFiles: number; savedConclusions: number; blockedConclusions: number;
    processedCharacters: number; knownCharacters: number; unmeasuredFiles: number; budgetPasses: number; passLimit: number;
    minuteLimit: number; phase: string; canPause: boolean; canResume: boolean; projectionVersion?: number; originalCharacters?: number; currentFileId?: number | null;
    outputRepair?: { originalAnswerUrl: string; originalAnswerSha256: string; chatUrl: string | null };
    concurrencyLimit?: number; activeCalls?: number; contiguousCharacters?: number;
    activeOperations?: { passId: number; kind: string; chatUrl: string | null }[];
    estimate?: { state: string; remainingCharacters: number; remainingReviewPackets: number; estimatedSynthesisPackets: number;
      remainingLowSeconds: number | null; remainingHighSeconds: number | null; cycleRemainingSeconds: number | null;
      cycleRemainingPackets: number; samples: number; includesUnmeasuredSources: boolean; synthesisIsEstimated: boolean; estimatedCycleSeconds?: number | null } | null } | null;
  canContinue?: boolean;
  canOptimize?: boolean;
  canEnableParallel?: boolean;
  continuationId?: number | null;
  analysis: TaskAnalysisModel;
  report: string | null;
  capturedAt: string | null;
  isInterim: boolean | null;
  gaps: { source: string; status: string; reason: string }[];
  files: { analysisId: number; fileId: number; snapshotId: string; path: string; sha256: string; characters: number;
    readThrough: number; reviewStatus: 'Pending' | 'Reviewed' | 'Blocked'; reviewNote: string | null;
    projectionCharacters?: number | null; projectionSha256?: string | null; analysisThrough?: number }[];
}

export interface TaskAnalysisNoteModel {
  completionSequence?: number | null;
  id: number; kind: string; conclusion: string; blockedReason: string | null; sources: string[]; chatUrl: string | null;
  outputRepair?: { originalAnswerUrl: string; originalAnswerSha256: string; chatUrl: string | null };
}
export interface TaskAnalysisNotesModel { items: TaskAnalysisNoteModel[]; nextCursor: number | null; nextCompletionCursor?: number | null; }
export interface TaskAnalysisHistoryResource {
  url: string; links: string[];
  data: { totalExecutions: number; page: number; pages: number; nextUrl: string | null;
    transitions: { executionId: string; runId: string; title: string; sequence: number; attempt: number; fromExecutionId: string | null;
      startedAt: string | null; recordedThrough: string | null; timingState: string; wallSeconds: number | null;
      processingSeconds: number | null; waitingSeconds: number | null; materialUrl: string }[] };
}
