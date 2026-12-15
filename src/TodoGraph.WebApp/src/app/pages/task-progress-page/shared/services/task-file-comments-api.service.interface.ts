import { InjectionToken } from '@angular/core';
import { SubmitTaskFileCommentModel, TaskFileCommentDetailModel, TaskFileCommentPageModel } from '../../entities/task-file-comments.model';

export interface TaskFileCommentsApiServiceInterface {
  list(projectId: string, taskId: string, before: number | null): Promise<TaskFileCommentPageModel>;
  detail(projectId: string, taskId: string, id: string): Promise<TaskFileCommentDetailModel>;
  add(projectId: string, taskId: string, request: SubmitTaskFileCommentModel): Promise<TaskFileCommentDetailModel>;
}
export const TASK_FILE_COMMENTS_API = new InjectionToken<TaskFileCommentsApiServiceInterface>('TASK_FILE_COMMENTS_API');
