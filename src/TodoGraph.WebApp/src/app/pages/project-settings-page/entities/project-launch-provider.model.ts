import { ApplicationLaunchSelection } from '../../../shared/models/application.models';

export interface LaunchProviderDraft {
  pluginId: string;
  pendingSave: { pluginId: string; revision: number } | null;
}
export interface ProjectLaunchProviderModel {
  selection: ApplicationLaunchSelection | null;
  loading: boolean;
  refreshing: boolean;
  selectionReadAt: string | null;
  busy: 'save' | null;
  error: string | null;
  notice: string | null;
  noticeTone: 'neutral' | 'success';
  confirmed: boolean;
  unconfirmed: boolean;
  draft: LaunchProviderDraft;
}
