import { ProcessStageWorkflowModel } from '../../../shared/models/todo-graph.models';
import { StageRoutingPanelViewModel } from './stage-routing.model';

export interface GraphConnectionDraft {
  sourceId: string;
  targetId: string;
  routeKey: string;
  label: string;
  requiresCompletion: boolean;
  criteria: string;
  maxRepeats: number;
  isNew: boolean;
  legacyRepeat: boolean;
  conditional?: boolean;
  countBased?: boolean;
  requiresApproval?: boolean;
  condition?: string;
  beforeTargetInstructions?: string;
  afterSourceInstructions?: string;
}

export interface GraphEditorModel {
  mode: 'stage' | 'connection' | 'process' | null;
  stageId: string;
  selectedEdgeId: string;
  connectingSourceId: string;
  connection: GraphConnectionDraft;
  error: string | null;
  result: string | null;
}

export const emptyGraphEditor = (): GraphEditorModel => ({
  mode: null, stageId: '', selectedEdgeId: '', connectingSourceId: '', error: null, result: null,
  connection: { sourceId: '', targetId: '', routeKey: '', label: 'Новый переход', requiresCompletion: true,
    criteria: '', maxRepeats: 1, isNew: true, legacyRepeat: false },
});

export interface GraphStageEditorData {
  id: string;
  position: number;
  title: string;
  instructions: string;
  beforeInstructions: string;
  afterInstructions: string;
  completionCriteria: string;
  modelOverride: string;
  variantOverride: string;
  workflow: ProcessStageWorkflowModel | null;
  backwardTargetStageId: string;
  maxRepeats: number;
}

export interface ProcessGraphEditorViewModel {
  routingOpen: boolean;
  routingPanel: StageRoutingPanelViewModel | null;
  mode: 'stage' | 'connection' | 'process';
  busy: boolean;
  error: string | null;
  result: string | null;
  stage: GraphStageEditorData | null;
  stageSubtitle: string;
  isStartStage: boolean;
  connections: { id: string; label: string; targetLabel: string; revision: boolean }[];
  models: { providerId: string; models: { id: string; name: string }[] }[];
  variants: { id: string; label: string }[];
  targets: { id: string; label: string }[];
  backwardTargets: { id: string; label: string }[];
  stages: { id: string; label: string }[];
  connection: GraphConnectionDraft;
  canDeleteStage: boolean;
  conditionRequired: boolean;
  missingConditions: { id: string; targetLabel: string }[];
  canMoveStageUp: boolean;
  canMoveStageDown: boolean;
  canDeleteConnection: boolean;
}
