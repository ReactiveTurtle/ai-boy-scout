import { InjectionToken } from '@angular/core';
import { RepositoryDiffModel, RepositoryWorktreesModel, WorktreeStatusModel } from '../models/repository-git.models';

export interface RepositoryGitApiServiceInterface {
  worktrees(projectId: string, details?: boolean): Promise<RepositoryWorktreesModel>;
  openWorktreeFolder(projectId: string, directory: string): Promise<{ started: boolean }>;
  status(projectId: string, directory: string, baseBranch: string | null): Promise<WorktreeStatusModel>;
  diff(projectId: string, directory: string, baseBranch: string, fetchOrigin: boolean): Promise<RepositoryDiffModel>;
  changes(projectId: string, directory: string, comparison: 'Staged' | 'Unstaged'): Promise<RepositoryDiffModel>;
}
export const REPOSITORY_GIT_API = new InjectionToken<RepositoryGitApiServiceInterface>('REPOSITORY_GIT_API');
