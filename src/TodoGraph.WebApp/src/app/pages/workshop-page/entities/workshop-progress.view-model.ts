export interface WorkshopProgressView {
  label: string; detail: string; spinning: boolean; needsDecision: boolean;
  icon: string; canStop: boolean; canReconcile: boolean; disabled: boolean; reconcileDisabled: boolean;
}
