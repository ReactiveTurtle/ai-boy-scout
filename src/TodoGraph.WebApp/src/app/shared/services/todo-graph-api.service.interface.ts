import { InjectionToken } from '@angular/core';
import { ChooseManualRouteModel } from '../models/todo-graph.models';
import { TaskSupplementModel, TaskSupplementPageModel } from '../models/task-supplement.models';
import { TaskObservationPageModel } from '../models/task-observation.models';
import { TaskAnalysisModel, TaskAnalysisPageModel, TaskAnalysisDetailModel, TaskAnalysisNotesModel } from '../models/task-analysis.models';
import { ContinueStageModel, ProcessStageWorkflowModel, ArtifactDocumentTypeModel, MarkdownCommentAnchorModel, ProcessVersionModel, ProcessVersionDocumentModel, TaskTimelinePageModel } from '../models/todo-graph.models';
import {
  CreateProcessModel,
  ArtifactCommentModel,
  CreateProjectTaskModel,
  UpdateProjectTaskModel,
  GitLabReviewTaskModel,
  ProcessBackwardLinkModel,
  OpenCodeInboxItemModel,
  InboxFeedModel,
  OpenCodePermissionReply,
  OpenCodeModelModel,
  ProcessModel,
  ProcessRunModel,
  ProcessRefreshMode,
  ProcessInboxDetailsModel,
  ProcessRunAgentActivityModel,
  ProjectModel,
  ProjectTaskModel,
  SetProcessProfileModel,
  SetStageModelOverrideModel,
} from '../models/todo-graph.models';

