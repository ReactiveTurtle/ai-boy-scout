import { ProjectModel } from '../../../shared/models/todo-graph.models';

export interface ProjectsPageModel {
  projects: ProjectModel[];
  projectName: string;
  fullPath: string;
  showCreateForm: boolean;
  loading: boolean;
  saving: boolean;
  choosingFolder: boolean;
  error: string | null;
}

export const emptyProjectsPageModel = (): ProjectsPageModel => ({
  projects: [],
  projectName: '',
  fullPath: '',
  showCreateForm: false,
  loading: true,
  saving: false,
  choosingFolder: false,
  error: null,
});
