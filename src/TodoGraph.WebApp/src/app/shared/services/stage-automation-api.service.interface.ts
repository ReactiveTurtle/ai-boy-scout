import { InjectionToken } from '@angular/core';
import { StageAutomationDefinition, StageAutomationView, StageScriptPlan } from '../models/stage-automation.models';

export interface StageAutomationApiServiceInterface {
  read(projectId: string): Promise<StageAutomationView>;
  save(projectId: string, expectedRevision: number, definition: StageAutomationDefinition): Promise<StageAutomationView>;
  history(projectId: string, taskId: string): Promise<StageScriptPlan[]>;
}
export const STAGE_AUTOMATION_API = new InjectionToken<StageAutomationApiServiceInterface>('STAGE_AUTOMATION_API');
