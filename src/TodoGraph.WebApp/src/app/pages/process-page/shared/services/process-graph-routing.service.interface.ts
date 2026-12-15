import { InjectionToken } from '@angular/core';
import type { GraphRoutedEdge, ProcessGraphEdgeViewModel, ProcessGraphNodeViewModel } from '../../entities/process-graph.view-model';
import type { GraphSpacing } from '../../entities/process-graph-routing';

export interface ProcessGraphRoutingServiceInterface {
  initialize(): Promise<void>;
  route(nodes: ProcessGraphNodeViewModel[], edges: ProcessGraphEdgeViewModel[], scope: string): Map<string, GraphRoutedEdge>;
  isReady(scope: string): boolean;
  spacing(edges: ProcessGraphEdgeViewModel[], stageIds: string[], layout: 'compact' | 'horizontal'): GraphSpacing;
  pending(): boolean;
  error(): string | null;
  retry(): Promise<void>;
}

export const PROCESS_GRAPH_ROUTING = new InjectionToken<ProcessGraphRoutingServiceInterface>('PROCESS_GRAPH_ROUTING');