export interface TodoGraphApiServiceInterface {
  getTaskAnalyses(projectId: string, taskId: string, before: number | null): Promise<TaskAnalysisPageModel>;
  getTaskAnalysis(projectId: string, taskId: string, id: number): Promise<TaskAnalysisDetailModel>;
  getTaskAnalysisHistory(projectId: string, taskId: string, id: number, page: number): Promise<import('../models/task-analysis.models').TaskAnalysisHistoryResource>;
  requestTaskAnalysis(projectId: string, taskId: string, requestId: string, comment: string | null, images?: readonly File[]): Promise<TaskAnalysisModel>;
  continueTaskAnalysis(projectId: string, taskId: string, sourceId: number, requestId: string): Promise<TaskAnalysisModel>;
  controlTaskAnalysis(projectId: string, taskId: string, id: number, action: 'pause' | 'resume' | 'enable-parallel', requestId: string, expectedRevision: number): Promise<TaskAnalysisModel>;
  getTaskAnalysisNotes(projectId: string, taskId: string, id: number, after: number | null, completionOrder?: boolean): Promise<TaskAnalysisNotesModel>;
  getTaskSupplements(projectId: string, taskId: string, before: number | null): Promise<TaskSupplementPageModel>;
  getTaskObservations(projectId: string, taskId: string, before: number | null): Promise<TaskObservationPageModel>;
  retryTaskObservation(projectId: string, taskId: string, id: number): Promise<void>;
  submitTaskSupplement(projectId: string, taskId: string, requestId: string, expectedRunId: string, text: string, images?: readonly File[]): Promise<TaskSupplementModel>;
  retryTaskSupplement(projectId: string, taskId: string, id: number): Promise<void>;
  getTaskTimeline(projectId: string, taskId: string, cursor: string | null): Promise<TaskTimelinePageModel>;
  saveProcessText(processId: string, expectedRevision: number, sourceText: string, summary: string): Promise<ProcessModel>;
  validateProcessText(processId: string, expectedRevision: number, sourceText: string): Promise<void>;
  listProcessVersions(processId: string): Promise<ProcessVersionModel[]>;
  getProcessVersion(processId: string, revision: number): Promise<ProcessVersionDocumentModel>;
  createProcessFromTemplate(): Promise<ProcessModel>;
  setStageBehavior(processId: string, blockId: string, stageId: string, completionCriteria: string | null, workflow: ProcessStageWorkflowModel | null): Promise<ProcessModel>;
  continueStage(projectId: string, taskId: string, request: ContinueStageModel): Promise<ProcessRunModel>;
  listInboxItems(): Promise<InboxFeedModel>;
  markInboxNotificationRead(id: string): Promise<void>;
  replyToInboxSession(id: string, text: string): Promise<void>;
  getProcessInboxDetails(requestId: string): Promise<ProcessInboxDetailsModel>;
  replyToProcessInbox(requestId: string, response: string, images?: readonly File[]): Promise<ProcessRunModel>;
  reformulateProcessInbox(requestId: string): Promise<ProcessRunModel>;
  continueProcessInbox(requestId: string, request: ContinueStageModel, images?: readonly File[]): Promise<ProcessRunModel>;
  chooseManualRoute(projectId: string, taskId: string, request: ChooseManualRouteModel): Promise<ProcessRunModel>;
  replyToInboxPermission(requestId: string, reply: OpenCodePermissionReply): Promise<void>;
  replyToInboxQuestion(requestId: string, answers: string[][], images?: readonly File[]): Promise<void>;
  rejectInboxQuestion(requestId: string): Promise<void>;
  getGitLabReview(projectId: string, taskId: string): Promise<GitLabReviewTaskModel | null>;
  listProjects(): Promise<ProjectModel[]>;
  chooseProjectFolder(): Promise<string | null>;
  createProject(name: string, fullPath: string): Promise<ProjectModel>;
  listTasks(projectId: string): Promise<ProjectTaskModel[]>;
  listArchivedTasks(projectId: string): Promise<ProjectTaskModel[]>;
  getTask(projectId: string, taskId: string): Promise<ProjectTaskModel | null>;
  setTaskArchived(projectId: string, taskId: string, archived: boolean): Promise<ProjectTaskModel>;
  updateTaskDescription(projectId: string, taskId: string, request: UpdateProjectTaskModel): Promise<ProjectTaskModel>;
  createTask(projectId: string, request: CreateProjectTaskModel): Promise<ProjectTaskModel>;
  listProcesses(): Promise<ProcessModel[]>;
  deleteProcess(processId: string): Promise<void>;
  listOpenCodeModels(): Promise<OpenCodeModelModel[]>;
  createProcess(request: CreateProcessModel): Promise<ProcessModel>;
  getProcess(processId: string): Promise<ProcessModel | null>;
  renameProcess(processId: string, name: string): Promise<ProcessModel>;
  setProcessProfile(processId: string, request: SetProcessProfileModel): Promise<ProcessModel>;
  addBlock(processId: string, initialStageInstructions: string): Promise<ProcessModel>;
  removeBlock(processId: string, blockId: string): Promise<ProcessModel>;
  reorderBlocks(processId: string, blockIds: string[]): Promise<ProcessModel>;
  addStage(processId: string, blockId: string, title: string, instructions: string): Promise<ProcessModel>;
  updateStage(processId: string, blockId: string, stageId: string, title: string, instructions: string): Promise<ProcessModel>;
  removeStage(processId: string, blockId: string, stageId: string): Promise<ProcessModel>;
  reorderStages(processId: string, blockId: string, stageIds: string[]): Promise<ProcessModel>;
  setStageModelOverride(processId: string, blockId: string, stageId: string, model: string | null, variant: string | null): Promise<ProcessModel>;
  setBackwardLink(processId: string, blockId: string, stageId: string, link: ProcessBackwardLinkModel): Promise<ProcessModel>;
  removeBackwardLink(processId: string, blockId: string, stageId: string): Promise<ProcessModel>;
  startProcessRun(projectId: string, taskId: string, processId: string): Promise<ProcessRunModel>;
  retryBlockedProcessRunStage(projectId: string, taskId: string): Promise<ProcessRunModel>;
  requestStageResult(projectId: string, taskId: string, expectedRunId: string, executionId: string, expectedResumeLogSequence: number | null): Promise<ProcessRunModel>;
  changeStageModel(projectId: string, taskId: string, expectedRunId: string, executionId: string, expectedResumeLogSequence: number | null, model: string, variant: string | null): Promise<ProcessRunModel>;
  getProcessRun(projectId: string, taskId: string): Promise<ProcessRunModel | null>;
  getAgentActivity(projectId: string, taskId: string): Promise<ProcessRunAgentActivityModel>;
  submitUserResponse(projectId: string, taskId: string, response: string): Promise<ProcessRunModel>;
  requestUserPromptReformulation(projectId: string, taskId: string): Promise<ProcessRunModel>;
  stopProcessRun(projectId: string, taskId: string): Promise<ProcessRunModel>;
  resumeProcessRun(projectId: string, taskId: string, expectedRunId: string, expectedStopLogSequence: number): Promise<ProcessRunModel>;
  refreshProcessRun(projectId: string, taskId: string, expectedRunId: string, mode: ProcessRefreshMode): Promise<ProcessRunModel>;
  continueProcessRefresh(projectId: string, taskId: string, expectedRunId: string, expectedRefreshId: number): Promise<ProcessRunModel>;
  restartProcessRefresh(projectId: string, taskId: string, expectedRunId: string, expectedRefreshId: number): Promise<ProcessRunModel>;
  switchProcessRun(projectId: string, taskId: string, expectedRunId: string, processId: string): Promise<ProcessRunModel>;
  listProcessRunHistory(projectId: string, taskId: string): Promise<ProcessRunModel[]>;
  listArtifactComments(projectId: string, taskId: string, runId: string): Promise<ArtifactCommentModel[]>;
  addArtifactComment(projectId: string, taskId: string, runId: string, artifactId: string, text: string, anchor: MarkdownCommentAnchorModel | null, images?: readonly File[]): Promise<ArtifactCommentModel>;
  adoptDocument(projectId: string, taskId: string, runId: string, artifactId: string, documentType: ArtifactDocumentTypeModel): Promise<ProcessRunModel>;
  setArtifactRole(projectId: string, taskId: string, runId: string | null, id: string, role: ArtifactRoleModel | null, expectedRole: ArtifactRoleModel | null): Promise<void>;
  submitArtifactReview(projectId: string, taskId: string, runId: string, stageExecutionId: string, commentIds: string[]): Promise<ProcessRunModel>;
}

export const TODO_GRAPH_API = new InjectionToken<TodoGraphApiServiceInterface>('TODO_GRAPH_API');
import { ArtifactRoleModel } from '../models/todo-graph.models';
