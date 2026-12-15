import { WorkshopCheckReport } from './workshop.model';

export interface WorkshopInspectionFile { key: string; path: string; group: string; patch: string; }
export type WorkshopInspectionTarget = { kind: 'check' | 'history' | 'evidence'; id: string } | { kind: 'changes' };
export type WorkshopInspectionView =
  | { key: string; kind: 'check'; title: string; report: WorkshopCheckReport }
  | { key: string; kind: 'text'; title: string; text: string; markdown: boolean }
  | { key: string; kind: 'changes'; title: string; loading: boolean; error: string; attribution: string; warnings: string[]; files: WorkshopInspectionFile[]; selected: WorkshopInspectionFile | null; loaded: boolean };
