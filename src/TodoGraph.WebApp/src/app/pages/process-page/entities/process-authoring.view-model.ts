export interface ProcessAuthoringViewModel {
  processId: string;
  sourceText: string;
  revision: number;
  budgetLabel: string;
  profileLabel: string;
  saving: boolean;
  hasFormChanges: boolean;
  error: string | null;
  result: string | null;
  versionsLoading: boolean;
  versionsError: string | null;
  versions: { revision: number; dateLabel: string; originLabel: string; summary: string }[];
  preview: { revision: number; sourceText: string } | null;
}
