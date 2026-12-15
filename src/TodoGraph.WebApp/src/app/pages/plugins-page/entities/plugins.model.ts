export type PluginState = 'loaded' | 'disabled' | 'failed';
export type PluginFilter = 'all' | PluginState;

export interface PluginCard {
  key: string;
  id: string;
  name: string;
  version: string | null;
  releasedAt: string | null;
  releaseDate: string | null;
  state: PluginState;
  status: string;
  icon: string;
  description: string | null;
  scope: string | null;
  interfaceLocations: string[];
  message: string | null;
  canConfigure: boolean;
  enabled: boolean;
  pendingLabel: string | null;
  hasSettings: boolean;
}

export interface PluginsPageModel {
  busy: string | null;
  notice: string | null;
  error: string | null;
  loading: boolean;
  query: string;
  filter: PluginFilter;
  selectedKey: string | null;
  configured: Record<string, boolean>;
}
