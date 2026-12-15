export interface ProjectModel {
  id: string;
  name: string;
  fullPath: string;
}

export interface ProjectTaskModel {
  id: string;
  projectId: string;
  title: string | null;
  description: string;
  initialDescription: string;
  taskNumber: string | null;
  parentBranch: string | null;
  worktreePath: string | null;
  worktreeBranch: string | null;
  gitLabMergeRequestUrl: string | null;
  isArchived: boolean;
  updatedAt: string | null;
  images: ProjectTaskImageModel[];
}

export interface ProjectTaskImageModel {
  role?: ArtifactRoleModel | null;
  id: string;
  fileName: string;
  contentType: string;
}

export interface ProjectTaskImageViewModel {
  role?: ArtifactRoleModel | null;
  id: string;
  fileName: string;
  url: string;
}

export type OpenCodeInboxItemKind = 'Permission' | 'Question' | 'ProcessState' | 'Notification';
export type OpenCodePermissionReply = 'once' | 'always' | 'reject';

export interface OpenCodeInboxItemModel {
  id: string;
  kind: OpenCodeInboxItemKind;
  sessionId: string;
  sessionTitle: string;
  projectDirectory: string;
  projectId: string | null;
  projectTaskId: string | null;
  workspaceId?: string | null;
  processRunId: string | null;
  taskTitle: string | null;
  taskNumber: string | null;
  permission: OpenCodePermissionRequestModel | null;
  question: OpenCodeQuestionRequestModel | null;
  userPrompt: string | null;
  processStatus: ProcessRunStatus | null;
  processError: string | null;
  notification?: InboxNotificationModel | null;
  sessionCompletion?: InboxSessionCompletionModel | null;
}

export interface InboxSessionCompletionModel {
  outcome: 'succeeded' | 'failed' | 'interrupted';
  completedAt: string;
  fullMessage: string | null;
  replyText: string | null;
  replyStatus: 'Available' | 'Pending' | 'Sent' | 'Unavailable';
}

export interface InboxNotificationModel {
  id: string;
  sequence: number;
  source: string;
  externalId: string;
  title: string;
  message: string;
  sessionId: string | null;
  createdAt: string;
  readAt: string | null;
}

export interface InboxFeedModel {
  items: OpenCodeInboxItemModel[];
  sourceErrors: string[];
}

export interface OpenCodeQuestionDraftModel {
  currentQuestionIndex: number;
  selectedAnswers: string[][];
  customAnswers: string[];
}

export interface OpenCodePermissionRequestModel {
  id: string;
  sessionID: string;
  permission: string;
  patterns: string[];
  metadata: Record<string, unknown>;
  always: string[];
  tool: OpenCodeToolCallModel;
}

export interface OpenCodeQuestionRequestModel {
  id: string;
  sessionID: string;
  questions: OpenCodeQuestionModel[];
  tool: OpenCodeToolCallModel | null;
}

export interface OpenCodeQuestionModel {
  question: string;
  header: string;
  options: OpenCodeQuestionOptionModel[];
  multiple: boolean;
  custom: boolean;
}

export interface OpenCodeQuestionOptionModel {
  label: string;
  description: string;
}

export interface OpenCodeToolCallModel {
  messageID: string;
  callID: string;
}

export interface ProcessModel {
  startStageId?: string | null;
  definitionRevision: number;
  sourceText: string;
  instructionBudgetBytes: number;
  maxStageInstructionBytes: number;
  id: string;
  name: string;
  isBuiltInDefault: boolean;
  openCodeModel: string | null;
  openCodeVariant: string | null;
  openCodePrompt: string | null;
  blocks: ProcessBlockModel[];
}

export interface OpenCodeModelModel {
  id: string;
  providerId: string;
  name: string;
  variants: string[];
}

export interface ProcessVersionModel {
  revision: number;
  createdAt: string;
  origin: string;
  summary: string;
  sessionId: string | null;
}

export interface ProcessVersionDocumentModel {
  version: ProcessVersionModel;
  sourceText: string;
}

