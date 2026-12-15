import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { firstValueFrom } from 'rxjs';
import { StageAutomationDefinition, StageAutomationView, StageScriptPlan } from '../models/stage-automation.models';
import { StageAutomationApiServiceInterface } from './stage-automation-api.service.interface';

@Injectable({ providedIn: 'root' })
export class StageAutomationApiService implements StageAutomationApiServiceInterface {
  private readonly http = inject(HttpClient);
  read(projectId: string): Promise<StageAutomationView> {
    return firstValueFrom(this.http.get<StageAutomationView>(`/api/projects/${projectId}/stage-automation`));
  }
  save(projectId: string, expectedRevision: number, definition: StageAutomationDefinition): Promise<StageAutomationView> {
    return firstValueFrom(this.http.put<StageAutomationView>(`/api/projects/${projectId}/stage-automation`, { expectedRevision, definition }));
  }
  history(projectId: string, taskId: string): Promise<StageScriptPlan[]> {
    return firstValueFrom(this.http.get<StageScriptPlan[]>(`/api/projects/${projectId}/tasks/${taskId}/stage-automation`));
  }
}
