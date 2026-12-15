import { ProcessStageWorkflowModel } from '../../../shared/models/todo-graph.models';

type Route = ProcessStageWorkflowModel['transitions'][number];
export const routeApprovalLabel = (label: string | null | undefined): string => `Одобрить: ${label?.trim() || 'переход'}`.slice(0, 200);

export function withConditionalRoute(workflow: ProcessStageWorkflowModel, id: string, patch: Partial<Route>): ProcessStageWorkflowModel {
  const before = workflow.transitions.find(route => route.id === id);
  if (!before) return workflow;
  const route = { ...before, ...patch };
  const approvalText = (item: Route) => workflow.routing === 'OutgoingCount' ? item.condition || (item.targetStageId ? 'безусловный переход' : 'завершение процесса') : item.label;
  let actions = workflow.actions.flatMap(action => {
    if (action.approvalTransitionId !== id) return [action];
    if (!route.requiresApproval) return [];
    return [{ ...action, approvalTransitionId: route.id,
      label: action.label === routeApprovalLabel(approvalText(before)) ? routeApprovalLabel(approvalText(route)) : action.label }];
  });
  if (route.requiresApproval && !actions.some(action => action.isApproval && action.approvalTransitionId === route.id)) {
    const stem = `approve_${route.id}`.slice(0, 52);
    let actionId = stem, suffix = 1;
    while (actions.some(action => action.id === actionId)) actionId = `${stem}_${suffix++}`;
    actions = [...actions, { id: actionId, label: routeApprovalLabel(approvalText(route)), isApproval: true, approvalTransitionId: route.id }];
  }
  return { ...workflow, transitions: workflow.transitions.map(item => item.id === id ? route : item), actions };
}

export function withoutConditionalRoute(workflow: ProcessStageWorkflowModel, id: string): ProcessStageWorkflowModel {
  return { ...workflow, transitions: workflow.transitions.filter(route => route.id !== id),
    actions: workflow.actions.filter(action => action.approvalTransitionId !== id) };
}