export interface ProcessBlockModel {
  id: string;
  position: number;
  stages: ProcessStageModel[];
}

export interface ProcessStageModel {
  rules: ProcessStageRuleModel[];
  completionCriteria: string | null;
  workflow: ProcessStageWorkflowModel | null;
  id: string;
  position: number;
  role: 'Standard' | 'WorktreeSetup' | 'GitLabReviewFix' | 'GitLabReviewCommit';
  title: string;
  instructions: string;
  beforeInstructions?: string | null;
  afterInstructions?: string | null;
  openCodeModelOverride: string | null;
  openCodeVariantOverride: string | null;
  backwardLink: ProcessBackwardLinkModel | null;
}

export interface ProcessStageRuleModel { id: string; instruction: string; }

export interface ProcessBackwardLinkModel {
  targetStageId: string;
  maxRepeats: number;
}

export type ProcessRunStatus = 'Running' | 'WaitingForUser' | 'WaitingForGitLabReview' | 'Completed' | 'Blocked' | 'Stopping' | 'Stopped' | 'Superseded';
export type ProcessRunLogKind = 'StageConclusion' | 'RepeatReason' | 'UserComment' | 'GitLabComment' | 'UserPromptReformulationRequested' | 'ProcessStopRequested' | 'ProcessStopped' | 'StageAssessment' | 'StageResultRequested' | 'StageModelChanged' | 'ProcessResumed' | 'ProcessRefreshed' | 'StageAutoContinuationRequested' | 'StageAutoResultRequested' | 'TaskSupplementRecorded' | 'TaskSupplementApplied' | 'ManualRouteRequested' | 'ManualRouteAuthorized' | 'ManualRouteSelected' | 'StageArrived' | 'StageAfterRequested' | 'StageAfterCompleted';

export interface ProcessStageWorkflowModel {
  selection?: 'Manual' | null;
  routing?: 'Conditions' | 'OutgoingCount' | null;
  requiresApproval?: boolean | null;
  transitions: { id: string; label?: string | null; targetStageId: string | null; requiresCompletion?: boolean | null; condition?: string | null; requiresApproval?: boolean | null;
    beforeTargetInstructions?: string | null; afterSourceInstructions?: string | null }[];
  fields: { id: string; label: string; kind: 'Text' | 'Multiline' | 'Checkbox'; required: boolean }[];
  actions: { id: string; label: string; isApproval: boolean; feedbackDocumentType?: 'Requirements' | 'EngineeringDecisions' | null; approvalTransitionId?: string | null }[];
}
export interface ContinueStageModel {
  expectedRunId: string;
  executionId: string;
  interactionId: string;
  actionId: string;
  values: Record<string, string>;
  artifactIds: string[];
}
export interface ChooseManualRouteModel {
  expectedRunId: string;
  executionId: string;
  interactionId: string;
  transitionId: string;
  actionId: string | null;
  values: Record<string, string>;
  artifactIds: string[];
}

export interface ProcessRunStageExecutionModel {
  executionId: string;
  blockId: string;
  stageId: string;
  stagePosition?: string;
  stageTitle?: string;
  sequence: number;
  executionNumber: number;
  chatUrl: string | null;
  timing: ProcessStageTimingModel | null;
}

export interface ProcessStageTimingModel {
  startedAt: string;
  updatedAt: string;
  processingMilliseconds: number;
  waitingMilliseconds: number;
  state: 'Processing' | 'Waiting' | 'Paused' | 'Finished';
}

export interface ProcessRunLogEntryModel {
  sequence: number;
  stageExecutionId: string;
  stageId: string;
  executionNumber: number;
  kind: ProcessRunLogKind;
  text: string;
}

