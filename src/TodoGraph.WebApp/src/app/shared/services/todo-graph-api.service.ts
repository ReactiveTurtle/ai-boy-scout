import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { firstValueFrom, catchError, of, throwError } from 'rxjs';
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
import { TodoGraphApiServiceInterface } from './todo-graph-api.service.interface';
import { TaskSupplementModel, TaskSupplementPageModel } from '../models/task-supplement.models';
import { TaskObservationPageModel } from '../models/task-observation.models';
import { TaskAnalysisModel, TaskAnalysisPageModel, TaskAnalysisDetailModel } from '../models/task-analysis.models';
import { ContinueStageModel, ProcessStageWorkflowModel, ArtifactDocumentTypeModel, MarkdownCommentAnchorModel, ProcessVersionModel, ProcessVersionDocumentModel, TaskTimelinePageModel } from '../models/todo-graph.models';

@Injectable({ providedIn: 'root' })
export class TodoGraphApiService implements TodoGraphApiServiceInterface {
  private readonly http = inject(HttpClient);
  private readonly apiRoot = '/api';

  getTaskAnalyses(projectId: string, taskId: string, before: number | null): Promise<TaskAnalysisPageModel> {
    return firstValueFrom(this.http.get<TaskAnalysisPageModel>(`${this.apiRoot}/projects/${projectId}/tasks/${taskId}/analyses`,
      { params: before === null ? {} : { before } }));
  }
  getTaskAnalysis(projectId: string, taskId: string, id: number): Promise<TaskAnalysisDetailModel> {
    return firstValueFrom(this.http.get<TaskAnalysisDetailModel>(`${this.apiRoot}/projects/${projectId}/tasks/${taskId}/analyses/${id}`));
  }
  getTaskAnalysisHistory(projectId: string, taskId: string, id: number, page: number): Promise<import('../models/task-analysis.models').TaskAnalysisHistoryResource> {
    return firstValueFrom(this.http.get<import('../models/task-analysis.models').TaskAnalysisHistoryResource>(`${this.apiRoot}/projects/${projectId}/tasks/${taskId}/analyses/${id}/navigation/history/${page}`));
  }
  requestTaskAnalysis(projectId: string, taskId: string, requestId: string, comment: string | null, images: readonly File[] = []): Promise<TaskAnalysisModel> {
    const payload = { requestId, comment };
    return firstValueFrom(this.http.post<TaskAnalysisModel>(`${this.apiRoot}/projects/${projectId}/tasks/${taskId}/analyses`, images.length ? this.imageReply(payload, images) : payload));
  }
  controlTaskAnalysis(projectId: string, taskId: string, id: number, action: 'pause' | 'resume' | 'enable-parallel', requestId: string, expectedRevision: number): Promise<TaskAnalysisModel> {
    return firstValueFrom(this.http.post<TaskAnalysisModel>(`/api/projects/${projectId}/tasks/${taskId}/analyses/${id}/${action}`, { requestId, expectedRevision }));
  }
  getTaskAnalysisNotes(projectId: string, taskId: string, id: number, after: number | null, completionOrder = false): Promise<import('../models/task-analysis.models').TaskAnalysisNotesModel> {
    const query = completionOrder ? `?afterCompletion=${after ?? 0}` : after === null ? '' : `?after=${after}`;
    return firstValueFrom(this.http.get<import('../models/task-analysis.models').TaskAnalysisNotesModel>(`/api/projects/${projectId}/tasks/${taskId}/analyses/${id}/notes${query}`));
  }
  continueTaskAnalysis(projectId: string, taskId: string, sourceId: number, requestId: string): Promise<TaskAnalysisModel> {
    return firstValueFrom(this.http.post<TaskAnalysisModel>(`${this.apiRoot}/projects/${projectId}/tasks/${taskId}/analyses/${sourceId}/continue`, { requestId }));
  }

