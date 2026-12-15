import { GRAPH_NODE_WIDTH, GRAPH_NODE_HEIGHT } from './process-graph.view-model';
import type { GraphPoint, GraphRoutedEdge, ProcessGraphEdgeViewModel, ProcessGraphNodeViewModel } from './process-graph.view-model';
import { roundedPath } from './process-graph-routing';

export interface GraphLabelFont { font: string; size: number; lineHeight: number; }
export interface GraphLabelLayout { lines: string[]; width: number; height: number; }
interface Rect { left: number; right: number; top: number; bottom: number; }
interface Segment { a: GraphPoint; b: GraphPoint; edgeId: string; }
interface Candidate { x: number; y: number; bounds: Rect; anchor: GraphPoint; score: number; }
export type LabelMeasurer = (text: string) => number;

// Each source character belongs to exactly one line (including spaces). Long words
// break at code-point boundaries instead of losing their suffix or a surrogate.
export function fullLabelLines(text: string, measure: LabelMeasurer): string[] {
  const chars = Array.from(text); const lines: string[] = [];
  let start = 0;
  while (start < chars.length) {
    const newline = chars.indexOf('\n', start);
    let low = start; let high = newline < 0 ? chars.length : newline + 1;
    while (low < high) {
      const middle = Math.ceil((low + high) / 2);
      if (measure(chars.slice(start, middle).join('')) <= 260) low = middle; else high = middle - 1;
    }
    let end = low;
    if (end < chars.length && chars[end - 1] !== '\n') {
      for (let index = end - 1; index > start; index--) if (/\s/u.test(chars[index])) { end = index + 1; break; }
    }
    end = Math.max(start + 1, end);
    lines.push(chars.slice(start, end).join('')); start = end;
  }
  return lines.length ? lines : [''];
}

export function labelLeaderEnd(anchor: GraphPoint, bounds: Rect): GraphPoint {
  return { x: Math.max(bounds.left, Math.min(bounds.right, anchor.x)), y: Math.max(bounds.top, Math.min(bounds.bottom, anchor.y)) };
}

export function makeGraphLabel(text: string, points: GraphPoint[], bounds: Rect, anchor: GraphPoint,
  lines: string[], font: GraphLabelFont): GraphRoutedEdge {
  return { sourceLabel: text, points, path: roundedPath(points), labelX: (bounds.left + bounds.right) / 2,
    labelY: bounds.top + 8 + font.size, labelLines: lines, labelLineHeight: font.lineHeight,
    labelBounds: bounds, labelAnchor: anchor, labelLeaderEnd: labelLeaderEnd(anchor, bounds) };
}

