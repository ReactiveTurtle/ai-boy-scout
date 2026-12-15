import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { firstValueFrom } from 'rxjs';
import { TaskGitSnapshotModel } from '../../entities/task-git.model';
import { TaskDiffSnapshotModel } from '../../entities/task-diff.model';
import { TaskGitApiServiceInterface } from './task-git-api.service.interface';

@Injectable({ providedIn: 'root' })
export class TaskGitApiService implements TaskGitApiServiceInterface {
  private readonly http = inject(HttpClient);
  read(projectId: string, taskId: string): Promise<TaskGitSnapshotModel> {
    return firstValueFrom(this.http.get<TaskGitSnapshotModel>(this.path(projectId, taskId)));
  }
  fetchOrigin(projectId: string, taskId: string): Promise<TaskGitSnapshotModel> {
    return firstValueFrom(this.http.post<TaskGitSnapshotModel>(this.path(projectId, taskId) + '/fetch', {}));
  }
  private path(projectId: string, taskId: string): string { return `/api/projects/${projectId}/tasks/${taskId}/git`; }
  readDiff(projectId: string, taskId: string): Promise<TaskDiffSnapshotModel> {
    return firstValueFrom(this.http.get<TaskDiffSnapshotModel>(this.path(projectId, taskId) + '/diff'));
  }
  refreshDiff(projectId: string, taskId: string): Promise<TaskDiffSnapshotModel> {
    return firstValueFrom(this.http.post<TaskDiffSnapshotModel>(this.path(projectId, taskId) + '/diff/refresh', {}));
  }
}
