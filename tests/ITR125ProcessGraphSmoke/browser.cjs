const assert = require('node:assert/strict');
const http = require('node:http');
const fs = require('node:fs/promises');
const path = require('node:path');
const { chromium } = require(process.argv[2]);
const { assertIndependentRoutes } = require('./geometry.cjs');

const webRoot = path.resolve(__dirname, '../../src/TodoGraph.Api/wwwroot');
const longTransitionLabel = 'Вернуться к уточнению требований после проверки всех замечаний, согласовать ожидаемый результат с пользователем и только после этого продолжить выполнение следующего этапа процесса.';
const stage = (id, position, title, extra = {}) => ({
  id, position, title, instructions: `Instructions for ${title}`, completionCriteria: null,
  role: 'Standard', workflow: null, backwardLink: null, openCodeModelOverride: null, openCodeVariantOverride: null, ...extra,
});
const first = {
  id: 'fixture-process', name: 'Graph fixture', isBuiltInDefault: false,
  openCodeModel: 'fixture/model', openCodeVariant: 'medium', openCodePrompt: 'Concise shared rules',
  blocks: [
    { id: 'block-one', position: 0, stages: [
      stage('a', 0, 'Уточнение'),
      stage('b', 1, 'Проверка', { openCodeModelOverride: 'other/strong', openCodeVariantOverride: 'high', workflow: {
        requiresApproval: true, fields: [], actions: [{ id: 'approve', label: 'Принять', isApproval: true }],
        transitions: [
          { id: 'pass', label: 'Согласовано', targetStageId: 'c', requiresCompletion: true },
          { id: 'revise', label: longTransitionLabel, targetStageId: 'a', requiresCompletion: false },
          { id: 'again', label: 'Повторить проверку', targetStageId: 'b', requiresCompletion: false },
          { id: 'finish', label: 'Готово без разработки', targetStageId: null, requiresCompletion: true },
        ],
      } }),
      stage('c', 2, 'Разработка', { backwardLink: { targetStageId: 'a', maxRepeats: 3 } }),
    ] },
    { id: 'block-two', position: 1, stages: [stage('d', 0, 'Приёмка')] },
  ],
};
const second = { ...first, id: 'second-process', name: 'Other process', blocks: [{ id: 'other-block', position: 0, stages: [stage('other', 0, 'Другой этап')] }] };
const convergence = { ...first, id: 'convergence-process', name: 'Converging returns', blocks: [{ id: 'converging-block', position: 0, stages:
  Array.from({ length: 9 }, (_, index) => stage(`join-${index}`, index, index ? `Проверка ${index}` : 'Обсуждение', {
    completionCriteria: 'Результат проверен.', workflow: { requiresApproval: false, fields: [], actions: [], transitions: [
      { id: 'next', label: `Далее ${index}`, targetStageId: index < 8 ? `join-${index + 1}` : null, requiresCompletion: true },
      ...(index ? [{ id: 'revise', label: `На доработку ${index}`, targetStageId: 'join-0', requiresCompletion: false }] : []),
    ] },
  })) }] };
const layoutKey = 'todograph.process-layout.v1.fixture-process';

