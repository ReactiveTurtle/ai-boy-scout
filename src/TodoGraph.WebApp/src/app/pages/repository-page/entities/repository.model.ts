import { ProjectModel } from '../../../shared/models/todo-graph.models';

/** Host page metadata only; plugin-owned catalog state must not return here. */
export interface RepositoryPageModel { project: ProjectModel | null; error: string | null; }
