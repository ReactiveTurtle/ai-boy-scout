import { InjectionToken, Signal } from '@angular/core';
import { OpenCodeInboxItemModel } from '../models/todo-graph.models';

export interface InboxSoundServiceInterface {
  readonly enabled: Signal<boolean>;
  readonly ready: Signal<boolean>;
  toggle(): void;
  observe(items: readonly OpenCodeInboxItemModel[]): void;
}

export const INBOX_SOUND = new InjectionToken<InboxSoundServiceInterface>('INBOX_SOUND');
