export type RouteApprovalChoice = '' | 'required' | 'none';
export interface RouteConversionDraft {
  stageId: string;
  baseKey: string;
  routes: { id: string; label: string; targetStageId: string | null; condition: string; approval: RouteApprovalChoice }[];
  replaceApprovalConfirmed: boolean;
}

export interface StageRoutingPanelViewModel {
  selection: 'Manual' | '';
  conditional: boolean;
  countBased: boolean;
  blockedReason: string | null;
  commonCriterion: string;
  previousConditions: string[];
  legacyApprovalLabels: string[];
  replacesApproval: boolean;
  converting: boolean;
  routes: { id: string; edgeId: string; label: string; targetLabel: string; condition: string; approval: RouteApprovalChoice; requiresApproval: boolean }[];
  replacementConfirmed: boolean;
  canApply: boolean;
  error: string | null;
}

export type StageRoutingAction = { kind: 'toggle' | 'begin' | 'cancel' | 'apply' | 'add' }
  | { kind: 'selection'; value: 'Manual' | '' }
  | { kind: 'route'; id: string; patch: { condition?: string; approval?: RouteApprovalChoice } }
  | { kind: 'confirm'; value: boolean }
  | { kind: 'select'; edgeId: string };
