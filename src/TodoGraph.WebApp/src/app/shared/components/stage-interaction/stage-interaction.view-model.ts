import { ArtifactCommentModel, ProcessRunModel, ProjectTaskImageViewModel } from '../../models/todo-graph.models';

export interface StageInteractionViewModel {
  prompt: string;
  criterion: string;
  fields: { id: string; label: string; kind: 'Text' | 'Multiline' | 'Checkbox'; required: boolean; value: string }[];
  actions: { id: string; label: string; isApproval: boolean }[];
  reviewResults: { id: string; remark: string; outcome: string; explanation: string; evidence: string }[];
}

export function latestMarkdownArtifactIds(run: ProcessRunModel): string[] {
  const replaced = new Set(run.artifacts.filter(item => item.kind === 'Markdown' && item.sourceArtifactId).map(item => item.sourceArtifactId));
  return run.artifacts.filter(item => item.kind === 'Markdown' && !replaced.has(item.id)).map(item => item.id);
}

export function stagePromptImages(run: ProcessRunModel | null | undefined, projectId: string | null | undefined, taskId: string | null | undefined): ProjectTaskImageViewModel[] {
  if (!projectId || !taskId || run?.status !== 'WaitingForUser' || !run.pendingInteractionId || !run.currentStageExecutionId) return [];
  const interactionId = run.pendingInteractionId.replaceAll('-', '');
  return run.artifacts.filter(image => image.kind === 'Image' && image.sourceSystem === 'StagePrompt' &&
    image.sourceGroupId === interactionId && image.stageExecutionId === run.currentStageExecutionId)
    .map(image => ({ id: image.id, fileName: image.name,
      url: `/api/projects/${projectId}/tasks/${taskId}/process-runs/${run.id}/artifacts/${image.id}/image` }));
}

export function createStageInteraction(run: ProcessRunModel | null, values: Record<string, string>, comments: ArtifactCommentModel[]): StageInteractionViewModel | null {
  const workflow = run?.currentInboxForm ?? run?.currentStageWorkflow;
  if (!run || run.isWaitingForRoute || run.status !== 'WaitingForUser' || !run.pendingInteractionId || !workflow?.actions.length) return null;
  const engineeringIds = new Set(run.artifacts.filter(item => item.documentType === 'EngineeringDecisions').map(item => item.id));
  const remarks = new Map(comments.filter(item => engineeringIds.has(item.artifactId)).map(item => [item.id, item]));
  const replaced = new Set(run.artifacts.flatMap(item => item.sourceArtifactId ? [item.sourceArtifactId] : []));
  const report = run.artifacts.find(item => item.documentType === 'ReviewResolution' && !replaced.has(item.id));
  const reviewResults = workflow.requiresApproval && workflow.actions.some(item => item.feedbackDocumentType === 'EngineeringDecisions')
    ? (report?.reviewDetails?.responses ?? []).filter(item => remarks.has(item.commentId) && ['Addressed', 'Rejected'].includes(item.outcome))
      .map(item => ({ id: item.commentId, remark: remarks.get(item.commentId)!.text, outcome: item.outcome === 'Addressed' ? 'Исправлено' : 'Отклонено с обоснованием', explanation: item.explanation, evidence: item.evidence })) : [];
  return { prompt: run.currentUserPrompt ?? '', criterion: run.currentStageCompletionCriteria ?? '', reviewResults,
    actions: workflow.actions.map(item => ({ ...item, label: reviewResults.length ? item.isApproval ? 'Принять результат' : item.feedbackDocumentType === 'EngineeringDecisions' ? 'Нужны доработки' : item.label : item.label })),
    fields: workflow.fields.map(field => ({ ...field, value: values[field.id] ?? '' })) };
}
