const assert = require('node:assert/strict');
const path = require('node:path');
const { build } = require('../../src/TodoGraph.WebApp/node_modules/esbuild');

(async () => {
  const root = path.resolve(__dirname, '../../src/TodoGraph.WebApp');
  const bundle = await build({ absWorkingDir: root, bundle: true, write: false, format: 'cjs', platform: 'node',
    stdin: { resolveDir: root, contents: `export { buildProcessGraph } from './src/app/pages/process-page/entities/process-graph.view-model';
      export { automaticGraphSpacing } from './src/app/pages/process-page/entities/process-graph-routing';` } });
  const module = { exports: {} }; new Function('module', 'exports', bundle.outputFiles[0].text)(module, module.exports);
  const { buildProcessGraph, automaticGraphSpacing } = module.exports;
  const process = ids => ({ blocks: [{ position: 0, stages: ids.map((id, position) => ({ id, title: id, position })) }] });
  const graph = (definition, positions, mode = 'compact') => buildProcessGraph(definition, {}, positions,
    (nodes, edges) => new Map(edges.map(edge => [edge.id, { ...edge, points: [] }])),
    (edges, ids, layout) => automaticGraphSpacing(ids, edges, new Map(edges.map(edge => [edge.id, { width: 100, height: 40 }])), layout), mode);
  const before = process(['implementation', 'commit', 'next']);
  const after = process(['implementation', 'approval', 'commit', 'next']);
  const points = nodes => Object.fromEntries(nodes.map(({ id, x, y }) => [id, { x, y }]));
  for (const mode of ['compact', 'horizontal']) {
    const saved = points(graph(before, {}, mode).nodes);
    const updated = graph(after, saved);
    for (const [id, point] of Object.entries(saved)) assert.deepEqual(points(updated.nodes)[id], point, `saved ${id} must not move`);
    const fresh = updated.nodes.find(node => node.id === 'approval');
    for (const node of updated.nodes.filter(node => node.id !== fresh.id))
      assert.ok(Math.abs(node.x - fresh.x) >= 238 || Math.abs(node.y - fresh.y) >= 144, `new approval overlaps saved ${node.id} (${mode})`);
    assert.deepEqual(points(graph(after, saved).nodes), points(updated.nodes), 'placement is deterministic');
    const negative = Object.fromEntries(Object.entries(saved).map(([id, point]) => [id, { x: point.x - 1000, y: point.y - 600 }]));
    for (const [id, point] of Object.entries(negative)) assert.deepEqual(points(graph(after, negative).nodes)[id], point);
  }
  const fullySaved = points(graph(after, {}).nodes);
  fullySaved.commit = { ...fullySaved.implementation }; // A deliberate manual overlap must not be silently repaired.
  assert.deepEqual(points(graph(after, fullySaved).nodes), fullySaved);
  const cyclic = process(['one', 'two']);
  const [one, two] = cyclic.blocks[0].stages;
  one.workflow = { transitions: [{ id: 'next', label: 'Next', targetStageId: 'two', requiresCompletion: true },
    { id: 'finish', label: 'Finish', targetStageId: null, requiresCompletion: true }] };
  two.workflow = { transitions: [{ id: 'retry', label: 'Retry', targetStageId: 'one', requiresCompletion: true }] };
  const cycleLayout = points(graph(cyclic, {}).nodes);
  one.workflow.transitions = one.workflow.transitions.filter(route => route.id !== 'finish');
  const withoutFinishEdge = graph(cyclic, cycleLayout);
  assert.deepEqual(points(withoutFinishEdge.nodes), cycleLayout, 'removing the final incoming finish edge preserves all pinned nodes');
  assert.equal(withoutFinishEdge.edges.some(edge => edge.targetId === 'process-finish'), false, 'visible Finish must not synthesize a workflow route');
  assert.equal(graph(cyclic, {}).nodes.filter(node => node.id === 'process-finish').length, 1, 'automatic layout includes isolated Finish exactly once');
  console.log('PASS: old compact/horizontal positions survive stage insertion; new nodes do not overlap old cards; negative/manual coordinates and deliberate existing overlaps are preserved; isolated Finish remains without creating workflow routes.');
})().catch(error => { console.error(error); process.exitCode = 1; });
