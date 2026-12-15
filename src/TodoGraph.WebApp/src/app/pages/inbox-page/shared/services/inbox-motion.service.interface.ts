import { InjectionToken, Signal } from '@angular/core';
import { OpenCodeInboxItemModel } from '../../../../shared/models/todo-graph.models';

export type InboxExitKind = 'send' | 'read';
export const inboxExitDurationMs = 1000;
export interface InboxMotionEntry { item: OpenCodeInboxItemModel; exit: InboxExitKind | null; }

export interface InboxMotionServiceInterface {
  readonly held: Signal<ReadonlyMap<string, InboxMotionEntry>>;
  run(item: OpenCodeInboxItemModel, exit: InboxExitKind, action: () => Promise<unknown>): Promise<void>;
}

export const INBOX_MOTION = new InjectionToken<InboxMotionServiceInterface>('INBOX_MOTION');
