import { InjectionToken, Signal } from '@angular/core';
import { TaskPanel } from '../models/project-navigation.models';

export interface ProjectNavigationServiceInterface {
  readonly lastUrl: Signal<string>;
  remember(url: string): void;
  resume(): Promise<string>;
  taskPanel(projectId: string, taskId: string): TaskPanel;
  saveTaskPanel(projectId: string, taskId: string, panel: TaskPanel): void;
}

export const PROJECT_NAVIGATION = new InjectionToken<ProjectNavigationServiceInterface>('PROJECT_NAVIGATION');
