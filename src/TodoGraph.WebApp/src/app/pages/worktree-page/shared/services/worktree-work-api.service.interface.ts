import { InjectionToken } from '@angular/core';
import { ProcessModel } from '../../../../shared/models/todo-graph.models';
import { WorkspaceMutation, WorkspaceReceipt, WorkspaceView } from '../../entities/worktree-work.model';

export interface WorktreeWorkApi {
  read(projectId: string, directory: string): Promise<WorkspaceView>;
  processes(): Promise<ProcessModel[]>;
  mutate(projectId: string, mutation: WorkspaceMutation): Promise<WorkspaceReceipt>;
  command(projectId: string, workspaceId: string, runId: string, action: string, body: object): Promise<unknown>;
}
export const WORKTREE_WORK_API = new InjectionToken<WorktreeWorkApi>('WORKTREE_WORK_API');
