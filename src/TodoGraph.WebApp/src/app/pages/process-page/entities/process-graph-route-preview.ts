import { GRAPH_NODE_HEIGHT as height, GRAPH_NODE_WIDTH as width } from './process-graph.view-model';
import type { GraphPoint, GraphRoutedEdge, ProcessGraphEdgeViewModel, ProcessGraphNodeViewModel } from './process-graph.view-model';
import type { GraphRoutingSnapshot } from './process-graph-routing.messages';
import { GraphLabelFont, GraphLabelLayout, labelLeaderEnd, makeGraphLabel } from './process-graph-route-labels';
import { roundedPath } from './process-graph-routing';

// Only elastic endpoint adjustment runs on the UI thread. The worker always
// replaces it with the complete global solution, without hiding any connections.
export function previewGraphRoutes(nodes: ProcessGraphNodeViewModel[], edges: ProcessGraphEdgeViewModel[], snapshot: GraphRoutingSnapshot | null,
  font: GraphLabelFont, labels: Map<string, GraphLabelLayout>): Map<string, GraphRoutedEdge> {
  const byId = new Map(nodes.map(node => [node.id, node]));
  const oldNodes = new Map(snapshot?.job.nodes.map(node => [node.id, node]));
  const oldEdges = new Map(snapshot?.job.edges.map(edge => [edge.id, edge]));
  const result = new Map<string, GraphRoutedEdge>();
  for (const edge of edges) {
    const oldEdge = oldEdges.get(edge.id); const old = snapshot?.routes.get(edge.id);
    const layout = labels.get(edge.id)!;
    const sameLabel = old?.sourceLabel === edge.label && old.labelBounds.right - old.labelBounds.left === layout.width &&
      old.labelBounds.bottom - old.labelBounds.top === layout.height && old.labelLineHeight === font.lineHeight;
    const source = byId.get(edge.sourceId)!; const target = byId.get(edge.targetId)!;
    let points: GraphPoint[];
    if (old && oldEdge?.sourceId === edge.sourceId && oldEdge.targetId === edge.targetId) {
      const beforeSource = oldNodes.get(edge.sourceId)!; const beforeTarget = oldNodes.get(edge.targetId)!;
      const ds = { x: source.x - beforeSource.x, y: source.y - beforeSource.y };
      const dt = { x: target.x - beforeTarget.x, y: target.y - beforeTarget.y };
      if (!ds.x && !ds.y && !dt.x && !dt.y && sameLabel) { result.set(edge.id, old); continue; }
      points = old.points.map(point => ({ ...point }));
      const firstHorizontal = points[0].y === points[1].y; const end = points.length - 1;
      const lastHorizontal = points[end].y === points[end - 1].y;
      points[0].x += ds.x; points[0].y += ds.y; points[end].x += dt.x; points[end].y += dt.y;
      if (points.length <= 3) points = [points[0], firstHorizontal ? { x: points[end].x, y: points[0].y } : { x: points[0].x, y: points[end].y }, points[end]];
      else {
        if (firstHorizontal) points[1].y += ds.y; else points[1].x += ds.x;
        if (lastHorizontal) points[end - 1].y += dt.y; else points[end - 1].x += dt.x;
      }
      if (sameLabel) {
        const anchor = nearestPoint(old.labelAnchor, points);
        result.set(edge.id, { ...old, points, path: roundedPath(points), labelAnchor: anchor, labelLeaderEnd: labelLeaderEnd(anchor, old.labelBounds) });
        continue;
      }
    } else {
      const start = { x: source.x + width, y: source.y + height / 2 };
      const end = { x: target.x, y: target.y + height / 2 };
      const middle = (start.x + end.x) / 2;
      points = [start, { x: middle, y: start.y }, { x: middle, y: end.y }, end];
    }
    const { lines, width: labelWidth, height: labelHeight } = layout;
    const anchor = points[1];
    const bounds = { left: anchor.x - labelWidth / 2, right: anchor.x + labelWidth / 2, top: anchor.y - labelHeight - 12, bottom: anchor.y - 12 };
    result.set(edge.id, makeGraphLabel(edge.label, points, bounds, anchor, lines, font));
  }
  return result;
}

function nearestPoint(anchor: GraphPoint, points: GraphPoint[]): GraphPoint {
  let best = points[0]; let distance = Infinity;
  for (let i = 1; i < points.length; i++) {
    const a = points[i - 1]; const b = points[i];
    const point = { x: Math.max(Math.min(a.x, b.x), Math.min(Math.max(a.x, b.x), anchor.x)),
      y: Math.max(Math.min(a.y, b.y), Math.min(Math.max(a.y, b.y), anchor.y)) };
    const next = (point.x - anchor.x) ** 2 + (point.y - anchor.y) ** 2;
    if (next < distance) { distance = next; best = point; }
  }
  return best;
}
