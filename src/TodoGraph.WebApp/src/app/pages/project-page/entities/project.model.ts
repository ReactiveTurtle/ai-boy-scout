import { ProcessModel, ProcessRunModel, ProjectModel, ProjectTaskModel } from '../../../shared/models/todo-graph.models';

export interface ProjectTaskRowState {
  task: ProjectTaskModel;
  run: ProcessRunModel | null;
  selectedProcessId: string;
  starting: boolean;
}

export interface ProjectPageModel {
  project: ProjectModel | null;
  tasks: ProjectTaskRowState[];
  processes: ProcessModel[];
  taskDescription: string;
  taskImages: readonly File[];
  showArchived: boolean;
  activeCount: number;
  archivedCount: number;
  searchQuery: string;
  statusFilter: string;
  showFilters: boolean;
  pathCopied: boolean;
  openTaskMenuId: string | null;
  addingTask: boolean;
  loading: boolean;
  error: string | null;
}
