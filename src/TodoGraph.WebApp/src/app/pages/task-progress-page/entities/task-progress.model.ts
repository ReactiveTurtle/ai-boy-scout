import { ArtifactCommentModel, GitLabReviewTaskModel, OpenCodeModelModel, ProcessModel, ProcessRunModel, ProcessRunAgentActivityModel, ProjectModel, ProjectTaskModel } from '../../../shared/models/todo-graph.models';

export interface TaskProgressPageModel {
  artifactComments: Record<string, ArtifactCommentModel[]>;
  artifactCommentDrafts: Record<string, string>;
  selectedArtifactCommentIds: string[];
  artifactReviewBusy: boolean;
  project: ProjectModel | null;
  task: ProjectTaskModel | null;
  run: ProcessRunModel | null;
  agentActivity: ProcessRunAgentActivityModel | null;
  agentActivityUnavailable: boolean;
  refreshingProcess: boolean;
  processes: ProcessModel[];
  selectedSwitchProcessId: string;
  switchingProcess: boolean;
  review: GitLabReviewTaskModel | null;
  response: string;
  descriptionDraft: string;
  editingDescription: boolean;
  savingDescription: boolean;
  loading: boolean;
  replying: boolean;
  reformulating: boolean;
  stopping: boolean;
  resuming: boolean;
  retrying: boolean;
  requestingResult: boolean;
  changingStageModel: boolean;
  stageModels: OpenCodeModelModel[];
  stageModelsLoaded: boolean;
  stageModelsLoading: boolean;
  stageModelsError: string | null;
  replacementModel: string;
  replacementVariant: string;
  error: string | null;
}

export const emptyTaskProgressModel = (): TaskProgressPageModel => ({
  artifactComments: {},
  artifactCommentDrafts: {},
  selectedArtifactCommentIds: [],
  artifactReviewBusy: false,
  project: null,
  task: null,
  run: null,
  agentActivity: null,
  agentActivityUnavailable: false,
  refreshingProcess: false,
  processes: [],
  selectedSwitchProcessId: '',
  switchingProcess: false,
  review: null,
  response: '',
  descriptionDraft: '',
  editingDescription: false,
  savingDescription: false,
  loading: true,
  replying: false,
  reformulating: false,
  stopping: false,
  resuming: false,
  retrying: false,
  requestingResult: false,
  changingStageModel: false,
  stageModels: [],
  stageModelsLoaded: false,
  stageModelsLoading: false,
  stageModelsError: null,
  replacementModel: '',
  replacementVariant: '',
  error: null,
});