  getTaskSupplements(projectId: string, taskId: string, before: number | null): Promise<TaskSupplementPageModel> {
    return firstValueFrom(this.http.get<TaskSupplementPageModel>(`${this.apiRoot}/projects/${projectId}/tasks/${taskId}/supplements`,
      { params: before === null ? {} : { before } }));
  }
  getTaskObservations(projectId: string, taskId: string, before: number | null): Promise<TaskObservationPageModel> {
    return firstValueFrom(this.http.get<TaskObservationPageModel>(`${this.apiRoot}/projects/${projectId}/tasks/${taskId}/observations`,
      { params: before === null ? {} : { before } }));
  }
  retryTaskObservation(projectId: string, taskId: string, id: number): Promise<void> {
    return firstValueFrom(this.http.post<void>(`${this.apiRoot}/projects/${projectId}/tasks/${taskId}/observations/${id}/retry`, {}));
  }
  submitTaskSupplement(projectId: string, taskId: string, requestId: string, expectedRunId: string, text: string, images: readonly File[] = []): Promise<TaskSupplementModel> {
    const payload = { requestId, expectedRunId, text, source: 'TaskChat' };
    return firstValueFrom(this.http.post<TaskSupplementModel>(`${this.apiRoot}/projects/${projectId}/tasks/${taskId}/supplements`, images.length ? this.imageReply(payload, images) : payload));
  }
  retryTaskSupplement(projectId: string, taskId: string, id: number): Promise<void> {
    return firstValueFrom(this.http.post<void>(`${this.apiRoot}/projects/${projectId}/tasks/${taskId}/supplements/${id}/retry`, {}));
  }

  getTaskTimeline(projectId: string, taskId: string, cursor: string | null): Promise<TaskTimelinePageModel> {
    return firstValueFrom(this.http.get<TaskTimelinePageModel>(`${this.apiRoot}/projects/${projectId}/tasks/${taskId}/timeline`,
      { params: { pageSize: 10, ...(cursor ? { cursor } : {}) } }));
  }

  saveProcessText(processId: string, expectedRevision: number, sourceText: string, summary: string): Promise<ProcessModel> {
    return firstValueFrom(this.http.put<ProcessModel>(`${this.apiRoot}/processes/${processId}/source`, { expectedRevision, sourceText, summary }));
  }
  validateProcessText(processId: string, expectedRevision: number, sourceText: string): Promise<void> {
    return firstValueFrom(this.http.post<void>(`${this.apiRoot}/processes/${processId}/source/validate`, { expectedRevision, sourceText }));
  }
  listProcessVersions(processId: string): Promise<ProcessVersionModel[]> {
    return firstValueFrom(this.http.get<ProcessVersionModel[]>(`${this.apiRoot}/processes/${processId}/versions`));
  }
  getProcessVersion(processId: string, revision: number): Promise<ProcessVersionDocumentModel> {
    return firstValueFrom(this.http.get<ProcessVersionDocumentModel>(`${this.apiRoot}/processes/${processId}/versions/${revision}`));
  }

  createProcessFromTemplate(): Promise<ProcessModel> {
    return firstValueFrom(this.http.post<ProcessModel>(`${this.apiRoot}/processes/from-template`, {}));
  }
  setStageBehavior(processId: string, blockId: string, stageId: string, completionCriteria: string | null, workflow: ProcessStageWorkflowModel | null): Promise<ProcessModel> {
    return firstValueFrom(this.http.put<ProcessModel>(`${this.apiRoot}/processes/${processId}/blocks/${blockId}/stages/${stageId}/behavior`, { completionCriteria, workflow }));
  }
  continueStage(projectId: string, taskId: string, request: ContinueStageModel): Promise<ProcessRunModel> {
    return firstValueFrom(this.http.post<ProcessRunModel>(`${this.apiRoot}/projects/${projectId}/tasks/${taskId}/process-run/continue`, request));
  }

  async listInboxItems(): Promise<InboxFeedModel> {
    const items = new Map<string, OpenCodeInboxItemModel>();
    const errors: string[] = [];
    const seen = new Set<number>();
    let before: number | null = null;
    do {
      const feed: InboxFeedModel & { nextNotificationsBefore: number | null } = await firstValueFrom(this.http.get<InboxFeedModel & { nextNotificationsBefore: number | null }>(`${this.apiRoot}/inbox/entries${before === null ? '' : '?before=' + before}`));
      for (const item of feed.items) items.set(item.id, item);
      errors.push(...feed.sourceErrors);
      before = feed.nextNotificationsBefore;
      if (before !== null && seen.has(before)) throw new Error('Источник Inbox повторил страницу уведомлений.');
      if (before !== null) seen.add(before);
    } while (before !== null);
    return { items: [...items.values()], sourceErrors: errors };
  }

  async markInboxNotificationRead(id: string): Promise<void> {
    await firstValueFrom(this.http.put(`${this.apiRoot}/inbox/notifications/${encodeURIComponent(id)}/read`, {}));
  }

  async replyToInboxSession(id: string, text: string): Promise<void> {
    await firstValueFrom(this.http.post(`${this.apiRoot}/inbox/notifications/${encodeURIComponent(id)}/reply`, { text }));
  }

