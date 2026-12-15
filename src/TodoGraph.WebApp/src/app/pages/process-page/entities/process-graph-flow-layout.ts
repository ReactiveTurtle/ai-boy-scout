import type { ProcessGraphEdgeViewModel } from './process-graph.view-model';

export interface GraphCell { row: number; col: number; }

// Stage order breaks feedback cycles, but links (not groups of five) determine the layout.
export function processFlowCells(ids: string[], edges: ProcessGraphEdgeViewModel[]): Map<string, GraphCell> {
  const order = new Map(ids.map((id, index) => [id, index]));
  const incoming = new Map(ids.map(id => [id, [] as string[]]));
  const outgoing = new Map(ids.map(id => [id, [] as string[]]));
  for (const edge of edges) {
    const from = order.get(edge.sourceId); const to = order.get(edge.targetId);
    if (from === undefined || to === undefined || to <= from || edge.kind === 'revision') continue;
    incoming.get(edge.targetId)!.push(edge.sourceId);
    outgoing.get(edge.sourceId)!.push(edge.targetId);
  }
  const reachesFinish = new Set<string>();
  if (order.has('process-finish')) reachesFinish.add('process-finish');
  for (const id of [...ids].reverse()) {
    if (outgoing.get(id)!.some(target => reachesFinish.has(target))) reachesFinish.add(id);
  }
  const spine = new Set<string>();
  let current: string | undefined = ids[0];
  while (current) {
    spine.add(current);
    const targets: string[] = outgoing.get(current)!;
    current = targets.find(target => reachesFinish.has(target)) ?? targets[0];
  }
  if (order.has('process-finish')) spine.add('process-finish');
  const cells = new Map<string, GraphCell>();
  const occupied = new Map<number, Set<number>>();
  for (const id of ids) {
    const parents = incoming.get(id)!.map(parent => cells.get(parent)!);
    const row = id === 'process-finish' ? Math.max(-1, ...[...cells.values()].map(cell => cell.row)) + 1
      : parents.length ? Math.max(...parents.map(parent => parent.row + 1)) : 0;
    const used = occupied.get(row) ?? new Set<number>();
    let col = spine.has(id) ? 0 : Math.max(1, parents.find(parent => parent.col > 0)?.col ?? 1);
    while (used.has(col)) col++;
    used.add(col); occupied.set(row, used); cells.set(id, { row, col });
  }
  return cells;
}
