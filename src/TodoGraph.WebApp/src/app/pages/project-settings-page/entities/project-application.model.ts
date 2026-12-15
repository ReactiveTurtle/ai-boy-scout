import { ProjectApplicationHandle } from '../../../shared/models/application.models';

export interface ProjectApplicationModel {
  handles: ProjectApplicationHandle[];
  loading: boolean;
  error: string | null;
}