  getProcessInboxDetails(requestId: string): Promise<ProcessInboxDetailsModel> {
    return firstValueFrom(this.http.get<ProcessInboxDetailsModel>(`${this.apiRoot}/inbox/processes/${encodeURIComponent(requestId)}`));
  }

  replyToProcessInbox(requestId: string, response: string, images: readonly File[] = []): Promise<ProcessRunModel> {
    if (images.length) return firstValueFrom(this.http.post<ProcessRunModel>(`${this.apiRoot}/inbox/processes/${encodeURIComponent(requestId)}/reply-with-images`, this.imageReply({ response }, images)));
    return firstValueFrom(this.http.post<ProcessRunModel>(`${this.apiRoot}/inbox/processes/${encodeURIComponent(requestId)}/reply`, { response }));
  }

  reformulateProcessInbox(requestId: string): Promise<ProcessRunModel> {
    return firstValueFrom(this.http.post<ProcessRunModel>(`${this.apiRoot}/inbox/processes/${encodeURIComponent(requestId)}/reformulate`, {}));
  }

  continueProcessInbox(requestId: string, request: ContinueStageModel, images: readonly File[] = []): Promise<ProcessRunModel> {
    if (images.length) return firstValueFrom(this.http.post<ProcessRunModel>(`${this.apiRoot}/inbox/processes/${encodeURIComponent(requestId)}/continue-with-images`, this.imageReply(request, images)));
    return firstValueFrom(this.http.post<ProcessRunModel>(`${this.apiRoot}/inbox/processes/${encodeURIComponent(requestId)}/continue`, request));
  }

  chooseManualRoute(projectId: string, taskId: string, request: ChooseManualRouteModel): Promise<ProcessRunModel> {
    return firstValueFrom(this.http.post<ProcessRunModel>(`${this.apiRoot}/projects/${projectId}/tasks/${taskId}/process-run/route-choice`, request));
  }

  replyToInboxPermission(requestId: string, reply: OpenCodePermissionReply): Promise<void> {
    return firstValueFrom(this.http.post<void>(`${this.apiRoot}/inbox/entries/${encodeURIComponent(requestId)}/permission`, { reply }));
  }

  replyToInboxQuestion(requestId: string, answers: string[][], images: readonly File[] = []): Promise<void> {
    if (images.length) return firstValueFrom(this.http.post<void>(`${this.apiRoot}/inbox/questions/${encodeURIComponent(requestId)}/reply-with-images`, this.imageReply({ answers }, images)));
    return firstValueFrom(this.http.post<void>(`${this.apiRoot}/inbox/entries/${encodeURIComponent(requestId)}/answer`, { answers }));
  }

  rejectInboxQuestion(requestId: string): Promise<void> {
    return firstValueFrom(this.http.post<void>(`${this.apiRoot}/inbox/entries/${encodeURIComponent(requestId)}/reject`, {}));
  }

  private imageReply(payload: unknown, images: readonly File[]): FormData {
    const form = new FormData();
    form.append('payload', JSON.stringify(payload));
    for (const image of images) form.append('images', image, image.name);
    return form;
  }

  getGitLabReview(projectId: string, taskId: string): Promise<GitLabReviewTaskModel | null> {
    return firstValueFrom(this.http.get<GitLabReviewTaskModel | null>(
      `${this.apiRoot}/projects/${projectId}/tasks/${taskId}/gitlab-review`,
    ));
  }

  listProjects(): Promise<ProjectModel[]> {
    return firstValueFrom(this.http.get<ProjectModel[]>(`${this.apiRoot}/projects`));
  }

  async chooseProjectFolder(): Promise<string | null> {
    const response = await firstValueFrom(this.http.post<{ fullPath: string } | null>(
      `${this.apiRoot}/projects/folder-picker`,
      {},
      { observe: 'response' },
    ));
    return response.body?.fullPath ?? null;
  }

  createProject(name: string, fullPath: string): Promise<ProjectModel> {
    return firstValueFrom(this.http.post<ProjectModel>(`${this.apiRoot}/projects`, { name, fullPath }));
  }

  listTasks(projectId: string): Promise<ProjectTaskModel[]> {
    return firstValueFrom(this.http.get<ProjectTaskModel[]>(`${this.apiRoot}/projects/${projectId}/tasks`));
  }

  listArchivedTasks(projectId: string): Promise<ProjectTaskModel[]> {
    return firstValueFrom(this.http.get<ProjectTaskModel[]>(`${this.apiRoot}/projects/${projectId}/tasks/archived`));
  }

