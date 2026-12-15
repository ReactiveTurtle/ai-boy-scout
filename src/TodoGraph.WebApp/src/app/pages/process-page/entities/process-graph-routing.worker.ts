import { ProcessGraphRoutingEngine } from './process-graph-routing.engine';
import type { GraphWorkerRequest, GraphWorkerResponse } from './process-graph-routing.messages';

const engine = new ProcessGraphRoutingEngine();
addEventListener('message', async ({ data }: MessageEvent<GraphWorkerRequest>) => {
  const reply = (message: GraphWorkerResponse): void => postMessage(message);
  try {
    if (data.type === 'initialize') { await engine.initialize(); reply({ type: 'ready' }); return; }
    performance.clearMeasures('todograph.graph.route');
    const started = performance.now();
    const routes = engine.route(data.nodes, data.edges, data.font, data.labels);
    const measure = performance.getEntriesByName('todograph.graph.route').at(-1) as PerformanceMeasure;
    reply({ type: 'routed', id: data.id, routes, duration: performance.now() - started, detail: measure?.detail ?? {
      rebuilds: 0, nativeMoves: 0, labelsReused: data.edges.length, nodes: data.nodes.length, edges: data.edges.length, cached: 1,
    } });
  } catch (error) { reply({ type: 'error', message: error instanceof Error ? error.message : String(error) }); }
});
