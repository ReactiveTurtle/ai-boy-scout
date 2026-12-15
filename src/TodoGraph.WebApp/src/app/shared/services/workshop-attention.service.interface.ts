import { InjectionToken, Signal } from '@angular/core';

export interface WorkshopAttentionItem { projectId: string; chatId: string; reason: string; requests: number; }
export interface WorkshopAttentionView { items: WorkshopAttentionItem[]; errors: string[]; }
export interface WorkshopAttentionServiceInterface {
  readonly items: Signal<WorkshopAttentionItem[]>;
  readonly loading: Signal<boolean>;
  readonly confirmed: Signal<boolean>;
  readonly error: Signal<string>;
  readonly lastUpdatedAt: Signal<number | null>;
  refresh(): Promise<void>;
}
export const WORKSHOP_ATTENTION = new InjectionToken<WorkshopAttentionServiceInterface>('WORKSHOP_ATTENTION');
