import type { AvoidRuntime, AvoidShape, AvoidConnection, AvoidRouter } from 'libavoid-js';
import { GRAPH_NODE_HEIGHT as height, GRAPH_NODE_WIDTH as width, GraphPoint, GraphRoutedEdge, ProcessGraphEdgeViewModel, ProcessGraphNodeViewModel } from './process-graph.view-model';
import { decorateGraphRoutes, GraphLabelFont, GraphLabelLayout } from './process-graph-route-labels';

interface Endpoint { key: string; nodeId: string; otherId: string; classId: number; }
type Side = 'left' | 'right' | 'top' | 'bottom';
interface PinPlan { nodeId: string; classId: number; x: number; y: number; direction: number; }
interface RoutingSession {
  key: string;
  router: AvoidRouter;
  shapes: Map<string, AvoidShape>;
  connectors: Map<string, AvoidConnection>;
  positions: Map<string, GraphPoint>;
}

export class ProcessGraphRoutingEngine {
  private static engine: Promise<AvoidRuntime> | null = null;
  private runtime: AvoidRuntime | null = null;
  private initialization: Promise<void> | null = null;
  private lastKey = '';
  private lastRoutes = new Map<string, GraphRoutedEdge>();
  private readonly sessions: Record<'all' | 'fixed', RoutingSession | null> = { all: null, fixed: null };
  private rebuilds = 0;
  private nativeMoves = 0;
  private fontKey = '';

  initialize(): Promise<void> {
    this.initialization ??= this.load().catch(error => { this.initialization = null; throw error; });
    return this.initialization;
  }

  private async load(): Promise<void> {
    ProcessGraphRoutingEngine.engine ??= (async () => {
      const { AvoidLib } = await import('libavoid-js');
      await AvoidLib.load('/routing/libavoid.wasm');
      return AvoidLib.getInstance();
    })().catch(error => { ProcessGraphRoutingEngine.engine = null; throw error; });
    this.runtime = await ProcessGraphRoutingEngine.engine;
  }

  route(nodes: ProcessGraphNodeViewModel[], edges: ProcessGraphEdgeViewModel[], font: GraphLabelFont, labels: Map<string, GraphLabelLayout>): Map<string, GraphRoutedEdge> {
    const fontKey = JSON.stringify([font, [...labels]]);
    if (this.fontKey !== fontKey) { this.fontKey = fontKey; this.lastRoutes.clear(); this.lastKey = ''; }
    const key = JSON.stringify([nodes.map(node => [node.id, node.x, node.y]), edges.map(edge => [edge.id, edge.sourceId, edge.targetId, edge.label])]);
    if (key === this.lastKey) return this.lastRoutes;
    const started = performance.now();
    this.rebuilds = 0; this.nativeMoves = 0;
    const initial = this.routeNative(nodes, edges.filter(edge => edge.sourceId !== edge.targetId), null);
    const byId = new Map(nodes.map(node => [node.id, node]));
    const sides = new Map<string, Side>();
    for (const edge of edges) {
      if (edge.sourceId === edge.targetId) {
        // A self-loop needs distinct ends, not the same shared discovery port.
        sides.set(`${edge.id}:source`, 'right'); sides.set(`${edge.id}:target`, 'bottom');
        continue;
      }
      const points = initial.get(edge.id)!;
      sides.set(`${edge.id}:source`, this.sideFor(byId.get(edge.sourceId)!, points[0]));
      sides.set(`${edge.id}:target`, this.sideFor(byId.get(edge.targetId)!, points[points.length - 1]));
    }
    const paths = this.routeNative(nodes, edges, sides);
    const routes = decorateGraphRoutes(nodes, edges, paths, this.lastRoutes, font, labels);
    const labelsReused = edges.filter(edge => routes.get(edge.id) === this.lastRoutes.get(edge.id)).length;
    this.lastKey = key; this.lastRoutes = routes;
    performance.clearMeasures('todograph.graph.route');
    performance.measure('todograph.graph.route', { start: started, end: performance.now(), detail: {
      rebuilds: this.rebuilds, nativeMoves: this.nativeMoves, labelsReused, nodes: nodes.length, edges: edges.length,
    } });
    return routes;
  }

