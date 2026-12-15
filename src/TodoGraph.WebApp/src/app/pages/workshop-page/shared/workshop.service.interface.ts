import { InjectionToken } from '@angular/core';
export interface WorkshopServiceInterface { request<T>(path: string, body?: unknown): Promise<T>; }
export const WORKSHOP = new InjectionToken<WorkshopServiceInterface>('WORKSHOP');
export class WorkshopHttpError extends Error {
  constructor(message: string, readonly status: number, readonly receipt: Record<string, unknown>) { super(message); }
}
