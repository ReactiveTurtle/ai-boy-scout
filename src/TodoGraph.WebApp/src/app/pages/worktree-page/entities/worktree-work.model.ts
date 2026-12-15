import { ProcessRunModel } from '../../../shared/models/todo-graph.models';

export type WorkspaceRun = Omit<ProcessRunModel, 'projectTaskId'> & { workspaceId: string };
export interface WorkspaceContext { id: string; revision: number; description: string; refinedDescription: string | null; title: string | null; }
export interface WorkspaceView { context: WorkspaceContext | null; run: WorkspaceRun | null; history?: WorkspaceRun[]; legacyHistory: { taskId: string; title: string | null; archived: boolean; runId: string | null; status: string | null }[]; }
export interface WorkspaceReceipt { requestId: string; workspaceId: string; runId: string | null; revision: number; }
export type WorkspaceMutation = { kind: 'description'; request: { requestId: string; directory: string; expectedRevision: number; description: string } }
  | { kind: 'process'; request: { requestId: string; directory: string; processId: string } };
