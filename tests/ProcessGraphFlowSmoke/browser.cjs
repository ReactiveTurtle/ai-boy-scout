// Run through scripts/invoke-verify.ps1. Optional third argument checks the published UI URL.
const assert = require('node:assert/strict');
const http = require('node:http');
const fs = require('node:fs/promises');
const path = require('node:path');
const { assertIndependentRoutes } = require('../ITR125ProcessGraphSmoke/geometry.cjs');
const { chromium } = require(process.argv[2] || 'C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/node_modules/playwright');

(async () => {
  const processes = await fetch('http://127.0.0.1:5207/api/processes').then(response => {
    assert.equal(response.ok, true); return response.json();
  });
  assert.ok(processes.length);
  const root = path.resolve(__dirname, '../../src/TodoGraph.Api/wwwroot');
  const server = http.createServer(async (request, response) => {
    const url = new URL(request.url, 'http://localhost');
    const file = path.resolve(root, path.extname(url.pathname) ? decodeURIComponent(url.pathname.slice(1)) : 'index.html');
    if (!file.startsWith(root + path.sep)) { response.writeHead(403).end(); return; }
    try {
      const content = await fs.readFile(file);
      response.writeHead(200, { 'Content-Type': { '.html': 'text/html', '.js': 'text/javascript', '.css': 'text/css', '.svg': 'image/svg+xml', '.wasm': 'application/wasm' }[path.extname(file)] || 'application/octet-stream' }).end(content);
    } catch { response.writeHead(404).end(); }
  });
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
  const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  try {
    const context = await browser.newContext({ viewport: null });
    const page = await context.newPage(); page.setDefaultTimeout(60000);
    const errors = []; const writes = [];
    page.on('pageerror', error => errors.push(error.message));
    await page.route('**/api/**', async route => {
      if (route.request().method() !== 'GET') writes.push(route.request().url());
      const pathname = new URL(route.request().url()).pathname;
      await route.fulfill({ json: pathname === '/api/processes' ? processes : [] });
    });
    const base = process.argv[3] || `http://127.0.0.1:${server.address().port}`;
    const settle = async () => {
      await page.locator('.graph-node').first().waitFor();
      await page.locator('.graph-panel[data-routing-pending="false"]').waitFor();
      await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
    };
    const positions = () => page.locator('.graph-node').evaluateAll(nodes => Object.fromEntries(nodes.map(node => [node.dataset.nodeId,
      { x: +node.dataset.worldX, y: +node.dataset.worldY, title: node.querySelector('strong').textContent }])));
    const arrange = async label => {
      await page.locator('.graph-view-menu > summary').click();
      await page.getByRole('button', { name: label, exact: true }).click(); await settle();
    };
    await page.goto(`${base}/processes`); await settle();
    const processId = await page.getByLabel('Текущий процесс', { exact: true }).inputValue();
    const processData = processes.find(process => process.id === processId);
    const stages = [...processData.blocks].sort((a, b) => a.position - b.position).flatMap(block => [...block.stages].sort((a, b) => a.position - b.position));
    const ids = [...stages.map(stage => stage.id), 'process-finish'];
    const initial = await positions();
    assert.equal(Object.keys(initial).length, ids.length);
    const assertFlow = async () => {
      const points = await positions();
      assert.equal(new Set(Object.values(points).map(point => `${point.x}:${point.y}`)).size, ids.length);
      assert.ok(points['process-finish'].y > Math.max(...stages.map(stage => points[stage.id].y)));
      let forward = 0;
      for (let i = 0; i < stages.length; i++) {
        const stage = stages[i];
        const targets = stage.workflow ? stage.workflow.transitions.filter(route => route.requiresCompletion).map(route => route.targetStageId || 'process-finish') : [ids[i + 1]];
        for (const target of targets) if (ids.indexOf(target) > i) {
          assert.ok(points[target].y > points[stage.id].y, `${stage.title} -> ${points[target].title} goes down`); forward++;
        }
      }
      return { stages: stages.length, forward, lanes: new Set(Object.values(points).map(point => point.x)).size };
    };
    console.log('Default real-process flow:', await assertFlow());
    await assertIndependentRoutes(page);
    assert.equal(await page.locator('.graph-node strong').first().evaluate(node => getComputedStyle(node).fontSize), '18px');
    assert.equal(await page.locator('.graph-edge text').first().evaluate(node => getComputedStyle(node).fontSize), '14px');
    await arrange('Слева направо');
    const horizontal = Object.values(await positions());
    assert.ok(horizontal.every(point => point.y === horizontal[0].y));
    await arrange('По ходу процесса');
    assert.deepEqual(await positions(), initial, 'explicit action uses the same logical layout');
    await page.reload(); await settle();
    assert.deepEqual(await positions(), initial, 'logical arrangement is persisted');
    await fs.mkdir(path.resolve(__dirname, '../../artifacts/process-graph-flow'), { recursive: true });
    await page.screenshot({ path: path.resolve(__dirname, '../../artifacts/process-graph-flow/start.png') });
    const firstNode = page.locator(`.graph-node[data-node-id="${ids[0]}"]`);
    await firstNode.press('ArrowRight'); await settle();
    assert.equal((await positions())[ids[0]].x, initial[ids[0]].x + 10);
    await page.reload(); await settle();
    assert.equal((await positions())[ids[0]].x, initial[ids[0]].x + 10, 'manual move is not replaced by automatic layout');
    await arrange('По ходу процесса');
    assert.deepEqual(await positions(), initial, 'explicit arrangement replaces manual coordinates');
    await page.getByRole('button', { name: 'Вместить', exact: true }).click();
    await page.screenshot({ path: path.resolve(__dirname, '../../artifacts/process-graph-flow/wide.png') });
    // Keep a readable 100% detail image as well as the overview.
    await page.getByLabel('Масштаб графа', { exact: true }).selectOption({ label: '100%' });
    await page.screenshot({ path: path.resolve(__dirname, '../../artifacts/process-graph-flow/detail.png') });
    const cdp = await context.newCDPSession(page);
    const { windowId } = await cdp.send('Browser.getWindowForTarget');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 900 } });
    await page.getByRole('button', { name: 'Вместить', exact: true }).click(); await settle();
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1), 'no page overflow on narrow window');
    assert.equal(await page.locator('.graph-node strong').first().evaluate(node => getComputedStyle(node).fontSize), '18px');
    await assertFlow();
    await assertIndependentRoutes(page);
    await page.screenshot({ path: path.resolve(__dirname, '../../artifacts/process-graph-flow/narrow.png') });
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
    assert.deepEqual(errors, []); assert.deepEqual(writes, []);
    console.log('PASS: visible Chrome, current process, complete non-overlapping transition labels, normal font sizes, both layout actions, persistence, wide/narrow windows; no API writes.');
  } finally { await browser.close(); await new Promise(resolve => server.close(resolve)); }
})().catch(error => { console.error(error); process.exitCode = 1; });