  async getTask(projectId: string, taskId: string): Promise<ProjectTaskModel | null> {
    return firstValueFrom(this.http.get<ProjectTaskModel>(`${this.apiRoot}/projects/${projectId}/tasks/${taskId}`).pipe(
      catchError((error: unknown) => error instanceof HttpErrorResponse && error.status === 404 ? of(null) : throwError(() => error)),
    ));
  }

  setTaskArchived(projectId: string, taskId: string, archived: boolean): Promise<ProjectTaskModel> {
    const action = archived ? 'archive' : 'restore';
    return firstValueFrom(this.http.post<ProjectTaskModel>(`${this.apiRoot}/projects/${projectId}/tasks/${taskId}/${action}`, {}));
  }

  updateTaskDescription(projectId: string, taskId: string, request: UpdateProjectTaskModel): Promise<ProjectTaskModel> {
    const body = request.additionalImages?.length ? this.taskContextForm(request.description, request.additionalImages) : { description: request.description };
    return firstValueFrom(this.http.put<ProjectTaskModel>(`${this.apiRoot}/projects/${projectId}/tasks/${taskId}`, body));
  }

  createTask(projectId: string, request: CreateProjectTaskModel): Promise<ProjectTaskModel> {
    return firstValueFrom(this.http.post<ProjectTaskModel>(`${this.apiRoot}/projects/${projectId}/tasks`, this.taskContextForm(request.description, request.images)));
  }

  private taskContextForm(description: string, images: readonly File[]): FormData {
    const form = new FormData();
    form.append('description', description);
    for (const image of images) form.append('images', image, image.name);
    return form;
  }

  listProcesses(): Promise<ProcessModel[]> {
    return firstValueFrom(this.http.get<ProcessModel[]>(`${this.apiRoot}/processes`));
  }

  deleteProcess(processId: string): Promise<void> {
    return firstValueFrom(this.http.delete<void>(`${this.apiRoot}/processes/${processId}`));
  }

  listOpenCodeModels(): Promise<OpenCodeModelModel[]> {
    return firstValueFrom(this.http.get<OpenCodeModelModel[]>(`${this.apiRoot}/opencode/models`));
  }

  createProcess(request: CreateProcessModel): Promise<ProcessModel> {
    return firstValueFrom(this.http.post<ProcessModel>(`${this.apiRoot}/processes`, request));
  }

  async getProcess(processId: string): Promise<ProcessModel | null> {
    return firstValueFrom(
      this.http.get<ProcessModel>(`${this.apiRoot}/processes/${processId}`).pipe(
        catchError((error: unknown) => error instanceof HttpErrorResponse && error.status === 404 ? of(null) : throwError(() => error)),
      ),
    );
  }

  renameProcess(processId: string, name: string): Promise<ProcessModel> {
    return firstValueFrom(this.http.put<ProcessModel>(`${this.apiRoot}/processes/${processId}`, { name }));
  }

  setProcessProfile(processId: string, request: SetProcessProfileModel): Promise<ProcessModel> {
    return firstValueFrom(this.http.put<ProcessModel>(`${this.apiRoot}/processes/${processId}/opencode-profile`, request));
  }

  addBlock(processId: string, initialStageInstructions: string): Promise<ProcessModel> {
    return firstValueFrom(this.http.post<ProcessModel>(`${this.apiRoot}/processes/${processId}/blocks`, { initialStageInstructions }));
  }

  removeBlock(processId: string, blockId: string): Promise<ProcessModel> {
    return firstValueFrom(this.http.delete<ProcessModel>(`${this.apiRoot}/processes/${processId}/blocks/${blockId}`));
  }

  reorderBlocks(processId: string, blockIds: string[]): Promise<ProcessModel> {
    return firstValueFrom(this.http.put<ProcessModel>(`${this.apiRoot}/processes/${processId}/blocks/order`, { blockIds }));
  }

  addStage(processId: string, blockId: string, title: string, instructions: string): Promise<ProcessModel> {
    return firstValueFrom(this.http.post<ProcessModel>(`${this.apiRoot}/processes/${processId}/blocks/${blockId}/stages`, { title, instructions }));
  }

  updateStage(processId: string, blockId: string, stageId: string, title: string, instructions: string): Promise<ProcessModel> {
    return firstValueFrom(this.http.put<ProcessModel>(`${this.apiRoot}/processes/${processId}/blocks/${blockId}/stages/${stageId}`, { title, instructions }));
  }

