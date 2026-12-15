export interface ApplicationServiceProfile { name: string; directory: string; command: string; ports: number[]; scriptPath?: string | null; }
export interface ApplicationLaunchComponent { name: string; requires: string[]; }
export interface ApplicationLaunchPreset { id: string; title: string; components: string[] | null; }
export interface ApplicationHttpCheck { id: string; title: string; service: string; component: string | null; port: number; path: string; expectedStatus: number; timeoutSeconds: number; }
export interface ApplicationPanelDefinition { launches: ApplicationLaunchPreset[]; checks?: ApplicationHttpCheck[]; }
export interface ApplicationPanelView { revision: number; profileVersion: string; definition: ApplicationPanelDefinition; unavailableReason: string | null; readinessUnavailableReason?: string | null; }
export interface ApplicationReadinessReport { instanceId: string; panelRevision: number; profileVersion: string; state: string; error: string | null; observedAt: string;
  checks: { id: string; title: string; url: string; state: string; statusCode: number | null; error: string | null; observedAt: string }[]; }
export interface ApplicationProfile {
  services: ApplicationServiceProfile[];
  startComponents?: ApplicationLaunchComponent[] | null;
  version: string;
  generatedAt?: string | null;
  generationSummary?: string | null;
  generationModel?: string | null;
  preparationId?: string | null;
  usesProjectLaunchLock?: boolean;
}
export interface ProjectApplicationHandle {
  name: string;
  projectId: string;
  version: string;
  invokeUrl: string;
  profile: ApplicationProfile;
}
export interface ApplicationPortStatus {
  port: number;
  state: 'Free' | 'Owned' | 'Occupied';
  owners: { pid: number; name: string | null }[];
}
export interface ApplicationPortStopTarget {
  id: string; kind: 'Managed' | 'Manual'; name: string; ports: number[]; processIds: number[];
  taskId: string | null; taskLabel: string | null; worktreePath: string | null; applicationPath: string;
}
export interface ApplicationPortStopPlan {
  confirmationId: string; expiresAt: string; warning: string; targets: ApplicationPortStopTarget[];
  blocked: { port: number; pid: number; name: string | null; reason: string }[];
}
export interface ApplicationServiceStatus {
  name: string; directory: string; command: string;
  state: 'NotStarted' | 'Starting' | 'WaitingForLaunch' | 'Running' | 'Conflict' | 'Stopping' | 'Stopped' | 'Failed' | 'Exited';
  pid: number | null; processIds: number[]; exitCode: number | null; error: string | null;
  ports: ApplicationPortStatus[]; output: string[];
  scriptPath: string | null;
}
export interface TaskApplicationStatus {
  profile: ApplicationProfile; worktreePath: string | null; supported: boolean;
  canStart: boolean; canStop: boolean; startDisabledReason: string | null;
  services: ApplicationServiceStatus[]; observedAt: string;
  projectId: string; taskId: string; taskLabel: string;
  canWaitForProjectLaunch?: boolean;
  panel?: ApplicationPanelView | null;
  selectedComponents?: string[] | null;
  launchPreset?: { id: string; title: string; panelRevision: number } | null;
  instanceId?: string | null;
}
export interface ApplicationLaunchProvider { pluginId: string; name: string; version: string; enabled: boolean; reason: string | null; }
export interface ApplicationLaunchSelection { pluginId: string | null; revision: number; providers: ApplicationLaunchProvider[]; changeDisabledReason: string | null; }
