import { ProjectModel } from '../../../shared/models/todo-graph.models';
export interface ProjectSettingsModel { project: ProjectModel | null; loading: boolean; error: string | null; }