(async () => {
  const server = http.createServer(async (request, response) => {
    const url = new URL(request.url, 'http://localhost');
    const relative = url.pathname === '/' || !path.extname(url.pathname) ? 'index.html' : decodeURIComponent(url.pathname.slice(1));
    const file = path.resolve(webRoot, relative);
    if (!file.startsWith(webRoot + path.sep)) { response.writeHead(403).end(); return; }
    try {
      const body = await fs.readFile(file);
      const type = { '.html': 'text/html', '.js': 'text/javascript', '.css': 'text/css', '.svg': 'image/svg+xml', '.wasm': 'application/wasm' }[path.extname(file)] || 'application/octet-stream';
      response.writeHead(200, { 'Content-Type': type }); response.end(body);
    } catch { response.writeHead(404).end(); }
  });
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
  const base = `http://127.0.0.1:${server.address().port}`;
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  try {
    const page = await browser.newPage({ viewport: { width: 1440, height: 1000 } });
    await page.addInitScript(() => {
      window.graphRoutingStats = [];
      new PerformanceObserver(list => {
        for (const entry of list.getEntries()) if (entry.name === 'todograph.graph.route')
          window.graphRoutingStats.push({ duration: entry.duration, detail: entry.detail });
      }).observe({ entryTypes: ['measure'] });
    });
    const errors = []; const mutations = [];
    page.on('pageerror', error => errors.push(error.message));
    await page.route('**/api/**', async route => {
      const request = route.request();
      if (request.method() !== 'GET') mutations.push(request.url());
      const pathname = new URL(request.url()).pathname;
      const data = pathname === '/api/processes' ? [first, second, convergence]
        : pathname === '/api/opencode/models' ? [{ id: 'fixture/model', providerId: 'fixture', name: 'Fixture', variants: ['medium', 'high'] },
          { id: 'other/strong', providerId: 'other', name: 'Other model', variants: ['high', 'low'] }] : [];
      await route.fulfill({ json: data });
    });
    const node = id => page.locator(`.graph-node[data-node-id="${id}"]`);
    const edge = (from, to) => page.locator(`.graph-edge[data-source="${from}"][data-target="${to}"]`);
    const position = id => node(id).evaluate(element => ({ x: Number(element.dataset.worldX), y: Number(element.dataset.worldY) }));
    const render = async (target = page) => {
      await target.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
      await target.locator('.graph-panel[data-routing-pending="false"]').waitFor();
      await target.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
    };
    const arrange = async (label, targetPage = page) => {
      await targetPage.locator('.graph-view-menu > summary').click();
      await targetPage.getByRole('button', { name: label, exact: true }).click();
    };
    const assertSeparateAnchors = async () => {
      const anchors = await page.locator('.graph-edge .edge-line').evaluateAll(paths => paths.flatMap(path => {
        const edge = path.closest('.graph-edge');
        const start = path.getPointAtLength(0);
        const end = path.getPointAtLength(path.getTotalLength());
        return [`${edge.dataset.source}:${start.x.toFixed(3)}:${start.y.toFixed(3)}`, `${edge.dataset.target}:${end.x.toFixed(3)}:${end.y.toFixed(3)}`];
      }));
      assert.equal(new Set(anchors).size, anchors.length, `connections use separate attachment points on each node: ${anchors.join(' | ')}`);
    };
    const assertAllNodesFit = async () => {
      const viewport = await page.locator('.graph-viewport').boundingBox();
      for (const id of await page.locator('.graph-node').evaluateAll(nodes => nodes.map(node => node.dataset.nodeId))) {
        const bounds = await node(id).boundingBox();
        assert.ok(bounds.x >= viewport.x - 1 && bounds.y >= viewport.y - 1 &&
          bounds.x + bounds.width <= viewport.x + viewport.width + 1 && bounds.y + bounds.height <= viewport.y + viewport.height + 1, `fit includes node ${id}`);
      }
    };
    const graphInView = async () => page.locator('app-process-graph').scrollIntoViewIfNeeded();
    await page.goto(`${base}/processes`);
    await node('a').waitFor();
    await render();
    const initialDefault = await position('a');
    const fullLabel = edge('b', 'a').locator('.edge-label text');
    assert.equal(await fullLabel.textContent(), longTransitionLabel, 'all original transition characters are rendered');
    assert.ok(await fullLabel.locator('tspan').count() > 1, 'long transition descriptions wrap');
    const explanationDistance = await edge('b', 'a').locator('.label-leader').evaluate(line => Math.hypot(
      line.x2.baseVal.value - line.x1.baseVal.value, line.y2.baseVal.value - line.y1.baseVal.value));
    assert.ok(explanationDistance <= 28, `automatic spacing keeps the long explanation beside its route (${explanationDistance})`);
    await page.locator('.graph-edge').evaluateAll(edges => {
      for (const edge of edges) {
        const text = edge.querySelector('.edge-label text'); const box = edge.querySelector('.label-box');
        const bounds = text.getBBox(); const rect = box.getBBox();
        if (bounds.x < rect.x - 1 || bounds.y < rect.y - 1 || bounds.x + bounds.width > rect.x + rect.width + 1 || bounds.y + bounds.height > rect.y + rect.height + 1)
          throw new Error(`Full text exceeds its allocated box: ${edge.querySelector('title').textContent}`);
        const line = edge.querySelector('.edge-line'); const dot = edge.querySelector('.label-anchor');
        const x = dot.cx.baseVal.value; const y = dot.cy.baseVal.value;
        let distance = Infinity;
        for (let length = 0; length <= line.getTotalLength(); length += .5) {
          const point = line.getPointAtLength(length); distance = Math.min(distance, Math.hypot(point.x - x, point.y - y));
        }
        if (distance > 1) throw new Error(`Label anchor is detached from its route: ${distance}`);
      }
    });
    assert.equal(await fullLabel.evaluate(element => getComputedStyle(element).fontSize), '14px');
    await page.getByRole('button', { name: 'Вместить', exact: true }).click(); await render();
    await fullLabel.hover();
    assert.ok(await edge('b', 'a').locator('.edge-line').evaluate(line => parseFloat(getComputedStyle(line).strokeWidth)) >= 3,
      'hovering a label highlights its own connection');
    assert.ok(await edge('a', 'b').locator('.edge-line').evaluate(line => parseFloat(getComputedStyle(line).strokeWidth)) < 3,
      'hovering a label does not highlight an unrelated connection');
    await fullLabel.click();
    assert.equal(await page.getByLabel('Название перехода', { exact: true }).inputValue(), longTransitionLabel);
    assert.equal(await page.getByLabel('Целевой этап', { exact: true }).inputValue(), 'a');
    await page.keyboard.press('Escape');
    await arrange('Слева направо'); await render();
    console.log('PASS: complete multiline transition text fits its measured box; every callout anchor lies on its own route.');
    const expanded = page.locator('app-process-page.graph-workspace');
    await expanded.waitFor();
    assert.deepEqual(await page.locator('.graph-panel').boundingBox(), { x: 244, y: 64, width: 1196, height: 936 });
    assert.ok((await page.locator('.graph-viewport').boundingBox()).height > 650);
    assert.equal(await page.locator('.graph-legend').evaluate(element => getComputedStyle(element).fontSize), '16px');
    assert.equal(await page.getByRole('navigation', { name: 'Основная навигация' }).isVisible(), true);
    await page.locator('.main-nav a[href="/settings"]').click({ trial: true });
    assert.equal(await page.locator('dialog[open]').count(), 0);
    await page.getByRole('button', { name: 'Открыть улучшение процесса с ИИ', exact: true }).click();
    await page.getByRole('complementary', { name: 'Редактор графа' }).waitFor();
    await page.keyboard.press('Escape');
    await render();
    assert.equal(await expanded.count(), 1);
    assert.equal(await page.getByRole('complementary', { name: 'Редактор графа' }).count(), 0);
    assert.equal(await page.locator('.graph-node[data-node-id="a"]').count(), 1, 'one graph throughout layout changes');
    const panViewport = await page.locator('.graph-viewport').boundingBox();
    await page.evaluate(() => document.fonts.ready);
    await page.mouse.move(panViewport.x + panViewport.width - 300, panViewport.y + panViewport.height - 150);
    const beforePanImage = await page.locator('.graph-viewport').screenshot({ animations: 'disabled' });
    const routesBeforePan = await page.evaluate(() => window.graphRoutingStats.length);
    const nodeBeforePan = await node('a').boundingBox();
    await page.mouse.move(panViewport.x + 300, panViewport.y + 25);
    await page.mouse.down();
    await page.mouse.move(panViewport.x + 120, panViewport.y - 45, { steps: 5 });
    await page.mouse.up();
    await render();
    await render();
    const pannedNode = await node('a').boundingBox();
    assert.equal(Math.round(pannedNode.x - nodeBeforePan.x), -180);
    assert.equal(Math.round(pannedNode.y - nodeBeforePan.y), -70);
    assert.deepEqual(await position('a'), initialDefault, 'camera motion does not mutate node layout');
    await page.mouse.move(panViewport.x + panViewport.width - 300, panViewport.y + panViewport.height - 150);
    await page.mouse.down();
    await page.mouse.move(panViewport.x + panViewport.width - 120, panViewport.y + panViewport.height - 80, { steps: 20 });
    await page.mouse.up(); await render();
    assert.equal(await page.evaluate(() => window.graphRoutingStats.length), routesBeforePan, 'camera-only movement performs no routing work');
    const afterPanImage = await page.locator('.graph-viewport').screenshot({ animations: 'disabled' });
    assert.equal(beforePanImage.equals(afterPanImage), true, 'round-trip pan preserves settled viewport pixels');
    await arrange('Слева направо');
    await render();
    const wheelBefore = await node('a').boundingBox();
    const anchor = { x: wheelBefore.x + wheelBefore.width / 2, y: wheelBefore.y + wheelBefore.height / 2 };
    await page.mouse.move(anchor.x, anchor.y);
    await page.mouse.wheel(0, -120); await render();
    const wheelAfter = await node('a').boundingBox();
    assert.ok(wheelAfter.width > wheelBefore.width, 'ordinary wheel zooms without Ctrl');
    assert.ok(Math.abs(wheelAfter.x + wheelAfter.width / 2 - anchor.x) < 1);
    assert.ok(Math.abs(wheelAfter.y + wheelAfter.height / 2 - anchor.y) < 1);
    await page.mouse.wheel(0, 120); await render();
    assert.equal(await page.locator('.zoom-value').innerText(), '100%');
    await page.mouse.move(panViewport.x + 300, panViewport.y + 25); await page.mouse.down();
    await page.mouse.move(panViewport.x + 500, panViewport.y + 75, { steps: 5 }); await page.mouse.up();
    await render();
    assert.equal(Math.round((await node('a').boundingBox()).x - nodeBeforePan.x), 200, 'camera pans freely beyond the old scroll origin');
    await arrange('Слева направо');
    await render();
    assert.equal(await page.locator('.graph-node').count(), 5);
    assert.equal(await page.locator('.graph-edge').count(), 8);
    assert.equal(await page.locator('.graph-edge[data-source="b"]').count(), 4);
    assert.equal(await page.locator('.graph-edge.edge-next[data-source="b"]').count(), 0);
    for (const [from, to] of [['a', 'b'], ['b', 'c'], ['b', 'a'], ['b', 'b'], ['b', 'process-finish'], ['c', 'd'], ['c', 'a'], ['d', 'process-finish']]) {
      assert.equal(await edge(from, to).count(), 1, `${from} → ${to}`);
      assert.ok(await edge(from, to).locator('.edge-line').getAttribute('marker-end'));
    }
    assert.match(await edge('c', 'a').textContent(), /до 3/);
    assert.match(await node('b').innerText(), /Приёмка/);
    assert.equal(await node('a').locator('.node-model').innerText(), 'model');
    assert.equal(await node('a').locator('.node-variant').innerText(), 'medium');
    assert.equal(await node('b').locator('.node-model').innerText(), 'strong');
    assert.equal(await node('b').locator('.node-variant').innerText(), 'high');
    assert.match(await node('b').locator('.node-profile').getAttribute('title'), /other\/strong/);
    assert.equal(await node('process-finish').locator('.node-profile').count(), 0);
    await assertSeparateAnchors();
    await assertIndependentRoutes(page);
    const original = await position('a');
    assert.ok(original.x < (await position('b')).x);
    const originalPath = await edge('a', 'b').locator('.edge-line').getAttribute('d');
    await graphInView();
    const box = await node('a').boundingBox();
    await page.mouse.move(box.x + 70, box.y + 45);
    await page.mouse.down();
    await page.mouse.move(box.x + 150, box.y + 105, { steps: 8 });
    await page.mouse.up();
    assert.deepEqual(await position('a'), { x: original.x + 80, y: original.y + 60 });
    assert.notEqual(await edge('a', 'b').locator('.edge-line').getAttribute('d'), originalPath);
    await assertSeparateAnchors();
    assert.deepEqual(await page.evaluate(key => JSON.parse(localStorage.getItem(key)).a, layoutKey), await position('a'));
    assert.equal(await page.locator('.stage-selected').count(), 0, 'drag does not activate editor');
    await node('a').focus();
    for (const key of ['ArrowRight', 'ArrowRight', 'ArrowLeft', 'ArrowLeft']) { await page.keyboard.press(key); await render(); }
    assert.deepEqual(await position('a'), { x: original.x + 80, y: original.y + 60 });
    const routingStats = await page.evaluate(() => window.graphRoutingStats);
    const reused = routingStats.filter(entry => entry.detail.nativeMoves > 0);
    assert.ok(reused.length > 0, 'node movement reuses native routing sessions');
    const orderedDurations = reused.map(entry => entry.duration).sort((a, b) => a - b);
    console.log(`PERF: camera routes=0; reused native updates=${reused.length}; median routing=${orderedDurations[Math.floor(orderedDurations.length / 2)].toFixed(2)}ms; settled pan pixels identical.`);
    await page.reload(); await node('a').waitFor();
    assert.deepEqual(await position('a'), { x: original.x + 80, y: original.y + 60 });
    console.log('PASS: real Angular graph renders exact workflow/legacy/block/completion edges; pointer drag updates connectors and persists through reload without API mutations.');

    await page.getByRole('button', { name: 'Уменьшить граф', exact: true }).click();
    await render();
    const zoomed = await node('a').boundingBox();
    await page.mouse.move(zoomed.x + 50, zoomed.y + 35); await page.mouse.down();
    await page.mouse.move(zoomed.x + 100, zoomed.y + 60, { steps: 5 }); await page.mouse.up();
    await render();
    assert.deepEqual(await position('a'), { x: original.x + 140, y: original.y + 90 });
    await node('a').focus(); await page.keyboard.press('ArrowRight');
    await render();
    assert.equal((await position('a')).x, original.x + 150);
    await page.keyboard.press('Shift+ArrowDown');
    await render();
    assert.equal((await position('a')).y, original.y + 130);
    await page.keyboard.press('Enter');
    await render();
    await page.getByRole('complementary', { name: 'Редактор графа' }).waitFor();
    assert.equal(await expanded.count(), 1, 'stage editing remains inside the graph');
    const inspector = page.getByRole('complementary', { name: 'Редактор графа' });
    await inspector.getByLabel('Название этапа', { exact: true }).fill('Название из черновика');
    await render();
    assert.match(await node('a').innerText(), /Название из черновика/);
    await node('b').click();
    await inspector.getByLabel('Вариант размышлений', { exact: true }).selectOption('low'); await render();
    assert.equal(await node('b').locator('.node-variant').innerText(), 'low', 'variant draft is visible on the node');
    await inspector.getByLabel('Модель этапа', { exact: true }).selectOption('fixture/model'); await render();
    assert.equal(await node('b').locator('.node-model').innerText(), 'model');
    assert.equal(await node('b').locator('.node-variant').innerText(), 'medium', 'cleared incompatible variant inherits from the process');
    await inspector.locator('details > summary').click();
    await inspector.locator('app-stage-behavior').getByLabel('Название перехода', { exact: true }).first().fill('Новый маршрут');
    await render();
    assert.match(await edge('b', 'c').textContent(), /Новый маршрут/);
    // Selecting a node again retains the draft inside the graph.
    await node('a').click();
    await render();
    assert.equal(await inspector.getByLabel('Название этапа', { exact: true }).inputValue(), 'Название из черновика');
    await page.getByLabel('Текущий процесс', { exact: true }).selectOption('second-process');
    await node('other').waitFor();
    assert.equal(await page.locator('.zoom-value').innerText(), '100%');
    assert.equal(await page.locator('.graph-node').count(), 2);
    assert.equal((await position('other')).x, 24);
    await page.getByLabel('Текущий процесс', { exact: true }).selectOption('fixture-process');
    await node('a').waitFor();
    assert.equal((await position('a')).x, original.x + 150);
    await page.getByRole('button', { name: 'Вместить', exact: true }).click();
    await render();
    const fitBounds = await node('process-finish').boundingBox();
    const viewport = await page.locator('.graph-viewport').boundingBox();
    assert.ok(fitBounds.x + fitBounds.width <= viewport.x + viewport.width);
    await arrange('Слева направо');
    await render();
    assert.deepEqual(await position('a'), original);
    assert.deepEqual(await page.evaluate(key => JSON.parse(localStorage.getItem(key)).a, layoutKey), original);
    console.log('PASS: zoom-aware dragging, keyboard movement, repeated editor activation, live draft projection, isolated process layouts, fit and reset.');

    // Pan first, then move the node itself across the former left/top boundary while it stays on screen.
    const freeViewport = await page.locator('.graph-viewport').boundingBox();
    await page.mouse.move(freeViewport.x + 300, freeViewport.y + 25); await page.mouse.down();
    await page.mouse.move(freeViewport.x + 620, freeViewport.y + 265, { steps: 6 }); await page.mouse.up(); await render();
    const freeNode = await node('a').boundingBox();
    await page.mouse.move(freeNode.x + 70, freeNode.y + 45); await page.mouse.down();
    await page.mouse.move(freeNode.x + 70 - 260, freeNode.y + 45 - 240, { steps: 8 }); await page.mouse.up(); await render();
    assert.deepEqual(await position('a'), { x: original.x - 260, y: original.y - 240 });
    assert.deepEqual(await page.evaluate(key => JSON.parse(localStorage.getItem(key)).a, layoutKey), await position('a'));
    await page.reload(); await node('a').waitFor();
    assert.deepEqual(await position('a'), { x: original.x - 260, y: original.y - 240 });
    await page.getByRole('button', { name: 'Вместить', exact: true }).click(); await render();
    await assertAllNodesFit(); await assertSeparateAnchors();
    await node('a').focus(); await page.keyboard.press('ArrowLeft'); await page.keyboard.press('ArrowUp'); await render();
    assert.deepEqual(await position('a'), { x: original.x - 270, y: original.y - 250 });

    for (const origin of [{ x: -60000, y: -40000 }, { x: 60000, y: 70000 }]) {
      await page.evaluate(({ key, origin }) => localStorage.setItem(key, JSON.stringify(Object.fromEntries(
        [...document.querySelectorAll('.graph-node')].map((node, index) => [node.dataset.nodeId, { x: origin.x + index * 368, y: origin.y }])
      ))), { key: layoutKey, origin });
      await page.reload(); await node('a').waitFor();
      assert.deepEqual(await position('a'), origin);
      await page.getByRole('button', { name: 'Вместить', exact: true }).click(); await render();
      await assertAllNodesFit(); await assertSeparateAnchors();
      assert.ok((await node('a').boundingBox()).width > 70, 'fit uses actual bounds instead of empty space back to the former origin');
    }
    await arrange('Слева направо'); await render();
    console.log('PASS: nodes drag and move by keyboard through negative coordinates, persist after reload, and fit correctly wholly negative or beyond the former positive limit; converging/self/reverse arrows have distinct anchors.');
    await page.evaluate(key => localStorage.setItem(key, JSON.stringify({ a: { x: 24, y: 90 }, b: { x: 24, y: 90 } })), layoutKey);
    await page.reload(); await node('b').waitFor({ timeout: 5000 });
    assert.deepEqual(await position('a'), await position('b'), 'overlapping positions remain user-controlled');
    assert.deepEqual(errors, [], 'moving nodes through one another must not crash routing');
    await arrange('Слева направо'); await render();

    await page.evaluate(key => localStorage.setItem(key, '{corrupt'), layoutKey);
    await page.reload(); await node('a').waitFor(); assert.deepEqual(await position('a'), original);
    await page.evaluate(key => localStorage.setItem(key, JSON.stringify({ a: { x: null, y: 2 }, b: { x: 'bad', y: 1 } })), layoutKey);
    await page.reload(); await node('a').waitFor(); assert.deepEqual(await position('a'), original);
    await page.evaluate(() => localStorage.setItem('todograph.process-layout.v1.second-process', JSON.stringify({ other: { x: 24, y: 90 }, 'process-finish': { x: 24, y: 330 } })));
    await page.getByLabel('Текущий процесс', { exact: true }).selectOption('second-process'); await node('other').waitFor();
    const vertical = await edge('other', 'process-finish').locator('.edge-line').evaluate(path => {
      const start = path.getPointAtLength(0); const end = path.getPointAtLength(path.getTotalLength());
      return { start: { x: start.x, y: start.y }, end: { x: end.x, y: end.y }, length: path.getTotalLength() };
    });
    assert.equal(vertical.start.y, 234, 'vertical connection leaves the bottom of the upper node');
    assert.equal(vertical.end.y, 330, 'vertical connection enters the top of the lower node');
    assert.ok(vertical.length < 150, 'adjacent vertical nodes use a compact route');
    await page.getByLabel('Текущий процесс', { exact: true }).selectOption('fixture-process'); await node('a').waitFor();
    await arrange('Слева направо'); await render();
    await page.evaluate(() => localStorage.setItem('todograph.process-layout.v1.convergence-process', JSON.stringify({
      'join-0': { x: 24, y: 420 }, 'join-1': { x: 24, y: 90 }, 'join-2': { x: 354, y: 90 },
      'join-3': { x: 684, y: 90 }, 'join-4': { x: 684, y: 420 }, 'join-5': { x: 354, y: 650 },
      'join-6': { x: 684, y: 650 }, 'join-7': { x: 1014, y: 420 }, 'join-8': { x: 1014, y: 90 },
      'process-finish': { x: 1014, y: 650 },
    })));
    await page.getByLabel('Текущий процесс', { exact: true }).selectOption('convergence-process'); await node('join-0').waitFor();
    assert.equal(await page.locator('.graph-edge[data-target="join-0"]').count(), 8);
    const incomingPoints = await page.locator('.graph-edge[data-target="join-0"] .edge-line').evaluateAll(paths => paths.map(path => {
      const point = path.getPointAtLength(path.getTotalLength()); return { x: point.x, y: point.y };
    }));
    for (let i = 0; i < incomingPoints.length; i++) for (let j = i + 1; j < incomingPoints.length; j++)
      assert.ok(Math.hypot(incomingPoints[i].x - incomingPoints[j].x, incomingPoints[i].y - incomingPoints[j].y) > 10, 'incoming arrowheads have visible spacing');
    await assertSeparateAnchors(); await assertIndependentRoutes(page);
    await page.getByRole('button', { name: 'Вместить', exact: true }).click(); await render();
    if (process.argv[4]) await page.screenshot({ path: path.join(process.argv[4], 'itr137-converging-connections.png'), fullPage: false });
    await page.getByLabel('Текущий процесс', { exact: true }).selectOption('fixture-process'); await node('a').waitFor();
    await page.addInitScript(() => {
      Storage.prototype.getItem = () => { throw new Error('storage unavailable'); };
      Storage.prototype.setItem = () => { throw new Error('storage unavailable'); };
      Storage.prototype.removeItem = () => { throw new Error('storage unavailable'); };
    });
    await page.reload(); await node('a').waitFor();
    await page.locator('.layout-error').waitFor();
    await node('a').focus(); await page.keyboard.press('ArrowRight');
    await render();
    assert.equal((await position('a')).x, original.x + 10);
    await arrange('Слева направо');
    await render();
    assert.deepEqual(await position('a'), original);
    await page.setViewportSize({ width: 390, height: 844 });
    assert.deepEqual(await page.locator('.graph-panel').boundingBox(), { x: 64, y: 54, width: 326, height: 790 });
    assert.ok((await page.locator('.graph-viewport').boundingBox()).height > 220);
    assert.equal(await page.getByRole('navigation', { name: 'Основная навигация' }).isVisible(), true);
    await page.locator('.main-nav a[href="/settings"]').click({ trial: true });
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true);
    assert.deepEqual(mutations, []);
    assert.deepEqual(errors, []);
    console.log('PASS: corrupt/invalid/unavailable storage preserves process editing; mobile has no page overflow; no JS errors or backend writes.');
    console.log('PASS: graph fills desktop/mobile workspace with menu intact; wheel zoom is pointer-anchored; process/stage editing stays in the graph.');

    const queued = await browser.newPage({ viewport: { width: 1440, height: 1000 } });
    queued.on('pageerror', error => errors.push(error.message));
    await queued.addInitScript(() => {
      window.deliveredRoutes = 0;
      const descriptor = Object.getOwnPropertyDescriptor(Worker.prototype, 'onmessage');
      Object.defineProperty(Worker.prototype, 'onmessage', { ...descriptor, set(handler) {
        descriptor.set.call(this, event => {
          if (event.data.type === 'routed') { window.deliveredRoutes++; setTimeout(() => handler.call(this, event), 160); }
          else handler.call(this, event);
        });
      } });
    });
    await queued.route('**/api/**', route => route.fulfill({ json: new URL(route.request().url()).pathname === '/api/processes' ? [first, second] : [] }));
    await queued.goto(`${base}/processes`);
    const queuedNode = queued.locator('.graph-node[data-node-id="a"]');
    await queuedNode.waitFor(); await queuedNode.focus();
    const deliveredBefore = await queued.evaluate(() => window.deliveredRoutes);
    await queued.keyboard.press('ArrowRight');
    await queued.locator('.graph-panel[data-routing-pending="true"]').waitFor();
    for (let index = 0; index < 8; index++) await queued.keyboard.press('ArrowRight');
    await render(queued);
    assert.equal(await queuedNode.getAttribute('data-world-x'), '114', 'the final queued pose wins');
    assert.ok(await queued.evaluate(before => window.deliveredRoutes - before < 9, deliveredBefore), 'intermediate poses are coalesced instead of forming a backlog');
    const queuedPath = await queued.locator('.graph-edge[data-source="a"] .edge-line').getAttribute('d');
    await queued.keyboard.press('ArrowRight');
    await queued.locator('.graph-panel[data-routing-pending="true"]').waitFor();
    await queued.keyboard.press('ArrowLeft'); await render(queued);
    await queued.waitForTimeout(250); await render(queued);
    assert.equal(await queuedNode.getAttribute('data-world-x'), '114');
    assert.equal(await queued.locator('.graph-edge[data-source="a"] .edge-line').getAttribute('d'), queuedPath,
      'a late result cannot overwrite an already exact reverted pose');
    await queued.keyboard.press('ArrowRight');
    await queued.locator('.graph-panel[data-routing-pending="true"]').waitFor();
    await queued.getByLabel('Текущий процесс', { exact: true }).selectOption('second-process');
    await queued.locator('.graph-node[data-node-id="other"]').waitFor(); await render(queued);
    assert.equal(await queued.locator('.graph-node[data-node-id="a"], .graph-edge[data-source="a"]').count(), 0);
    assert.equal(await queued.locator('.graph-edge[data-source="other"][data-target="process-finish"]').count(), 1);
    assert.deepEqual(errors, []); await queued.close();
    console.log('PASS: delayed worker replies coalesce intermediate poses, preserve exact reverted geometry and cannot overwrite another selected process.');

    const fontPage = await browser.newPage({ viewport: { width: 1440, height: 1000 } });
    fontPage.on('pageerror', error => errors.push(error.message));
    let releaseFontData;
    const fontGate = new Promise(resolve => { releaseFontData = resolve; });
    const fontFixture = structuredClone(first);
    fontFixture.blocks[0].stages[1].workflow.transitions[1].label = 'i'.repeat(180);
    await fontPage.route('**/api/**', async route => {
      if (new URL(route.request().url()).pathname !== '/api/processes') return route.fulfill({ json: [] });
      await fontGate; await route.fulfill({ json: [fontFixture] });
    });
    await fontPage.goto(`${base}/processes`);
    await fontPage.getByText('Загрузка графа', { exact: true }).waitFor();
    await fontPage.evaluate(async () => {
      const font = new FontFace('GraphDocumentOnly', 'local("Courier New")');
      await font.load(); document.fonts.add(font);
      document.body.style.fontFamily = 'GraphDocumentOnly, sans-serif';
    });
    releaseFontData();
    await fontPage.locator('.graph-node').first().waitFor(); await render(fontPage);
    await assertIndependentRoutes(fontPage);
    await fontPage.evaluate(() => { document.documentElement.style.fontSize = '125%'; dispatchEvent(new Event('resize')); });
    await render(fontPage); await assertIndependentRoutes(fontPage);
    assert.equal(await fontPage.locator('.edge-label text').first().evaluate(text => getComputedStyle(text).fontSize), '17.5px');
    await fontPage.locator('.graph-node[data-node-id="a"]').click(); await render(fontPage);
    await assertIndependentRoutes(fontPage);
    await fontPage.setViewportSize({ width: 390, height: 844 }); await render(fontPage);
    await assertIndependentRoutes(fontPage);
    assert.equal(await fontPage.locator('.edge-label text').first().evaluate(text => getComputedStyle(text).fontSize), '17.5px', 'narrow viewport preserves user typography');
    assert.deepEqual(errors, []); await fontPage.close();
    console.log('PASS: a document-only font, larger root type, selected labels and a narrow viewport keep complete transition text inside real rendered boxes.');

    if (process.argv[3]) {
      const response = await fetch(`${process.argv[3]}/api/processes`);
      assert.ok(response.ok);
      const processes = await response.json();
      assert.ok(processes.length > 0);
      const live = await browser.newPage({ viewport: { width: 1440, height: 1000 } });
      await live.route('**/api/**', route => route.fulfill({ json: new URL(route.request().url()).pathname === '/api/processes' ? processes : [] }));
      await live.goto(`${base}/processes`);
      await live.locator('.graph-node').first().waitFor();
      const stageCount = processes[0].blocks.reduce((count, block) => count + block.stages.length, 0);
      const renderedCount = await live.locator('.graph-node:not(.node-terminal)').count();
      assert.equal(renderedCount, stageCount);
      await live.evaluate(() => {
        window.graphRoutingStats = performance.getEntriesByName('todograph.graph.route').map(entry => ({ duration: entry.duration, detail: entry.detail }));
        new PerformanceObserver(list => {
          for (const entry of list.getEntries()) if (entry.name === 'todograph.graph.route')
            window.graphRoutingStats.push({ duration: entry.duration, detail: entry.detail });
        }).observe({ entryTypes: ['measure'] });
      });
      const firstLiveNode = live.locator('.graph-node:not(.node-terminal)').first();
      await firstLiveNode.focus();
      await live.evaluate(() => {
        window.routingHeartbeat = { ticks: 0, gaps: [], last: performance.now() };
        window.routingTimer = setInterval(() => {
          const now = performance.now();
          if (document.querySelector('.graph-panel')?.dataset.routingPending === 'true') {
            window.routingHeartbeat.ticks++; window.routingHeartbeat.gaps.push(now - window.routingHeartbeat.last);
          }
          window.routingHeartbeat.last = now;
        }, 5);
      });
      for (const key of ['ArrowRight', 'ArrowRight', 'ArrowLeft', 'ArrowLeft']) {
        await live.keyboard.press(key);
        await render(live);
      }
      const liveStats = await live.evaluate(() => window.graphRoutingStats);
      const heartbeat = await live.evaluate(() => { clearInterval(window.routingTimer); return window.routingHeartbeat; });
      const liveReused = liveStats.filter(entry => entry.detail.nativeMoves > 0);
      assert.ok(liveReused.length, 'actual process uses incremental routing updates');
      assert.ok(liveReused.every(entry => entry.detail.worker === true), 'global native routing runs off the UI thread');
      assert.ok(heartbeat.ticks > 0, 'the UI event loop continues to tick during expensive real-process routing');
      const liveDurations = liveReused.map(entry => entry.duration).sort((a, b) => a - b);
      console.log(`PERF actual ${stageCount} stages: reused updates=${liveReused.length}; median=${liveDurations[Math.floor(liveDurations.length / 2)].toFixed(2)}ms; max labels reused=${Math.max(...liveReused.map(entry => entry.detail.labelsReused))}.`);
      console.log(`PERF UI during worker routing: ${heartbeat.ticks} heartbeat ticks; max tick gap=${Math.max(...heartbeat.gaps).toFixed(2)}ms; max worker CPU=${Math.max(...liveReused.map(entry => entry.detail.computeDuration)).toFixed(2)}ms.`);
      const rows = await live.locator('.graph-node:not(.node-terminal)').evaluateAll(nodes => [...new Set(nodes.map(node => node.style.top))]);
      if (stageCount > 6) assert.ok(rows.length > 1, 'long processes use compact rows with vertical transitions');
      await assertIndependentRoutes(live);
      const calloutDistances = await live.locator('.label-leader').evaluateAll(lines => lines.map(line => Math.hypot(
        line.x2.baseVal.value - line.x1.baseVal.value, line.y2.baseVal.value - line.y1.baseVal.value)));
      console.log(`LAYOUT actual ${stageCount} stages: ${calloutDistances.filter(distance => distance <= 88).length}/${calloutDistances.length} explanations within 88px of their line; max=${Math.max(...calloutDistances).toFixed(1)}px.`);
      if (calloutDistances.some(distance => distance > 88)) console.log('Distant callouts:', await live.locator('.graph-edge').evaluateAll(edges => edges.filter(edge => {
        const line = edge.querySelector('.label-leader'); return Math.hypot(line.x2.baseVal.value - line.x1.baseVal.value, line.y2.baseVal.value - line.y1.baseVal.value) > 88;
      }).map(edge => edge.querySelector('title').textContent)));
      await live.getByRole('button', { name: 'Вместить', exact: true }).click();
      await render(live);
      await live.screenshot({ path: path.join(process.argv[4], 'itr125-current-process-graph.png'), fullPage: false });
      await arrange('Слева направо', live);
      await render(live);
      assert.equal(await live.locator('.graph-node').evaluateAll(nodes => new Set(nodes.map(node => node.style.top)).size), 1);
      await arrange('По ходу процесса', live);
      await render(live);
      await live.screenshot({ path: path.join(process.argv[4], 'itr125-current-process-detail.png'), fullPage: false });
      console.log(`PASS: read-only current catalog projection renders all ${stageCount} real stages; screenshot captured.`);
    }
  } finally { await browser.close(); await new Promise(resolve => server.close(resolve)); }
})().catch(error => { console.error(error); process.exitCode = 1; });
