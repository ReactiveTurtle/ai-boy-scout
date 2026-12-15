const assert = require('node:assert/strict');
const path = require('node:path');
const { build } = require('../../src/TodoGraph.WebApp/node_modules/esbuild');

(async () => {
  const root = path.resolve(__dirname, '../../src/TodoGraph.WebApp');
  const bundle = await build({ absWorkingDir: root, bundle: true, write: false, format: 'cjs', platform: 'node',
    stdin: { resolveDir: root, contents: `export { processFlowCells } from './src/app/pages/process-page/entities/process-graph-flow-layout';
      export { automaticGraphSpacing, defaultGraphPoint } from './src/app/pages/process-page/entities/process-graph-routing';
      export { buildProcessGraph } from './src/app/pages/process-page/entities/process-graph.view-model';` } });
  const module = { exports: {} }; new Function('module', 'exports', bundle.outputFiles[0].text)(module, module.exports);
  const { processFlowCells, automaticGraphSpacing, defaultGraphPoint, buildProcessGraph } = module.exports;
  const edge = (sourceId, targetId, kind = 'route') => ({ id: `${sourceId}:${targetId}:${kind}`, sourceId, targetId, kind, label: 'Проверено' });
  const ids = ['start', 'check', 'correction', 'approve', 'develop', 'review', 'fix', 'commit', 'wait', 'integrate', 'process-finish'];
  const edges = [edge('start', 'check'), edge('check', 'approve'), edge('check', 'correction'), edge('correction', 'approve'),
    edge('approve', 'develop'), edge('approve', 'start', 'revision'), edge('develop', 'review'),
    edge('review', 'fix'), edge('review', 'integrate'), edge('fix', 'commit'), edge('commit', 'wait'),
    edge('wait', 'review'), edge('integrate', 'process-finish')];
  const cells = processFlowCells(ids, edges);
  for (const id of ['start', 'check', 'approve', 'develop', 'review', 'integrate', 'process-finish']) assert.equal(cells.get(id).col, 0, id);
  for (const id of ['correction', 'fix', 'commit', 'wait']) assert.equal(cells.get(id).col, 1, id);
  assert.ok(cells.get('correction').row > cells.get('check').row && cells.get('correction').row < cells.get('approve').row);
  for (const connection of edges) if (ids.indexOf(connection.targetId) > ids.indexOf(connection.sourceId))
    assert.ok(cells.get(connection.targetId).row > cells.get(connection.sourceId).row, `${connection.id} flows down`);
  assert.equal(new Set([...cells.values()].map(cell => `${cell.row}:${cell.col}`)).size, ids.length);
  assert.equal(cells.get('process-finish').row, Math.max(...[...cells.values()].map(cell => cell.row)));
  assert.deepEqual(processFlowCells(ids, [...edges, edge('wait', 'review', 'revision'), edge('check', 'check', 'revision')]), cells);
  assert.deepEqual([...processFlowCells([], [])], []);
  assert.equal(processFlowCells(['only'], []).size, 1);
  const parallel = processFlowCells(['a', 'b', 'c', 'd'], [edge('a', 'b'), edge('a', 'c'), edge('a', 'd')]);
  assert.equal(new Set([...parallel.values()].map(cell => `${cell.row}:${cell.col}`)).size, 4);
  const labels = new Map(edges.map(connection => [connection.id, { width: 300, height: 80 }]));
  for (const mode of ['compact', 'horizontal']) {
    const spacing = automaticGraphSpacing(ids.slice(0, -1), edges, labels, mode);
    const points = ids.map((id, index) => defaultGraphPoint(index, spacing));
    assert.ok(points.every(point => Number.isFinite(point.x) && Number.isFinite(point.y)));
    if (mode === 'compact') assert.ok(points.at(-1).y > Math.max(...points.slice(0, -1).map(point => point.y)));
    else assert.ok(points.every((point, index) => point.y === points[0].y && (!index || point.x > points[index - 1].x)));
  }
  // The projection keeps explicit manual coordinates and both legacy/explicit transition semantics.
  const process = { openCodeModel: null, openCodeVariant: null, blocks: [{ position: 0, stages: ids.slice(0, -1).map((id, position) => ({
    id, position, title: id, workflow: { transitions: edges.filter(connection => connection.sourceId === id).map(connection => ({
      id: connection.id, label: connection.label, targetStageId: connection.targetId === 'process-finish' ? null : connection.targetId,
      requiresCompletion: connection.kind !== 'revision' })) },
  })) }] };
  const graph = buildProcessGraph(process, {}, { check: { x: -720, y: -90 } }, (nodes, connections) => new Map(connections.map(connection => [connection.id, {
    ...connection, points: [], labelAnchor: { x: 0, y: 0 }, labelLeaderEnd: { x: 0, y: 0 }, labelBounds: { left: 0, right: 0, top: 0, bottom: 0 },
  }])), (connections, stages, mode) => automaticGraphSpacing(stages, connections, new Map(connections.map(connection => [connection.id, { width: 300, height: 80 }])), mode), 'compact');
  assert.equal(graph.nodes.find(node => node.id === 'check').x, -720);
  assert.equal(graph.nodes.find(node => node.id === 'check').y, -90);
  assert.equal(graph.edges.length, edges.length);
  console.log('PASS: main path, critique/correction and MR-review side branches, cycles, self-loops, finish placement, parallel/disconnected nodes, horizontal mode and saved manual positions.');
})().catch(error => { console.error(error); process.exitCode = 1; });
