import { InjectionToken, Signal } from '@angular/core';
import { OpenCodeInboxItemModel, OpenCodePermissionReply, OpenCodeQuestionDraftModel } from '../models/todo-graph.models';

export interface OpenCodeInboxServiceInterface {
  readonly items: Signal<OpenCodeInboxItemModel[]>;
  readonly loading: Signal<boolean>;
  readonly available: Signal<boolean>;
  readonly error: Signal<string | null>;
  readonly pendingCount: Signal<number>;
  readonly lastUpdatedAt: Signal<number | null>;
  refresh(): Promise<void>;
  markNotificationRead(id: string): Promise<void>;
  replyToPermission(requestId: string, reply: OpenCodePermissionReply): Promise<void>;
  replyToQuestion(requestId: string, answers: string[][], images?: readonly File[]): Promise<void>;
  rejectQuestion(requestId: string): Promise<void>;
  getQuestionDraft(requestId: string, questionCount: number): OpenCodeQuestionDraftModel;
  saveQuestionDraft(requestId: string, draft: OpenCodeQuestionDraftModel): void;
  clearQuestionDraft(requestId: string): void;
}

export const OPEN_CODE_INBOX = new InjectionToken<OpenCodeInboxServiceInterface>('OPEN_CODE_INBOX');
