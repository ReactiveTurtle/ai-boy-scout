import { ProjectModel } from '../../../shared/models/todo-graph.models';
import { WorktreeStatusModel } from '../../../shared/models/repository-git.models';
export interface WorktreePageModel { project: ProjectModel | null; status: WorktreeStatusModel | null; directory: string; comparison: 'Staged' | 'Unstaged'; loading: boolean; error: string | null; }
