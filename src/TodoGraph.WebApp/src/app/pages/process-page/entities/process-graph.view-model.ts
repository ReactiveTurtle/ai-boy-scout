import { ProcessModel } from '../../../shared/models/todo-graph.models';
import { StageDraftModel } from './process.model';
import { defaultGraphPoint, GraphSpacing } from './process-graph-routing';

export interface GraphPoint { x: number; y: number; }
export type GraphPositions = Record<string, GraphPoint>;
export interface GraphRoutedEdge {
  sourceLabel: string;
  points: GraphPoint[];
  path: string;
  labelX: number;
  labelY: number;
  labelLines: string[];
  labelLineHeight: number;
  labelAnchor: GraphPoint;
  labelLeaderEnd: GraphPoint;
  labelBounds: { left: number; right: number; top: number; bottom: number; };
}
export type GraphRoutingFunction = (nodes: ProcessGraphNodeViewModel[], edges: ProcessGraphEdgeViewModel[]) => Map<string, GraphRoutedEdge>;
export const GRAPH_NODE_WIDTH = 238;
export const GRAPH_NODE_HEIGHT = 144;

export interface ProcessGraphNodeViewModel extends GraphPoint {
  id: string;
  title: string;
  subtitle: string;
  terminal: boolean;
  start: boolean;
  approval: boolean;
  modelLabel: string;
  variantLabel: string;
  profileTitle: string;
}

export interface ProcessGraphEdgeViewModel {
  id: string;
  sourceId: string;
  targetId: string;
  routeKey: string;
  label: string;
  kind: 'next' | 'route' | 'revision';
  path: string;
  labelX: number;
  labelY: number;
  labelLines: string[];
  labelLineHeight: number;
  labelAnchor: GraphPoint;
  labelLeaderEnd: GraphPoint;
  labelBounds: GraphRoutedEdge['labelBounds'];
}

export interface ProcessGraphViewModel {
  nodes: ProcessGraphNodeViewModel[];
  edges: ProcessGraphEdgeViewModel[];
  width: number;
  height: number;
  minX: number;
  minY: number;
}

// This projection follows the same explicit-route / legacy-next semantics as ProcessRun.
export function buildProcessGraph(process: ProcessModel, drafts: Record<string, StageDraftModel>, positions: GraphPositions,
  routeGraph: GraphRoutingFunction, spacingFor: (edges: ProcessGraphEdgeViewModel[], stageIds: string[], layout: 'compact' | 'horizontal') => GraphSpacing,
  layout: 'compact' | 'horizontal'): ProcessGraphViewModel {
  const stages = [...process.blocks].sort((a, b) => a.position - b.position).flatMap(block =>
    [...block.stages].sort((a, b) => a.position - b.position).map(stage => ({
      stage, draft: drafts[stage.id],
    })));
  const edges: ProcessGraphEdgeViewModel[] = [];
  const finishId = 'process-finish';
  const add = (sourceId: string, targetId: string, key: string, label: string, kind: ProcessGraphEdgeViewModel['kind']): void => {
    edges.push({ id: `${sourceId}:${key}`, sourceId, targetId, routeKey: key, label,
      labelLines: [label], labelLineHeight: 0, labelAnchor: { x: 0, y: 0 }, labelLeaderEnd: { x: 0, y: 0 },
      labelBounds: { left: 0, right: 0, top: 0, bottom: 0 }, kind, path: '', labelX: 0, labelY: 0 });
  };
  stages.forEach(({ stage, draft }, index) => {
    const workflow = draft ? draft.workflow : stage.workflow;
    if (workflow) {
      for (const route of workflow.transitions) {
        const countBased = workflow.routing === 'OutgoingCount';
        add(stage.id, route.targetStageId ?? finishId, route.id,
          countBased ? workflow.transitions.length === 1 ? 'Безусловный переход' : route.condition?.trim() || 'Укажите условие связи' : route.label ?? '',
          countBased ? workflow.transitions.length === 1 ? 'next' : 'route' : workflow.routing === 'Conditions' || route.requiresCompletion ? 'route' : 'revision');
      }
    } else {
      add(stage.id, stages[index + 1]?.stage.id ?? finishId, 'next', index + 1 < stages.length ? 'Далее' : 'Завершить', 'next');
      const target = draft ? draft.backwardTargetStageId : stage.backwardLink?.targetStageId;
      if (target) add(stage.id, target, 'repeat', `Повтор · до ${draft?.maxRepeats ?? stage.backwardLink!.maxRepeats}`, 'revision');
    }
  });
  const spacing = spacingFor(edges, stages.map(item => item.stage.id), layout);
  const startStageId = process.startStageId ?? stages[0]?.stage.id;
  const nodes: ProcessGraphNodeViewModel[] = stages.map(({ stage, draft }, index) => {
    const model = (draft ? draft.modelOverride : stage.openCodeModelOverride) || process.openCodeModel;
    const variant = (draft ? draft.variantOverride : stage.openCodeVariantOverride) || process.openCodeVariant;
    return {
      id: stage.id, title: draft?.title || stage.title, subtitle: 'Этап',
      terminal: false, start: stage.id === startStageId, approval: !!((draft ? draft.workflow : stage.workflow)?.requiresApproval ||
        (draft ? draft.workflow : stage.workflow)?.transitions.some(route => route.requiresApproval)),
      modelLabel: model ? model.slice(model.indexOf('/') + 1) : 'Модель не настроена',
      variantLabel: variant || 'по умолчанию',
      profileTitle: `Модель: ${model || 'не настроена'} · вариант: ${variant || 'по умолчанию'}`,
      ...(positions[stage.id] ?? defaultGraphPoint(index, spacing)),
    };
  });
  // Finish is a canvas element, not an effect of an incoming connection.
  // Keeping it visible does not create a route or change execution semantics.
  nodes.push({
    id: finishId, title: 'Процесс завершён', subtitle: 'Конец', terminal: true, start: false, approval: false,
    modelLabel: '', variantLabel: '', profileTitle: '',
    ...(positions[finishId] ?? defaultGraphPoint(stages.length, spacing)),
  });
  const ids = new Set(nodes.map(node => node.id));
  const validEdges = edges.filter(edge => ids.has(edge.sourceId) && ids.has(edge.targetId));
  placeMissingNodes(nodes, validEdges, positions);
  const routePoints: GraphPoint[] = [];
  const routes = routeGraph(nodes, validEdges);
  for (const edge of validEdges) {
    const routed = routes.get(edge.id)!;
    edge.path = routed.path;
    edge.labelX = routed.labelX;
    edge.labelY = routed.labelY;
    edge.labelLines = routed.labelLines; edge.labelLineHeight = routed.labelLineHeight;
    edge.labelAnchor = routed.labelAnchor; edge.labelLeaderEnd = routed.labelLeaderEnd; edge.labelBounds = routed.labelBounds;
    routePoints.push(...routed.points, { x: routed.labelBounds.left, y: routed.labelBounds.top },
      { x: routed.labelBounds.right, y: routed.labelBounds.bottom });
  }
  const leftEdges = [...nodes.map(node => node.x - 24), ...routePoints.map(point => point.x - 16)];
  const topEdges = [...nodes.map(node => node.y - 24), ...routePoints.map(point => point.y - 16)];
  const minX = leftEdges.length ? Math.min(...leftEdges) : 0;
  const minY = topEdges.length ? Math.min(...topEdges) : 0;
  return {
    nodes, edges: validEdges,
    minX, minY,
    width: Math.max(700, ...nodes.map(node => node.x + GRAPH_NODE_WIDTH + 64 - minX), ...routePoints.map(point => point.x + 64 - minX)),
    height: Math.max(380, ...nodes.map(node => node.y + GRAPH_NODE_HEIGHT + 64 - minY), ...routePoints.map(point => point.y + 64 - minY)),
  };
}