  removeStage(processId: string, blockId: string, stageId: string): Promise<ProcessModel> {
    return firstValueFrom(this.http.delete<ProcessModel>(`${this.apiRoot}/processes/${processId}/blocks/${blockId}/stages/${stageId}`));
  }

  reorderStages(processId: string, blockId: string, stageIds: string[]): Promise<ProcessModel> {
    return firstValueFrom(this.http.put<ProcessModel>(`${this.apiRoot}/processes/${processId}/blocks/${blockId}/stages/order`, { stageIds }));
  }

  setStageModelOverride(processId: string, blockId: string, stageId: string, model: string | null, variant: string | null): Promise<ProcessModel> {
    const request: SetStageModelOverrideModel = { model, variant };
    return firstValueFrom(this.http.put<ProcessModel>(`${this.apiRoot}/processes/${processId}/blocks/${blockId}/stages/${stageId}/opencode-profile`, request));
  }

  setBackwardLink(processId: string, blockId: string, stageId: string, link: ProcessBackwardLinkModel): Promise<ProcessModel> {
    return firstValueFrom(this.http.put<ProcessModel>(`${this.apiRoot}/processes/${processId}/blocks/${blockId}/stages/${stageId}/backward-link`, link));
  }

  removeBackwardLink(processId: string, blockId: string, stageId: string): Promise<ProcessModel> {
    return firstValueFrom(this.http.delete<ProcessModel>(`${this.apiRoot}/processes/${processId}/blocks/${blockId}/stages/${stageId}/backward-link`));
  }

  startProcessRun(projectId: string, taskId: string, processId: string): Promise<ProcessRunModel> {
    return firstValueFrom(this.http.post<ProcessRunModel>(`${this.apiRoot}/projects/${projectId}/tasks/${taskId}/process-run`, { processId }));
  }

  retryBlockedProcessRunStage(projectId: string, taskId: string): Promise<ProcessRunModel> {
    return firstValueFrom(this.http.post<ProcessRunModel>(`${this.apiRoot}/projects/${projectId}/tasks/${taskId}/process-run/retry`, {}));
  }

  requestStageResult(projectId: string, taskId: string, expectedRunId: string, executionId: string, expectedResumeLogSequence: number | null): Promise<ProcessRunModel> {
    return firstValueFrom(this.http.post<ProcessRunModel>(`${this.apiRoot}/projects/${projectId}/tasks/${taskId}/process-run/request-result`, { expectedRunId, executionId, expectedResumeLogSequence }));
  }

  changeStageModel(projectId: string, taskId: string, expectedRunId: string, executionId: string, expectedResumeLogSequence: number | null, model: string, variant: string | null): Promise<ProcessRunModel> {
    return firstValueFrom(this.http.post<ProcessRunModel>(`${this.apiRoot}/projects/${projectId}/tasks/${taskId}/process-run/stage-model`, { expectedRunId, executionId, expectedResumeLogSequence, model, variant }));
  }

  async getProcessRun(projectId: string, taskId: string): Promise<ProcessRunModel | null> {
    return firstValueFrom(
      this.http.get<ProcessRunModel>(`${this.apiRoot}/projects/${projectId}/tasks/${taskId}/process-run`).pipe(
        catchError((error: unknown) => error instanceof HttpErrorResponse && error.status === 404 ? of(null) : throwError(() => error)),
      ),
    );
  }

  getAgentActivity(projectId: string, taskId: string): Promise<ProcessRunAgentActivityModel> {
    return firstValueFrom(this.http.get<ProcessRunAgentActivityModel>(
      `${this.apiRoot}/projects/${projectId}/tasks/${taskId}/process-run/agent-activity`,
    ));
  }

  stopProcessRun(projectId: string, taskId: string): Promise<ProcessRunModel> {
    return firstValueFrom(this.http.post<ProcessRunModel>(
      `${this.apiRoot}/projects/${projectId}/tasks/${taskId}/process-run/stop`, {},
    ));
  }

  resumeProcessRun(projectId: string, taskId: string, expectedRunId: string, expectedStopLogSequence: number): Promise<ProcessRunModel> {
    return firstValueFrom(this.http.post<ProcessRunModel>(
      `${this.apiRoot}/projects/${projectId}/tasks/${taskId}/process-run/resume`, { expectedRunId, expectedStopLogSequence },
    ));
  }

