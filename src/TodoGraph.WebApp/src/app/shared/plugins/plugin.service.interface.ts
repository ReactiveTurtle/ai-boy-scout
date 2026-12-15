import { InjectionToken, Signal } from '@angular/core';
export interface PluginContribution { slot: string; entry: string; element: string; order: number; title?: string | null; aliases?: string[]; optionalInformation?: boolean; }
export interface PluginActivity { action: string; busy: boolean; }
export interface PluginTabStatus { busy: boolean; attention: boolean; count?: number; }
export interface PluginInfo { id: string; name: string; icon?: string | null; version: string; releasedAt?: string | null; contributions: PluginContribution[]; ownerProjectId?: string | null; ownerProjectName?: string | null; }
export interface PluginCatalog { apiVersion: number; plugins: PluginInfo[]; errors: { id: string; state: string; message: string }[]; }
export interface PluginContext { projectId: string; application?: boolean; repositoryPath?: string; directory?: string; ownerId?: string; decisionAnchor?: string; hostProcess?: boolean; active?: boolean; tree?: { path: string; branch: string | null; head: string | null; main: boolean; available: boolean; exists?: boolean; locked?: boolean }; epoch?: number; }
export interface ProjectPluginInfo { id: string; name: string; version: string; releasedAt?: string | null; enabled: boolean; configuredEnabled: boolean; available: boolean; reason: string | null; }
export interface ProjectPluginCatalog { projectId: string; plugins: ProjectPluginInfo[]; }
export interface ProjectPluginAvailability { catalog: ProjectPluginCatalog; updatedAt: number | null; }
export interface ProjectPluginState { catalog: ProjectPluginCatalog | null; loading: boolean; error: string | null; confirmed?: ProjectPluginAvailability; }
export interface PluginServiceInterface {
  readonly catalog: Signal<PluginCatalog>; readonly error: Signal<string | null>;
  readonly projectStates: Signal<ReadonlyMap<string, ProjectPluginState>>;
  load(): Promise<void>; setEnabled(id: string, enabled: boolean): Promise<void>;
  loadProject(projectId: string, refresh?: boolean): Promise<void>;
  setProjectEnabled(projectId: string, id: string, enabled: boolean): Promise<void>;
}
export const PLUGINS = new InjectionToken<PluginServiceInterface>('PLUGINS');