export interface ProcessRunModel {
  isWaitingForRoute?: boolean;
  definitionRevision: number | null;
  refreshTargetVersion: { processId: string; processName: string; definitionRevision: number } | null;
  refresh?: ProcessRefreshOperationModel | null;
  canChangeStageModel: boolean;
  currentStageModel: string | null;
  currentStageVariant: string | null;
  canRequestStageResult: boolean;
  currentStageResumeLogSequence: number | null;
  pendingInteractionId: string | null;
  currentInboxForm?: Pick<ProcessStageWorkflowModel, 'fields' | 'actions' | 'requiresApproval'> | null;
  currentWaitRequestId?: string | null;
  currentStageCompletionCriteria: string | null;
  currentStageWorkflow: ProcessStageWorkflowModel | null;
  currentStagePhase?: 'After' | null;
  workingDirectory: string | null;
  hasProcessChanges: boolean;
  id: string;
  projectTaskId: string;
  processId: string;
  processName: string;
  status: ProcessRunStatus;
  currentBlockId: string | null;
  currentStageId: string | null;
  currentStageExecutionId: string | null;
  currentArtifactId: string | null;
  currentUserPrompt: string | null;
  pendingUserResponse: string | null;
  error: string | null;
  title: string | null;
  description: string;
  gitLabMergeRequestUrl: string | null;
  currentGitLabDiscussionId: string | null;
  currentGitLabDiscussionThroughSequence: number | null;
  stageExecutions: ProcessRunStageExecutionModel[];
  taskLog: ProcessRunLogEntryModel[];
  artifacts: ProcessArtifactModel[];
  stages: ProcessRunStageModel[];
}

export type ProcessRefreshMode = 'MatchingStage' | 'Ai';

export interface ProcessRefreshOperationModel {
  id: number;
  projectId: string;
  projectTaskId: string;
  runId: string;
  status: 'Queued' | 'Assessing' | 'Completed' | 'Failed' | 'Interrupted';
  mode: ProcessRefreshMode;
  isActive: boolean;
  canContinue: boolean;
  sessionId: string | null;
  chatUrl: string | null;
  error: string | null;
  startedAt: string | null;
  progress?: ProcessRefreshProgressModel | null;
  timing?: ProcessStageTimingModel | null;
}

export interface ProcessRefreshProgressModel {
  phase: 'Preparing' | 'Source' | 'Synthesis' | 'Decision' | 'Applying';
  round: number;
  totalsFinal: boolean;
  plannedSubagents: number;
  completedSubagents: number;
  activeSubagents: number;
  plannedSessions: number;
  createdSessions: number;
  phaseTotal: number;
  phaseCompleted: number;
}

export interface ProcessRunStageModel {
  stageId: string;
  position: string;
  title: string;
}

export interface TaskTimelineEntryModel {
  id: string;
  runSequence: number;
  runId: string;
  processId: string;
  processName: string;
  kind: 'ProcessStarted' | 'ProcessUpdated' | 'ProcessSwitched' | 'HistoricalRun' | 'StageExecution' | 'Unassigned' | 'ProcessRefresh';
  occurredAt: string | null;
  previousRunId: string | null;
  historical: boolean;
  current: boolean;
  execution: ProcessRunStageExecutionModel | null;
  artifacts: { artifact: ProcessArtifactModel; sourceName: string | null; sourceKind: ProcessArtifactKind | null; isReplaced: boolean }[];
  decisions: ProcessRunLogEntryModel[];
  refresh?: ProcessRefreshOperationModel | null;
  position?: number;
}

export interface TaskTimelineTimingModel {
  asOf: string;
  processingMilliseconds: number;
  waitingMilliseconds: number;
  measuredExecutions: number;
  unmeasuredExecutions: number;
  measuredRefreshes?: number;
  unmeasuredRefreshes?: number;
}

export interface TaskTimelinePageModel {
  items: TaskTimelineEntryModel[];
  nextCursor: string | null;
  timing: TaskTimelineTimingModel;
}

export interface ProcessInboxDetailsModel {
  run: ProcessRunModel;
  comments: ArtifactCommentModel[];
}

export type ProcessArtifactKind = 'GitLabReviewComment' | 'GitLabReviewDecision' | 'Worktree' | 'WorkingDirectory' | 'Markdown' | 'Image';
export type ProcessArtifactStatus = 'Pending' | 'Processing' | 'Processed' | 'Error';

