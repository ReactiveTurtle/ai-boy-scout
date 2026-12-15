import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { firstValueFrom } from 'rxjs';
import { ProcessModel } from '../../../../shared/models/todo-graph.models';
import { WorkspaceMutation, WorkspaceReceipt, WorkspaceView } from '../../entities/worktree-work.model';
import { WorktreeWorkApi } from './worktree-work-api.service.interface';

@Injectable({ providedIn: 'root' })
export class WorktreeWorkApiService implements WorktreeWorkApi {
  private readonly http = inject(HttpClient);
  private path(project: string) { return `/api/projects/${encodeURIComponent(project)}/git/workspace`; }
  read(project: string, directory: string) { return firstValueFrom(this.http.get<WorkspaceView>(this.path(project), { params: { directory } })); }
  processes() { return firstValueFrom(this.http.get<ProcessModel[]>('/api/processes')); }
  mutate(project: string, mutation: WorkspaceMutation) { return firstValueFrom(this.http.post<WorkspaceReceipt>(this.path(project) + '/' + mutation.kind, mutation.request)); }
  command(project: string, workspace: string, run: string, action: string, body: object) {
    const params: Record<string, string> = { expectedRunId: run };
    if ('executionId' in body && typeof body.executionId === 'string') params['executionId'] = body.executionId;
    return firstValueFrom(this.http.post(`/api/projects/${encodeURIComponent(project)}/workspaces/${encodeURIComponent(workspace)}/process-run/${action}`, body, { params }));
  }
}
