import type { GraphLabelFont, GraphLabelLayout } from './process-graph-route-labels';
import type { GraphRoutedEdge, ProcessGraphEdgeViewModel, ProcessGraphNodeViewModel } from './process-graph.view-model';

export interface GraphRoutingJob {
  type: 'route'; id: number; key: string; scope: string;
  nodes: ProcessGraphNodeViewModel[]; edges: ProcessGraphEdgeViewModel[]; font: GraphLabelFont;
  labels: Map<string, GraphLabelLayout>;
}
export type GraphWorkerRequest = { type: 'initialize' } | GraphRoutingJob;
export type GraphWorkerResponse = { type: 'ready' } | { type: 'error'; message: string } |
  { type: 'routed'; id: number; routes: Map<string, GraphRoutedEdge>; duration: number; detail: Record<string, number> };
export interface GraphRoutingSnapshot { job: GraphRoutingJob; routes: Map<string, GraphRoutedEdge>; }
