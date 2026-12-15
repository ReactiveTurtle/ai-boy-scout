import { GRAPH_NODE_WIDTH, GRAPH_NODE_HEIGHT } from './process-graph.view-model';
import type { GraphPoint, ProcessGraphEdgeViewModel } from './process-graph.view-model';
import type { GraphLabelLayout } from './process-graph-route-labels';
import { processFlowCells } from './process-graph-flow-layout';

export interface GraphSpacing { columns: number[][]; rows: number[]; top: number; cells: { row: number; col: number }[]; }

export function defaultGraphPoint(index: number, spacing: GraphSpacing): GraphPoint {
  const { row, col } = spacing.cells[index];
  return { x: 24 + spacing.columns[row][col], y: spacing.top + spacing.rows[row] };
}

export function automaticGraphSpacing(stageIds: string[], edges: ProcessGraphEdgeViewModel[], labels: Map<string, GraphLabelLayout>,
  layout: 'compact' | 'horizontal'): GraphSpacing {
  const ids = [...stageIds, 'process-finish'];
  const cells = layout === 'horizontal' ? new Map(ids.map((id, col) => [id, { row: 0, col }])) : processFlowCells(ids, edges);
  const columns = Math.max(2, ...[...cells.values()].map(cell => cell.col + 1));
  const rowCount = Math.max(1, ...[...cells.values()].map(cell => cell.row + 1));
  const gaps = Array.from({ length: rowCount }, () => Array.from({ length: Math.max(0, columns - 1) }, () => new Set<string>()));
  const sides = Array.from({ length: rowCount }, () => Array.from({ length: Math.max(0, columns - 1) }, () => new Set<string>()));
  const vertical = Array.from({ length: Math.max(0, rowCount - 1) }, () => new Set<string>());
  const rowExtras = Array.from({ length: rowCount }, () => new Set<string>());
  const sideGap = (row: number, col: number, id: string): void => {
    const gap = sides[row][Math.min(col, columns - 2)]; if (gap) gap.add(id);
  };
  for (const edge of edges) {
    const from = cells.get(edge.sourceId); const to = cells.get(edge.targetId);
    if (!from || !to) continue;
    if (from.row === to.row && from.col !== to.col) {
      gaps[from.row][Math.min(from.col, to.col)].add(edge.id);
    } else if (from.row !== to.row) {
      vertical[from.row < to.row ? from.row : from.row - 1].add(edge.id);
      sideGap(from.row, from.col, edge.id);
    } else {
      rowExtras[from.row].add(edge.id); sideGap(from.row, from.col, edge.id);
    }
  }
  const bundle = (group: Set<string>, horizontal: boolean): { width: number; height: number } => {
    const boxes = [...group].map(id => labels.get(id)!);
    const between = Math.max(0, boxes.length - 1) * 18;
    return { width: (horizontal ? boxes.reduce((sum, box) => sum + box.width, 0) : Math.max(0, ...boxes.map(box => box.width))) + between,
      height: (horizontal ? Math.max(0, ...boxes.map(box => box.height)) : boxes.reduce((sum, box) => sum + box.height, 0)) + between };
  };
  const horizontal = gaps.map(row => row.map(group => bundle(group, true)));
  const rowText = horizontal.map((row, index) => Math.max(bundle(rowExtras[index], true).height, 0, ...row.map(group => group.height)));
  const columnOffsets = [0];
  for (let col = 0; col < columns - 1; col++) {
    const required = Math.max(80, ...horizontal.map(row => row[col].width + 32), ...sides.map(row => bundle(row[col], false).width + 32));
    columnOffsets.push(columnOffsets[col] + GRAPH_NODE_WIDTH + required);
  }
  const rows = [0];
  for (let row = 0; row < rowCount - 1; row++) rows.push(rows[row] + GRAPH_NODE_HEIGHT + Math.ceil(Math.max(80,
    bundle(vertical[row], false).height + 32, rowText[row] + rowText[row + 1] + 32)));
  return { columns: Array.from({ length: rowCount }, () => columnOffsets), rows, top: Math.max(90, Math.ceil(rowText[0] + 40)),
    cells: ids.map(id => cells.get(id)!) };
}

export function roundedPath(points: GraphPoint[]): string {
  if (!points.length) return '';
  let path = `M ${points[0].x} ${points[0].y}`;
  for (let i = 1; i < points.length - 1; i++) {
    const before = points[i - 1]; const corner = points[i]; const after = points[i + 1];
    const incoming = Math.abs(corner.x - before.x) + Math.abs(corner.y - before.y);
    const outgoing = Math.abs(after.x - corner.x) + Math.abs(after.y - corner.y);
    if (!incoming || !outgoing) continue;
    const radius = Math.min(8, incoming / 2, outgoing / 2);
    const start = { x: corner.x - (corner.x - before.x) / incoming * radius, y: corner.y - (corner.y - before.y) / incoming * radius };
    const end = { x: corner.x + (after.x - corner.x) / outgoing * radius, y: corner.y + (after.y - corner.y) / outgoing * radius };
    path += ` L ${start.x} ${start.y} Q ${corner.x} ${corner.y} ${end.x} ${end.y}`;
  }
  const last = points[points.length - 1];
  return `${path} L ${last.x} ${last.y}`;
}
