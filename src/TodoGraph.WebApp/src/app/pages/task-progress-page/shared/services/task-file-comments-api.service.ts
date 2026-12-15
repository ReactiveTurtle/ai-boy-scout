import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { firstValueFrom } from 'rxjs';
import { SubmitTaskFileCommentModel, TaskFileCommentDetailModel, TaskFileCommentPageModel } from '../../entities/task-file-comments.model';
import { TaskFileCommentsApiServiceInterface } from './task-file-comments-api.service.interface';

@Injectable({ providedIn: 'root' })
export class TaskFileCommentsApiService implements TaskFileCommentsApiServiceInterface {
  private readonly http = inject(HttpClient);
  private path(projectId: string, taskId: string): string { return `/api/projects/${projectId}/tasks/${taskId}/git/comments`; }
  list(projectId: string, taskId: string, before: number | null): Promise<TaskFileCommentPageModel> {
    return firstValueFrom(this.http.get<TaskFileCommentPageModel>(this.path(projectId, taskId), { params: before === null ? {} : { before } }));
  }
  detail(projectId: string, taskId: string, id: string): Promise<TaskFileCommentDetailModel> {
    return firstValueFrom(this.http.get<TaskFileCommentDetailModel>(this.path(projectId, taskId) + '/' + encodeURIComponent(id)));
  }
  add(projectId: string, taskId: string, request: SubmitTaskFileCommentModel): Promise<TaskFileCommentDetailModel> {
    return firstValueFrom(this.http.post<TaskFileCommentDetailModel>(this.path(projectId, taskId), request));
  }
}
