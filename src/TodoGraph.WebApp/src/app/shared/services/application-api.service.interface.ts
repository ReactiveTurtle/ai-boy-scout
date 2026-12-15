import { InjectionToken } from '@angular/core';
import { ApplicationLaunchSelection, ApplicationPanelDefinition, ApplicationPanelView, ApplicationProfile, ApplicationPortStopPlan, ApplicationReadinessReport, ProjectApplicationHandle, TaskApplicationStatus } from '../models/application.models';

export interface ApplicationApiServiceInterface {
  getLaunchSelection(projectId: string): Promise<ApplicationLaunchSelection>;
  saveLaunchSelection(projectId: string, pluginId: string, expectedRevision: number): Promise<ApplicationLaunchSelection>;
  getStatus(projectId: string, taskId: string): Promise<TaskApplicationStatus>;
  getProfile(projectId: string): Promise<ApplicationProfile>;
  getHandles(projectId: string): Promise<ProjectApplicationHandle[]>;
  getPanel(projectId: string): Promise<ApplicationPanelView>;
  savePanel(projectId: string, expectedRevision: number, expectedProfileVersion: string, definition: ApplicationPanelDefinition): Promise<ApplicationPanelView>;
  startPreset(projectId: string, taskId: string, presetId: string, expectedRevision: number, expectedProfileVersion: string): Promise<TaskApplicationStatus>;
  checkReadiness(projectId: string, taskId: string, expectedPanelRevision: number, expectedProfileVersion: string, expectedInstanceId: string): Promise<ApplicationReadinessReport>;
  start(projectId: string, taskId: string, components?: string[]): Promise<TaskApplicationStatus>;
  stop(projectId: string, taskId: string): Promise<TaskApplicationStatus>;
  previewPortStop(projectId: string, taskId: string): Promise<ApplicationPortStopPlan>;
  confirmPortStop(projectId: string, taskId: string, confirmationId: string): Promise<TaskApplicationStatus>;
}
export const APPLICATION_API = new InjectionToken<ApplicationApiServiceInterface>('APPLICATION_API');
