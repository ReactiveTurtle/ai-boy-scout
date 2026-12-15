const assert = require('node:assert/strict');
const path = require('node:path');
const { build } = require('../../src/TodoGraph.WebApp/node_modules/esbuild');
const { chromium } = require(process.argv[2]);

(async () => {
  const root = path.resolve(__dirname, '../../src/TodoGraph.WebApp');
  const bundle = await build({ absWorkingDir: root, bundle: true, write: false, format: 'iife', platform: 'browser',
    stdin: { resolveDir: root, contents: `
      import { GraphLabelMeasurement } from './src/app/pages/process-page/entities/process-graph-label-measurement';
      import { automaticGraphSpacing, defaultGraphPoint } from './src/app/pages/process-page/entities/process-graph-routing';
      import { decorateGraphRoutes } from './src/app/pages/process-page/entities/process-graph-route-labels';
      window.labelLayout = { GraphLabelMeasurement, automaticGraphSpacing, defaultGraphPoint, decorateGraphRoutes };` } });
  const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  try {
    const page = await browser.newPage({ viewport: null });
    const errors = []; page.on('pageerror', error => errors.push(error.message));
    await page.setContent('<style>body{font:14px/1.5 sans-serif;margin:0}svg text{font:inherit;white-space:pre}</style><main></main>');
    await page.addScriptTag({ content: bundle.outputFiles[0].text });
    const result = await page.evaluate(async () => {
      const { GraphLabelMeasurement, automaticGraphSpacing, defaultGraphPoint, decorateGraphRoutes } = window.labelLayout;
      const face = new FontFace('DocumentOnlyGraph', 'local("Courier New")');
      await face.load(); document.fonts.add(face); document.body.style.fontFamily = 'DocumentOnlyGraph, sans-serif';
      const measurement = new GraphLabelMeasurement(document, getComputedStyle(document.body));
      const texts = ['i'.repeat(180), 'Проверить все замечания и согласовать полное пояснение перехода с пользователем перед следующим этапом.', 'Далее'];
      const edges = texts.map((label, index) => ({ id: `ab${index}`, sourceId: 'a', targetId: 'b', label }));
      const labels = new Map(edges.map(edge => [edge.id, measurement.layout(edge.label)]));
      const one = automaticGraphSpacing(['a', 'b', 'c'], [edges[0]], labels, 'horizontal');
      const many = automaticGraphSpacing(['a', 'b', 'c'], edges, labels, 'horizontal');
      const verticalIds = Array.from('abcdefghijklmno');
       const verticalEdges = edges.map(edge => ({ ...edge, targetId: 'b' }));
       const continuation = { ...edges[2], id: 'bc', sourceId: 'b', targetId: 'c' };
       labels.set(continuation.id, labels.get(edges[2].id));
       const verticalOne = automaticGraphSpacing(verticalIds, [verticalEdges[0], continuation], labels, 'compact');
       const verticalMany = automaticGraphSpacing(verticalIds, [...verticalEdges, continuation], labels, 'compact');
       const point = (index, spacing) => defaultGraphPoint(index, spacing);
      const gap = (index, spacing) => point(index + 1, spacing).x - point(index, spacing).x - 238;
      const nodes = ['a', 'b', 'c'].map((id, index) => ({ id, ...point(index, many) }));
      const paths = new Map(edges.map((edge, index) => [edge.id,
        [{ x: nodes[0].x + 238, y: nodes[0].y + 40 + index * 20 }, { x: nodes[1].x, y: nodes[1].y + 40 + index * 20 }]]));
      const routes = decorateGraphRoutes(nodes, edges, paths, new Map(), measurement.font, labels);
      const ns = 'http://www.w3.org/2000/svg';
      const svg = document.createElementNS(ns, 'svg'); svg.setAttribute('width', '1400'); svg.setAttribute('height', '900');
      document.querySelector('main').append(svg);
      const overflows = []; const distances = [];
      for (const edge of edges) {
        const route = routes.get(edge.id); const text = document.createElementNS(ns, 'text');
        text.setAttribute('text-anchor', 'middle'); text.setAttribute('x', route.labelX); text.setAttribute('y', route.labelY);
        route.labelLines.forEach((line, index) => {
          const span = document.createElementNS(ns, 'tspan'); span.setAttribute('x', route.labelX);
          span.setAttribute('dy', index ? route.labelLineHeight : 0); span.textContent = line; text.append(span);
        }); svg.append(text);
        for (const weight of ['400', '700']) {
          text.style.fontWeight = weight;
          const box = text.getBBox(); const outer = route.labelBounds;
          if (box.x < outer.left || box.y < outer.top || box.x + box.width > outer.right || box.y + box.height > outer.bottom)
            overflows.push({ label: edge.id, weight, box: box.width, reserved: outer.right - outer.left });
        }
        if (text.textContent !== edge.label) overflows.push({ label: edge.id, lostText: true });
        distances.push(Math.hypot(route.labelAnchor.x - route.labelLeaderEnd.x, route.labelAnchor.y - route.labelLeaderEnd.y));
      }
      const cacheSame = measurement.layout(texts[0]) === measurement.layout(texts[0]);
      measurement.dispose();
      return { overflows, distances, oneGap: gap(0, one), manyGap: gap(0, many), unrelatedOne: gap(1, one), unrelatedMany: gap(1, many),
        widths: [...labels.values()].map(label => label.width), heights: [...labels.values()].map(label => label.height),
        verticalOne: verticalOne.rows[1] - verticalOne.rows[0] - 144, verticalMany: verticalMany.rows[1] - verticalMany.rows[0] - 144,
        unrelatedRowOne: verticalOne.rows[2] - verticalOne.rows[1], unrelatedRowMany: verticalMany.rows[2] - verticalMany.rows[1],
        cacheSame, leftProbes: document.querySelectorAll('body > svg[aria-hidden]').length };
    });
    assert.deepEqual(result.overflows, [], 'actual document glyphs fit width/height at regular and selected weights');
    assert.ok(result.manyGap >= result.widths.reduce((sum, width) => sum + width, 0), 'parallel explanations receive cumulative horizontal space');
    assert.ok(result.manyGap > result.oneGap);
    assert.equal(result.unrelatedOne, result.unrelatedMany, 'unrelated corridors are not expanded by these labels');
    assert.ok(result.verticalMany >= result.heights.reduce((sum, height) => sum + height, 0), 'vertical connections receive cumulative explanation height');
    assert.ok(result.verticalMany > result.verticalOne);
    assert.equal(result.unrelatedRowOne, result.unrelatedRowMany, 'unrelated row gaps are not expanded');
    assert.ok(result.distances.every(distance => distance <= 28), `parallel explanations stay near their routes: ${result.distances}`);
    assert.equal(result.cacheSame, true); assert.equal(result.leftProbes, 0); assert.deepEqual(errors, []);
    console.log('PASS: real SVG font measurement fits full text at both weights; each corridor budgets its own cumulative labels, unrelated gaps stay unchanged, labels stay close, measurements cache and dispose.');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
