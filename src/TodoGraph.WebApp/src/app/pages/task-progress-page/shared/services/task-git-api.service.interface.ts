import { InjectionToken } from '@angular/core';
import { TaskGitSnapshotModel } from '../../entities/task-git.model';
import { TaskDiffSnapshotModel } from '../../entities/task-diff.model';

export interface TaskGitApiServiceInterface {
  read(projectId: string, taskId: string): Promise<TaskGitSnapshotModel>;
  fetchOrigin(projectId: string, taskId: string): Promise<TaskGitSnapshotModel>;
  readDiff(projectId: string, taskId: string): Promise<TaskDiffSnapshotModel>;
  refreshDiff(projectId: string, taskId: string): Promise<TaskDiffSnapshotModel>;
}

export const TASK_GIT_API = new InjectionToken<TaskGitApiServiceInterface>('TASK_GIT_API');
