const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const http = require('node:http');
const { chromium } = require(process.argv[2] || 'C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/node_modules/playwright');
const { assertIndependentRoutes } = require('../ITR125ProcessGraphSmoke/geometry.cjs');

(async () => {
  assert.ok(process.env.BOY_SCOUT_VERIFY_SESSION, 'Run through invoke-verify.ps1');
  let base = 'http://127.0.0.1:5207';
  const current = (await fetch(base + '/api/processes').then(response => response.json()))[0];
  const oldText = await fs.readFile(path.resolve(__dirname, '../Fixtures/default-development-revision-15.md'), 'utf8');
  const stages = [...oldText.matchAll(/<!-- todograph:stage (.+) -->\r?\n\s*### ([^\r\n]+)/g)].map((match, position) => {
    const meta = JSON.parse(match[1]);
    return { id: meta.id, position, title: match[2], workflow: meta.workflow, backwardLink: meta.backwardLink,
      role: meta.role, openCodeModelOverride: meta.model, openCodeVariantOverride: meta.variant, instructions: '', completionCriteria: null };
  });
  assert.equal(stages.length, 31);
  const old = { ...current, blocks: [{ ...current.blocks[0], stages }] };
  const directory = path.resolve(__dirname, '../../artifacts/process-graph-loading'); await fs.mkdir(directory, { recursive: true });
  let server;
  if (process.argv.includes('--built')) {
    const root = path.resolve(__dirname, '../../src/TodoGraph.Api/wwwroot');
    server = http.createServer(async (request, response) => {
      const url = new URL(request.url, 'http://localhost');
      const file = path.resolve(root, path.extname(url.pathname) ? decodeURIComponent(url.pathname.slice(1)) : 'index.html');
      if (!file.startsWith(root + path.sep)) return response.writeHead(403).end();
      try {
        const content = await fs.readFile(file);
        response.writeHead(200, { 'Content-Type': { '.html': 'text/html', '.js': 'text/javascript', '.css': 'text/css', '.svg': 'image/svg+xml', '.wasm': 'application/wasm' }[path.extname(file)] || 'application/octet-stream' }).end(content);
      } catch { response.writeHead(404).end(); }
    });
    await new Promise(resolve => server.listen(0, '127.0.0.1', resolve)); base = `http://127.0.0.1:${server.address().port}`;
  }
  const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  try {
    const results = [];
    for (const scenario of ['clean', 'old-flow', 'old-horizontal', 'old-grid']) {
      const context = await browser.newContext({ viewport: null }); const page = await context.newPage();
      const errors = []; page.on('pageerror', error => errors.push(error.message));
      await page.addInitScript(() => {
        window.routingProbe = { posts: [], replies: [], failed: [] };
        const Native = window.Worker;
        window.Worker = class extends Native {
          constructor(...args) {
            super(...args);
            this.addEventListener('message', event => window.routingProbe.replies.push({ at: performance.now(), type: event.data.type,
              id: event.data.id, duration: event.data.duration, message: event.data.message }));
            this.addEventListener('error', event => window.routingProbe.failed.push(event.message));
          }
          postMessage(job, ...rest) {
            window.routingProbe.posts.push({ at: performance.now(), type: job.type, id: job.id,
              nodes: job.nodes?.map(node => ({ id: node.id, x: node.x, y: node.y })), edges: job.edges?.length });
            return super.postMessage(job, ...rest);
          }
        };
      });
      let catalog = scenario === 'old-flow' || scenario === 'old-horizontal' ? old : current;
      await page.route('**/api/**', route => route.fulfill({ json: new URL(route.request().url()).pathname === '/api/processes' ? [catalog] : [] }));
      if (scenario === 'old-grid') await page.addInitScript(({ processId, ids }) => {
        const positions = Object.fromEntries(ids.map((id, index) => {
          const row = Math.floor(index / 5); const col = row % 2 ? 4 - index % 5 : index % 5;
          return [id, { x: 24 + col * 600, y: 120 + row * 400 }];
        }));
        localStorage.setItem(`todograph.process-layout.v1.${processId}`, JSON.stringify(positions));
      }, { processId: current.id, ids: [...stages.map(stage => stage.id), 'process-finish'] });
      let start = Date.now();
      await page.goto(base + '/processes');
      if (catalog === old) {
        await page.locator('.graph-panel[data-routing-pending="false"]').waitFor({ timeout: 30000 });
        await page.locator('.graph-view-menu > summary').click();
        await page.getByRole('button', { name: scenario === 'old-flow' ? 'По ходу процесса' : 'Слева направо', exact: true }).click();
        await page.locator('.graph-panel[data-routing-pending="false"]').waitFor({ timeout: 30000 });
        catalog = current;
        start = Date.now();
        await page.reload();
      }
      let loaded = true;
      try { await page.locator('.graph-panel[data-routing-pending="false"]').waitFor({ timeout: 30000 }); }
      catch { loaded = false; }
      const data = await page.evaluate(() => ({ ...window.routingProbe,
        text: document.body.innerText.slice(0, 800), storage: Object.fromEntries(Object.entries(localStorage).filter(([key]) => key.startsWith('todograph.process-layout.'))) }));
      const nodes = data.posts.filter(post => post.type === 'route').at(-1)?.nodes || [];
      const overlaps = [];
      for (let a = 0; a < nodes.length; a++) for (let b = a + 1; b < nodes.length; b++) {
        const one = nodes[a]; const two = nodes[b];
        if (Math.abs(one.x - two.x) < 238 && Math.abs(one.y - two.y) < 144) overlaps.push([one.id, two.id]);
      }
      const result = { scenario, loaded, milliseconds: Date.now() - start, overlaps, errors, ...data };
      if (loaded && process.argv.includes('--verify')) {
        try { await assertIndependentRoutes(page); } catch (error) { errors.push(String(error)); }
        const saved = data.storage[`todograph.process-layout.v1.${current.id}`];
        if (saved) for (const [id, point] of Object.entries(JSON.parse(saved))) {
          const actual = nodes.find(node => node.id === id);
          if (actual && (actual.x !== point.x || actual.y !== point.y)) errors.push('Saved position changed: ' + id);
        }
      }
      results.push(result);
      await fs.writeFile(path.join(directory, scenario + '.json'), JSON.stringify(result, null, 2));
      await page.screenshot({ path: path.join(directory, scenario + '.png') });
      console.log(JSON.stringify({ scenario, loaded, milliseconds: result.milliseconds, overlaps: overlaps.length,
        posts: data.posts.map(post => ({ type: post.type, id: post.id, edges: post.edges })), replies: data.replies, errors }));
      await context.close();
    }
    await fs.writeFile(path.join(directory, 'results.json'), JSON.stringify(results, null, 2));
    if (process.argv.includes('--verify')) for (const result of results) {
      assert.equal(result.loaded, true, result.scenario + ' is still loading');
      assert.ok(result.milliseconds < 10000, `${result.scenario} opening took ${result.milliseconds} ms`);
      assert.deepEqual(result.overlaps, [], result.scenario + ' contains overlapping nodes');
      assert.deepEqual(result.errors, [], result.scenario + ' geometry/runtime errors');
    }
  } finally { await browser.close(); if (server) await new Promise(resolve => server.close(resolve)); }
})().catch(error => { console.error(error); process.exitCode = 1; });
