import { InjectionToken } from '@angular/core';
import { GraphPositions } from '../../entities/process-graph.view-model';

export interface ProcessGraphLayoutServiceInterface {
  load(processId: string): GraphPositions;
  save(processId: string, positions: GraphPositions): void;
  clear(processId: string): void;
}

export const PROCESS_GRAPH_LAYOUT = new InjectionToken<ProcessGraphLayoutServiceInterface>('PROCESS_GRAPH_LAYOUT');