  dispose(): void {
    if (!this.runtime) return;
    this.destroySession('all', this.runtime); this.destroySession('fixed', this.runtime);
    this.lastRoutes.clear();
  }

  private sideFor(node: ProcessGraphNodeViewModel, point: GraphPoint): Side {
    const distances: [Side, number][] = [['left', Math.abs(point.x - node.x)], ['right', Math.abs(point.x - node.x - width)],
      ['top', Math.abs(point.y - node.y)], ['bottom', Math.abs(point.y - node.y - height)]];
    return distances.sort((a, b) => a[1] - b[1])[0][0];
  }

  private routeNative(nodes: ProcessGraphNodeViewModel[], edges: ProcessGraphEdgeViewModel[], sides: Map<string, Side> | null): Map<string, GraphPoint[]> {
    const avoid = this.runtime;
    if (!avoid) throw new Error('Модуль расчёта связей ещё не загружен.');
    const phase = sides ? 'fixed' : 'all';
    const byId = new Map(nodes.map(node => [node.id, node]));
    const ends = new Map<string, Endpoint>();
    const incident = new Map(nodes.map(node => [node.id, [] as Endpoint[]]));
    edges.forEach((edge, index) => {
      for (const [suffix, nodeId, otherId, offset] of [
        ['source', edge.sourceId, edge.targetId, 0], ['target', edge.targetId, edge.sourceId, 1],
      ] as const) {
        const endpoint = { key: `${edge.id}:${suffix}`, nodeId, otherId, classId: sides ? index * 2 + offset + 1 : 1 };
        ends.set(endpoint.key, endpoint); incident.get(nodeId)!.push(endpoint);
      }
    });
    const plans: PinPlan[] = [];
    for (const node of nodes) for (const side of ['left', 'right', 'top', 'bottom'] as const) {
      const horizontal = side === 'top' || side === 'bottom';
      const ordered = incident.get(node.id)!.filter(endpoint => !sides || sides.get(endpoint.key) === side).sort((a, b) => {
        const one = byId.get(a.otherId)!; const two = byId.get(b.otherId)!;
        return (horizontal ? one.x - two.x || one.y - two.y : one.y - two.y || one.x - two.x) || a.key.localeCompare(b.key);
      });
      ordered.forEach((endpoint, rank) => {
        // Side discovery needs only four shared candidate pins per card, not
        // four alternatives per connection end (1200 pins for 150 edges).
        if (!sides && rank > 0) return;
        const fraction = sides ? (rank + 1) / (ordered.length + 1) : .5;
        plans.push({ nodeId: node.id, classId: endpoint.classId,
          x: horizontal ? (14 + fraction * (width - 28)) / width : side === 'left' ? 0 : 1,
          y: horizontal ? side === 'top' ? 0 : 1 : (14 + fraction * (height - 28)) / height,
          direction: side === 'left' ? avoid.ConnDirLeft : side === 'right' ? avoid.ConnDirRight : side === 'top' ? avoid.ConnDirUp : avoid.ConnDirDown });
      });
    }
    const key = JSON.stringify([nodes.map(node => node.id), edges.map(edge => [edge.id, edge.sourceId, edge.targetId]), plans]);
    let session = this.sessions[phase];
    if (!session || session.key !== key) {
      this.destroySession(phase, avoid);
      session = this.createSession(avoid, nodes, edges, ends, plans, key, sides !== null);
      this.sessions[phase] = session;
      this.rebuilds++;
    } else {
      for (const node of nodes) {
        const previous = session.positions.get(node.id)!;
        if (previous.x === node.x && previous.y === node.y) continue;
        session.router.moveShape(session.shapes.get(node.id)!, node.x - previous.x, node.y - previous.y);
        session.positions.set(node.id, { x: node.x, y: node.y });
        this.nativeMoves++;
      }
    }
    try {
      session.router.processTransaction();
      const paths = new Map<string, GraphPoint[]>();
      for (const [id, connector] of session.connectors) {
        const line = connector.displayRoute(); const points: GraphPoint[] = [];
        for (let index = 0; index < line.size(); index++) {
          const point = line.get_ps(index);
          if (Number.isFinite(point.x) && Number.isFinite(point.y)) points.push({ x: point.x, y: point.y });
        }
        if (points.length < 2) throw new Error('Не удалось проложить связь. Разведите перекрывающиеся узлы.');
        paths.set(id, points);
      }
      return paths;
    } catch (error) { this.destroySession(phase, avoid); throw error; }
  }

