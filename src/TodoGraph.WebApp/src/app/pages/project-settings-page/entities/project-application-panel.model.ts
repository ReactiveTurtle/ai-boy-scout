import { ApplicationPanelDefinition, ApplicationPanelView, ApplicationProfile } from '../../../shared/models/application.models';

export interface ProjectApplicationPanelModel {
  panel: ApplicationPanelView | null;
  profile: ApplicationProfile | null;
  draft: ApplicationPanelDefinition;
  expandedId: string | null;
  loading: boolean;
  saving: boolean;
  dirty: boolean;
  error: string | null;
  notice: string | null;
}