  refreshProcessRun(projectId: string, taskId: string, expectedRunId: string, mode: ProcessRefreshMode): Promise<ProcessRunModel> {
    return firstValueFrom(this.http.post<ProcessRunModel>(
      `${this.apiRoot}/projects/${projectId}/tasks/${taskId}/process-run/refresh`, { expectedRunId, mode },
    ));
  }

  switchProcessRun(projectId: string, taskId: string, expectedRunId: string, processId: string): Promise<ProcessRunModel> {
    return firstValueFrom(this.http.post<ProcessRunModel>(
      `${this.apiRoot}/projects/${projectId}/tasks/${taskId}/process-run/switch`, { expectedRunId, processId },
    ));
  }

  continueProcessRefresh(projectId: string, taskId: string, expectedRunId: string, expectedRefreshId: number): Promise<ProcessRunModel> {
    return firstValueFrom(this.http.post<ProcessRunModel>(
      `${this.apiRoot}/projects/${projectId}/tasks/${taskId}/process-run/refresh/continue`, { expectedRunId, expectedRefreshId },
    ));
  }

  restartProcessRefresh(projectId: string, taskId: string, expectedRunId: string, expectedRefreshId: number): Promise<ProcessRunModel> {
    return firstValueFrom(this.http.post<ProcessRunModel>(
      `${this.apiRoot}/projects/${projectId}/tasks/${taskId}/process-run/refresh/restart`, { expectedRunId, expectedRefreshId },
    ));
  }

  listProcessRunHistory(projectId: string, taskId: string): Promise<ProcessRunModel[]> {
    return firstValueFrom(this.http.get<ProcessRunModel[]>(
      `${this.apiRoot}/projects/${projectId}/tasks/${taskId}/process-run/history`,
    ));
  }

  listArtifactComments(projectId: string, taskId: string, runId: string): Promise<ArtifactCommentModel[]> {
    return firstValueFrom(this.http.get<ArtifactCommentModel[]>(`${this.apiRoot}/projects/${projectId}/tasks/${taskId}/process-runs/${runId}/artifact-comments`));
  }

  addArtifactComment(projectId: string, taskId: string, runId: string, artifactId: string, text: string, anchor: MarkdownCommentAnchorModel | null, images: readonly File[] = []): Promise<ArtifactCommentModel> {
    const payload = { text, anchor };
    return firstValueFrom(this.http.post<ArtifactCommentModel>(`${this.apiRoot}/projects/${projectId}/tasks/${taskId}/process-runs/${runId}/artifacts/${artifactId}/comments`, images.length ? this.imageReply(payload, images) : payload));
  }

  adoptDocument(projectId: string, taskId: string, runId: string, artifactId: string, documentType: ArtifactDocumentTypeModel): Promise<ProcessRunModel> {
    return firstValueFrom(this.http.post<ProcessRunModel>(`${this.apiRoot}/projects/${projectId}/tasks/${taskId}/process-runs/${runId}/artifacts/${artifactId}/document-purpose`, { documentType }));
  }
  async setArtifactRole(projectId: string, taskId: string, runId: string | null, id: string, role: ArtifactRoleModel | null, expectedRole: ArtifactRoleModel | null): Promise<void> {
    const item = runId ? `process-runs/${runId}/artifacts/${id}` : `images/${id}`;
    await firstValueFrom(this.http.put(`${this.apiRoot}/projects/${projectId}/tasks/${taskId}/${item}/role`, { role, expectedRole }));
  }

  submitArtifactReview(projectId: string, taskId: string, runId: string, stageExecutionId: string, commentIds: string[]): Promise<ProcessRunModel> {
    return firstValueFrom(this.http.post<ProcessRunModel>(`${this.apiRoot}/projects/${projectId}/tasks/${taskId}/process-runs/${runId}/artifact-review`, { stageExecutionId, commentIds }));
  }

  requestUserPromptReformulation(projectId: string, taskId: string): Promise<ProcessRunModel> {
    return firstValueFrom(this.http.post<ProcessRunModel>(
      `${this.apiRoot}/projects/${projectId}/tasks/${taskId}/process-run/reformulate-request`, {},
    ));
  }

  submitUserResponse(projectId: string, taskId: string, response: string): Promise<ProcessRunModel> {
    return firstValueFrom(this.http.post<ProcessRunModel>(
      `${this.apiRoot}/projects/${projectId}/tasks/${taskId}/process-run/user-response`,
      { response },
    ));
  }
}
import { ArtifactRoleModel } from '../models/todo-graph.models';
import { ChooseManualRouteModel } from '../models/todo-graph.models';
