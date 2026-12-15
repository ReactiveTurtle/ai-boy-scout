import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { firstValueFrom } from 'rxjs';
import { ApplicationLaunchSelection, ApplicationPanelDefinition, ApplicationPanelView, ApplicationProfile, ApplicationPortStopPlan, ApplicationReadinessReport, ProjectApplicationHandle, TaskApplicationStatus } from '../models/application.models';
import { ApplicationApiServiceInterface } from './application-api.service.interface';

@Injectable({ providedIn: 'root' })
export class ApplicationApiService implements ApplicationApiServiceInterface {
  private readonly http = inject(HttpClient);
  getLaunchSelection(projectId: string): Promise<ApplicationLaunchSelection> {
    return firstValueFrom(this.http.get<ApplicationLaunchSelection>(`/api/projects/${projectId}/application-launch-provider`));
  }
  saveLaunchSelection(projectId: string, pluginId: string, expectedRevision: number): Promise<ApplicationLaunchSelection> {
    return firstValueFrom(this.http.put<ApplicationLaunchSelection>(`/api/projects/${projectId}/application-launch-provider`, { pluginId, expectedRevision, confirmed: true }));
  }
  getStatus(projectId: string, taskId: string): Promise<TaskApplicationStatus> {
    return firstValueFrom(this.http.get<TaskApplicationStatus>(this.url(projectId, taskId)));
  }
  getProfile(projectId: string): Promise<ApplicationProfile> {
    return firstValueFrom(this.http.get<ApplicationProfile>(`/api/projects/${projectId}/application-profile`));
  }
  getHandles(projectId: string): Promise<ProjectApplicationHandle[]> {
    return firstValueFrom(this.http.get<ProjectApplicationHandle[]>(`/api/projects/${projectId}/application-handles`));
  }
  getPanel(projectId: string): Promise<ApplicationPanelView> {
    return firstValueFrom(this.http.get<ApplicationPanelView>(`/api/projects/${projectId}/application-panel`));
  }
  savePanel(projectId: string, expectedRevision: number, expectedProfileVersion: string, definition: ApplicationPanelDefinition): Promise<ApplicationPanelView> {
    return firstValueFrom(this.http.put<ApplicationPanelView>(`/api/projects/${projectId}/application-panel`, { expectedRevision, expectedProfileVersion, definition }));
  }
  startPreset(projectId: string, taskId: string, presetId: string, expectedRevision: number, expectedProfileVersion: string): Promise<TaskApplicationStatus> {
    return firstValueFrom(this.http.post<TaskApplicationStatus>(`${this.url(projectId, taskId)}/launch-preset`, { presetId, expectedRevision, expectedProfileVersion }));
  }
  checkReadiness(projectId: string, taskId: string, expectedPanelRevision: number, expectedProfileVersion: string, expectedInstanceId: string): Promise<ApplicationReadinessReport> {
    return firstValueFrom(this.http.post<ApplicationReadinessReport>(`${this.url(projectId, taskId)}/check-readiness`, { expectedPanelRevision, expectedProfileVersion, expectedInstanceId }));
  }
  start(projectId: string, taskId: string, components?: string[]): Promise<TaskApplicationStatus> {
    return firstValueFrom(this.http.post<TaskApplicationStatus>(`${this.url(projectId, taskId)}/start`, components === undefined ? {} : { components }));
  }
  stop(projectId: string, taskId: string): Promise<TaskApplicationStatus> {
    return firstValueFrom(this.http.post<TaskApplicationStatus>(`${this.url(projectId, taskId)}/stop`, {}));
  }
  previewPortStop(projectId: string, taskId: string): Promise<ApplicationPortStopPlan> {
    return firstValueFrom(this.http.post<ApplicationPortStopPlan>(`${this.url(projectId, taskId)}/port-stop/preview`, {}));
  }
  confirmPortStop(projectId: string, taskId: string, confirmationId: string): Promise<TaskApplicationStatus> {
    return firstValueFrom(this.http.post<TaskApplicationStatus>(`${this.url(projectId, taskId)}/port-stop/confirm`, { confirmationId, confirmed: true }));
  }
  private url(projectId: string, taskId: string): string { return `/api/projects/${projectId}/tasks/${taskId}/application`; }
}
