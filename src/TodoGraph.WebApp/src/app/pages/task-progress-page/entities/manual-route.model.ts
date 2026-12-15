export interface ManualRouteViewModel {
  conclusion: string;
  fields: { id: string; label: string; kind: 'Text' | 'Multiline' | 'Checkbox'; required: boolean; value: string }[];
  routes: { id: string; label: string; condition: string; targetLabel: string; requiresApproval: boolean;
    actions: { id: string; label: string }[] }[];
}
export interface ManualRouteChoice { transitionId: string; actionId: string | null; }
