import { OpenCodeModelModel, ProcessModel, ProcessStageWorkflowModel, ProcessVersionModel, ProcessVersionDocumentModel } from '../../../shared/models/todo-graph.models';
import type { GraphPositions } from './process-graph.view-model';
import { emptyGraphEditor, GraphEditorModel } from './process-graph-editor.model';
import { RouteConversionDraft } from './stage-routing.model';

export interface StageDraftModel {
  completionCriteria: string;
  workflow: ProcessStageWorkflowModel | null;
  title: string;
  instructions: string;
  beforeInstructions: string;
  afterInstructions: string;
  modelOverride: string;
  variantOverride: string;
  backwardTargetStageId: string;
  maxRepeats: number;
}

export interface CreateProcessDraftModel {
  name: string;
  model: string;
  variant: string;
  prompt: string;
  initialStageInstructions: string;
}

export interface ProcessPageModel {
  routingEditorStageId: string;
  routeConversion: RouteConversionDraft | null;
  graphDraft: ProcessModel | null;
  graphDetailsOpen: boolean;
  graphMessage: string | null;
  graphError: string | null;
  graphIssues: { stageId: string; message: string }[];
  graphExpanded: boolean;
  graphEditor: GraphEditorModel;
  sourceDraft: string;
  versions: ProcessVersionModel[];
  versionPreview: ProcessVersionDocumentModel | null;
  versionsLoading: boolean;
  versionsError: string | null;
  authoringError: string | null;
  authoringResult: string | null;
  processes: ProcessModel[];
  openCodeModels: OpenCodeModelModel[];
  modelCatalogError: string | null;
  selectedProcessId: string;
  selectedStageId: string;
  graphPositions: GraphPositions;
  graphLayoutError: string | null;
  nameDraft: string;
  modelDraft: string;
  variantDraft: string;
  promptDraft: string;
  stageDrafts: Record<string, StageDraftModel>;
  newBlockInstructions: string;
  newStageTitles: Record<string, string>;
  newStageInstructions: Record<string, string>;
  createDraft: CreateProcessDraftModel;
  showCreateForm: boolean;
  loading: boolean;
  saving: boolean;
  deleting: boolean;
  deletionError: string | null;
  error: string | null;
}

export const emptyCreateProcessDraft = (): CreateProcessDraftModel => ({
  name: '',
  model: '',
  variant: '',
  prompt: '',
  initialStageInstructions: '',
});

export const emptyProcessPageModel = (): ProcessPageModel => ({
  routingEditorStageId: '', routeConversion: null,
  graphDraft: null, graphDetailsOpen: false, graphMessage: null, graphError: null, graphIssues: [],
  graphExpanded: true,
  graphEditor: emptyGraphEditor(),
  sourceDraft: '', versions: [], versionPreview: null,
  versionsLoading: false, versionsError: null, authoringError: null, authoringResult: null,
  processes: [],
  openCodeModels: [],
  modelCatalogError: null,
  selectedProcessId: '',
  selectedStageId: '',
  graphPositions: {},
  graphLayoutError: null,
  nameDraft: '',
  modelDraft: '',
  variantDraft: '',
  promptDraft: '',
  stageDrafts: {},
  newBlockInstructions: '',
  newStageTitles: {},
  newStageInstructions: {},
  createDraft: emptyCreateProcessDraft(),
  showCreateForm: false,
  loading: true,
  saving: false,
  deleting: false,
  deletionError: null,
  error: null,
});
