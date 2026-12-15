import { WorkshopBuildWriteReport } from './workshop.model';

/** Presentation only. Request ownership, HTTP and decision recovery stay in the page VM. */
export interface WorkshopIntegrationCardView {
  plan: WorkshopBuildWriteReport;
  intent: { before: string; files: string[]; after: string };
  label: string;
  tone: string;
  icon: string;
  initialLoading: boolean;
  busy: boolean;
  updatedAt?: number;
  updatedIso: string | null;
  updatedTime: string;
  error?: string;
  notice?: string;
  requestNotice?: string | null;
  reply?: string | null;
  refreshDisabled: boolean;
  actions: { id: string; label: string; primary: boolean; disabled: boolean }[];
}