  private createSession(avoid: AvoidRuntime, nodes: ProcessGraphNodeViewModel[], edges: ProcessGraphEdgeViewModel[], ends: Map<string, Endpoint>, plans: PinPlan[], key: string, fixed: boolean): RoutingSession {
    const router = new avoid.Router(avoid.OrthogonalRouting);
    try {
      router.setRoutingParameter(avoid.segmentPenalty, 35);
      router.setRoutingParameter(avoid.crossingPenalty, 2000);
      router.setRoutingParameter(avoid.fixedSharedPathPenalty, 10000);
      router.setRoutingParameter(avoid.idealNudgingDistance, 18);
      router.setRoutingParameter(avoid.shapeBufferDistance, 16);
      router.setRoutingOption(avoid.nudgeOrthogonalSegmentsConnectedToShapes, fixed);
      router.setRoutingOption(avoid.penaliseOrthogonalSharedPathsAtConnEnds, fixed);
      router.setRoutingOption(avoid.nudgeOrthogonalTouchingColinearSegments, true);
      router.setRoutingOption(avoid.nudgeSharedPathsWithCommonEndPoint, true);
      const shapes = new Map<string, AvoidShape>();
      nodes.forEach((node, index) => {
        const topLeft = new avoid.Point(node.x, node.y); const bottomRight = new avoid.Point(node.x + width, node.y + height);
        const rectangle = new avoid.Rectangle(topLeft, bottomRight);
        shapes.set(node.id, new avoid.ShapeRef(router, rectangle, index + 1));
        avoid.destroy(rectangle); avoid.destroy(topLeft); avoid.destroy(bottomRight);
      });
      for (const plan of plans) new avoid.ShapeConnectionPin(shapes.get(plan.nodeId)!, plan.classId, plan.x, plan.y, true, 0, plan.direction).setExclusive(fixed);
      const connectors = new Map<string, AvoidConnection>();
      const locations = new Map(nodes.map(node => [node.id, node]));
      // Establish long corridors before short local links; keep tie order stable.
      const ordered = edges.map((edge, index) => ({ edge, index, distance:
        Math.abs(locations.get(edge.sourceId)!.x - locations.get(edge.targetId)!.x) +
        Math.abs(locations.get(edge.sourceId)!.y - locations.get(edge.targetId)!.y) }));
      ordered.sort((one, two) => two.distance - one.distance || one.index - two.index);
      ordered.forEach(({ edge }, index) => {
        const source = ends.get(`${edge.id}:source`)!; const target = ends.get(`${edge.id}:target`)!;
        const from = new avoid.ConnEnd(shapes.get(source.nodeId)!, source.classId); const to = new avoid.ConnEnd(shapes.get(target.nodeId)!, target.classId);
        const connector = new avoid.ConnRef(router, from, to, nodes.length + index + 1);
        connector.setRoutingType(avoid.ConnType_Orthogonal); connector.setHateCrossings(true); connectors.set(edge.id, connector);
        avoid.destroy(from); avoid.destroy(to);
      });
      return { key, router, shapes, connectors, positions: new Map(nodes.map(node => [node.id, { x: node.x, y: node.y }])) };
    } catch (error) { avoid.destroy(router); throw error; }
  }

  private destroySession(phase: 'all' | 'fixed', avoid: AvoidRuntime): void {
    const session = this.sessions[phase];
    if (session) { avoid.destroy(session.router); this.sessions[phase] = null; }
  }
}