// A saved layout predates newly inserted stages. Place only the missing cards;
// mixing their new automatic ranks with old coordinates can overlap existing cards
// or send a new stage thousands of pixels away from an otherwise horizontal flow.
function placeMissingNodes(nodes: ProcessGraphNodeViewModel[], edges: ProcessGraphEdgeViewModel[], positions: GraphPositions): void {
  const placed = nodes.filter(node => positions[node.id]);
  if (!placed.length) return;
  const vertical = Math.max(...placed.map(node => node.y)) - Math.min(...placed.map(node => node.y)) >
    Math.max(...placed.map(node => node.x)) - Math.min(...placed.map(node => node.x));
  const byId = new Map(nodes.map(node => [node.id, node]));
  const overlaps = (one: GraphPoint, two: GraphPoint): boolean => Math.abs(one.x - two.x) < GRAPH_NODE_WIDTH + 24 &&
    Math.abs(one.y - two.y) < GRAPH_NODE_HEIGHT + 24;
  const free = (point: GraphPoint): boolean => !placed.some(other => overlaps(point, other));
  for (const node of nodes.filter(node => !positions[node.id])) {
    const incoming = edges.find(edge => edge.targetId === node.id && edge.kind !== 'revision' && positions[edge.sourceId]);
    const anchor = incoming ? byId.get(incoming.sourceId)! : null;
    const side = anchor ? [{ x: anchor.x - GRAPH_NODE_WIDTH - 80, y: anchor.y },
      { x: anchor.x + GRAPH_NODE_WIDTH + 80, y: anchor.y }] : [];
    const below = anchor ? [{ x: anchor.x, y: anchor.y + GRAPH_NODE_HEIGHT + 80 },
      { x: anchor.x, y: anchor.y - GRAPH_NODE_HEIGHT - 80 }] : [];
    const candidates = anchor ? (vertical ? [...side, ...below] : [...below, ...side]) : [{ x: node.x, y: node.y }];
    const point = candidates.find(free) ?? { ...candidates[0] };
    while (!free(point)) point.x = Math.max(...placed.filter(other => overlaps(point, other)).map(other => other.x + GRAPH_NODE_WIDTH + 80));
    node.x = point.x; node.y = point.y; placed.push(node);
  }
}