export function decorateGraphRoutes(nodes: ProcessGraphNodeViewModel[], edges: ProcessGraphEdgeViewModel[], paths: Map<string, GraphPoint[]>,
  previous: Map<string, GraphRoutedEdge>, font: GraphLabelFont, layouts: Map<string, GraphLabelLayout>): Map<string, GraphRoutedEdge> {
  const occupied: Rect[] = [];
  const boxes = nodes.map(node => ({ left: node.x - 5, right: node.x + GRAPH_NODE_WIDTH + 5,
    top: node.y - 5, bottom: node.y + GRAPH_NODE_HEIGHT + 5 }));
  const segments: Segment[] = [];
  for (const [edgeId, points] of paths) for (let i = 1; i < points.length; i++) segments.push({ a: points[i - 1], b: points[i], edgeId });
  const result = new Map<string, GraphRoutedEdge>();
  const free = (rect: Rect): boolean => !boxes.some(box => overlaps(rect, box)) && !occupied.some(box => overlaps(rect, box)) &&
    !segments.some(segment => crosses(rect, segment));
  for (const edge of edges) {
    const old = previous.get(edge.id); const points = paths.get(edge.id)!;
    if (old?.sourceLabel !== edge.label || points.length !== old.points.length ||
      points.some((point, i) => point.x !== old.points[i].x || point.y !== old.points[i].y) || !free(old.labelBounds)) continue;
    occupied.push(old.labelBounds); result.set(edge.id, old);
  }
  const allPoints = [...nodes.map(node => ({ x: node.x, y: node.y })), ...[...paths.values()].flat()];
  const left = Math.min(0, ...allPoints.map(point => point.x)) - 40;
  const right = Math.max(0, ...allPoints.map(point => point.x + GRAPH_NODE_WIDTH)) + 40;
  const top = Math.min(0, ...allPoints.map(point => point.y)) - 40;
  const bottom = Math.max(0, ...allPoints.map(point => point.y + GRAPH_NODE_HEIGHT)) + 40;
  for (const edge of edges) {
    if (result.has(edge.id)) continue;
    const points = paths.get(edge.id)!;
    const { lines, width, height } = layouts.get(edge.id)!;
    const own = segments.filter(segment => segment.edgeId === edge.id).sort((a, b) => length(b) - length(a));
    let best: Candidate | null = null;
    const consider = (x: number, y: number, anchor: GraphPoint, score: number): void => {
      const bounds = { left: x - width / 2, right: x + width / 2, top: y - height / 2, bottom: y + height / 2 };
      if ((!best || score < best.score) && free(bounds)) best = { x, y, bounds, anchor, score };
    };
    own.forEach((segment, rank) => {
      if (length(segment) < 18) return;
      if (best && rank * 5 + 12 >= best.score) return;
      const horizontal = segment.a.y === segment.b.y;
      const slots = Math.min(edges.length + 1, Math.max(1, Math.floor(length(segment) / ((horizontal ? width : height) + 18))));
      const fractions = [...new Set([.5, .25, .75, ...Array.from({ length: slots }, (_, index) => (index + .5) / slots)])];
      for (const fraction of fractions) for (const gap of [12, 28, 52, 88]) for (const side of [-1, 1]) {
        const inset = Math.min(10, length(segment) / 2);
        const along = Math.max(inset, Math.min(length(segment) - inset, length(segment) * fraction)) / length(segment);
        const anchor = { x: segment.a.x + (segment.b.x - segment.a.x) * along, y: segment.a.y + (segment.b.y - segment.a.y) * along };
        consider(anchor.x + (horizontal ? 0 : side * (width / 2 + gap)), anchor.y + (horizontal ? side * (height / 2 + gap) : 0),
          anchor, rank * 5 + gap + (fraction === .5 ? 0 : 3) + (side < 0 ? 0 : 1));
      }
    });
    // Full text has priority over compactness: an unbounded outside lane is always
    // available, so even a dense graph never forces ellipsis or masks a route.
    const segment = own[0];
    const anchor = segment ? { x: (segment.a.x + segment.b.x) / 2, y: (segment.a.y + segment.b.y) / 2 } : points[0];
    for (let ring = 0; !best; ring++) {
      consider(left - width / 2 - ring * (width + 20), anchor.y, anchor, 10000 + ring);
      consider(right + width / 2 + ring * (width + 20), anchor.y, anchor, 10001 + ring);
      consider(anchor.x, top - height / 2 - ring * (height + 20), anchor, 10002 + ring);
      consider(anchor.x, bottom + height / 2 + ring * (height + 20), anchor, 10003 + ring);
    }
    const label = best as Candidate;
    occupied.push(label.bounds);
    result.set(edge.id, makeGraphLabel(edge.label, points, label.bounds, label.anchor, lines, font));
  }
  return result;
}

function length(segment: Segment): number { return Math.abs(segment.a.x - segment.b.x) + Math.abs(segment.a.y - segment.b.y); }
function overlaps(one: Rect, two: Rect): boolean {
  return one.left < two.right + 5 && one.right > two.left - 5 && one.top < two.bottom + 4 && one.bottom > two.top - 4;
}
function crosses(rect: Rect, segment: Segment): boolean {
  return segment.a.x === segment.b.x
    ? segment.a.x > rect.left - 3 && segment.a.x < rect.right + 3 && Math.max(segment.a.y, segment.b.y) > rect.top - 3 && Math.min(segment.a.y, segment.b.y) < rect.bottom + 3
    : segment.a.y > rect.top - 3 && segment.a.y < rect.bottom + 3 && Math.max(segment.a.x, segment.b.x) > rect.left - 3 && Math.min(segment.a.x, segment.b.x) < rect.right + 3;
}
