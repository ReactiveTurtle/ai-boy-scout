import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { firstValueFrom } from 'rxjs';
import { RepositoryDiffModel, RepositoryWorktreesModel, WorktreeStatusModel } from '../models/repository-git.models';
import { RepositoryGitApiServiceInterface } from './repository-git-api.service.interface';

@Injectable({ providedIn: 'root' })
export class RepositoryGitApiService implements RepositoryGitApiServiceInterface {
  private readonly http = inject(HttpClient);
  private path(projectId: string): string { return `/api/projects/${encodeURIComponent(projectId)}/git`; }
  worktrees(projectId: string, details = false): Promise<RepositoryWorktreesModel> {
    return firstValueFrom(this.http.get<RepositoryWorktreesModel>(this.path(projectId) + '/worktrees', { params: details ? { details: 'true' } : {} }));
  }
  openWorktreeFolder(projectId: string, directory: string): Promise<{ started: boolean }> {
    return firstValueFrom(this.http.post<{ started: boolean }>(this.path(projectId) + '/worktrees/open-folder', { directory }));
  }
  status(projectId: string, directory: string, baseBranch: string | null): Promise<WorktreeStatusModel> {
    return firstValueFrom(this.http.get<WorktreeStatusModel>(this.path(projectId) + '/status', { params: baseBranch ? { directory, baseBranch } : { directory } }));
  }
  diff(projectId: string, directory: string, baseBranch: string, fetchOrigin: boolean): Promise<RepositoryDiffModel> {
    const path = this.path(projectId) + '/diff';
    return firstValueFrom(fetchOrigin ? this.http.post<RepositoryDiffModel>(path + '/refresh', { directory, baseBranch })
      : this.http.get<RepositoryDiffModel>(path, { params: { directory, baseBranch } }));
  }
  changes(projectId: string, directory: string, comparison: 'Staged' | 'Unstaged'): Promise<RepositoryDiffModel> {
    return firstValueFrom(this.http.get<RepositoryDiffModel>(this.path(projectId) + '/changes', { params: { directory, comparison } }));
  }
}
