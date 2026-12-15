export type ProjectPluginFilter = 'all' | 'enabled' | 'inactive';
export interface ProjectPluginsModel { busy: string | null; notice: string | null; query: string; filter: ProjectPluginFilter; }