export interface ProcessArtifactModel {
  role?: ArtifactRoleModel | null;
  documentType: ArtifactDocumentTypeModel | null;
  reviewDetails: ReviewArtifactDetailsModel | null;
  id: string;
  kind: ProcessArtifactKind;
  name: string;
  contentType: string;
  content: string;
  sourceSystem: string | null;
  sourceId: string | null;
  sourceGroupId: string | null;
  authorUserId: number | null;
  stageExecutionId: string | null;
  sourceArtifactId: string | null;
  status: ProcessArtifactStatus;
  createdAt: string;
  completedAt: string | null;
}

export type ArtifactDocumentTypeModel = 'Requirements' | 'EngineeringDecisions' | 'Supporting' | 'ReviewFeedback' | 'ReviewResolution';
export type ArtifactRoleModel = 'Reference' | 'Result' | 'Material';
export interface ReviewCommentResponseModel { commentId: string; outcome: 'Planned' | 'Addressed' | 'Rejected' | 'NeedsClarification'; explanation: string; evidence: string; prevention: string; }
export interface ReviewArtifactDetailsModel { commentIds: string[]; responses: ReviewCommentResponseModel[]; }
export interface MarkdownCommentAnchorModel { startLine: number; endLine: number; quotedText: string; }

export interface ArtifactCommentModel {
  images?: { id: string; fileName: string }[];
  anchor: MarkdownCommentAnchorModel | null;
  id: string;
  artifactId: string;
  text: string;
  createdAt: string;
}

export interface CreateProjectTaskModel {
  description: string;
  images: File[];
}

export interface UpdateProjectTaskModel {
  description: string;
  additionalImages?: readonly File[];
}

export interface CreateProcessModel {
  name: string;
  initialStageInstructions: string;
}

export interface SetProcessProfileModel {
  model: string;
  variant: string | null;
  prompt: string;
}

export interface SetStageModelOverrideModel {
  model: string | null;
  variant: string | null;
}

export type GitLabMergeRequestState = 'Opened' | 'Merged' | 'Closed';
export type GitLabReviewThreadStatus = 'New' | 'Processing' | 'WaitingForUserReply' | 'WaitingForGitLabResolution' | 'Resolved' | 'Error';
export type GitLabReviewEntryKind = 'ReviewerComment' | 'UserReply' | 'OpenCodeDecision' | 'ProcessingError';

export interface GitLabReviewTaskModel {
  mergeRequestUrl: string;
  mergeRequestState: GitLabMergeRequestState;
  approvalsRequired: number;
  approvedBy: GitLabReviewApprovedUserModel[];
  requiredApprovalsSatisfied: boolean;
  isComplete: boolean;
  lastSynchronizedAt: string;
  discussions: GitLabReviewThreadModel[];
}

export interface GitLabReviewApprovedUserModel {
  userId: number;
  username: string;
  name: string;
}

export interface GitLabReviewThreadModel {
  discussionId: string;
  status: GitLabReviewThreadStatus;
  isResolvedInGitLab: boolean;
  lastSynchronizedAt: string;
  lastProcessedSequence: number;
  log: GitLabReviewThreadEntryModel[];
}

export interface GitLabReviewThreadEntryModel {
  sequence: number;
  kind: GitLabReviewEntryKind;
  gitLabNoteId: string | null;
  authorUserId: number | null;
  text: string;
  occurredAt: string;
}
export interface OpenCodeActivityPreviewModel {
  text: string;
  isTruncated: boolean;
}

export interface ProcessRunAgentActivityModel {
  runId: string;
  stageExecutionId: string | null;
  activity: {
    recent: OpenCodeActivityPreviewModel[];
    reasoning: OpenCodeActivityPreviewModel | null;
    output: OpenCodeActivityPreviewModel | null;
    tool: { name: string; status: string; title: string | null; output: OpenCodeActivityPreviewModel | null } | null;
  } | null;
}
