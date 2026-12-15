import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
const output = resolve(process.env.WORKTREE_PROFILE_OUTPUT ?? 'artifacts/worktree-loading/before');
await mkdir(output, { recursive: true });
const result = { api: [], cases: [], errors: [], writes: [] };
const save = () => writeFile(join(output, 'timing.json'), JSON.stringify(result, null, 2));
async function get(path) {
  const start = performance.now(), response = await fetch(base + path);
  assert(response.ok, `${response.status}: ${path}`);
  return { data: await response.json(), ms: performance.now() - start };
}
const { data: projects } = await get('/api/projects');
const project = projects.find(p => p.id === process.env.WORKTREE_PROFILE_PROJECT) ?? projects[0];
assert(project);
const inventoryPath = `/api/projects/${project.id}/git/worktrees`;
const { data: inventory } = await get(inventoryPath);
const tree = process.env.WORKTREE_PROFILE_DIRECTORY
  ? inventory.worktrees.find(t => t.path.toLowerCase() === process.env.WORKTREE_PROFILE_DIRECTORY.toLowerCase())
  : inventory.worktrees.find(t => !t.isMainWorktree && t.exists && !t.prunable && !t.locked);
assert(tree, 'Need a registered existing worktree');
result.project = project.id; result.directory = tree.path;
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
try {
  for (let round = 0; round < 3; round++) {
    const { data, ms } = await get(inventoryPath + '?details=true');
    result.api.push({ round, name: 'catalog', ms, worktrees: data.worktrees.length,
      states: data.worktrees.map(t => ({ path: t.path, state: t.summary?.state, changedFileCount: t.summary?.changedFileCount })) });
    await save();
  }
  for (let round = 0; round < 3; round++) {
    for (const mode of round % 2 ? ['hold-hidden-diff', 'normal'] : ['normal', 'hold-hidden-diff']) {
      const context = await browser.newContext({ viewport: null }), page = await context.newPage();
      page.setDefaultTimeout(120000);
      const item = { round, mode, requests: [], held: [] }, starts = new Map();
      const gate = Promise.withResolvers();
      let origin;
      page.on('pageerror', error => result.errors.push(error.message));
      page.on('request', request => { if (request.url().includes('/api/')) starts.set(request, performance.now()); });
      page.on('requestfinished', request => { if (starts.has(request)) item.requests.push({ path: new URL(request.url()).pathname,
        startMs: starts.get(request) - origin, ms: performance.now() - starts.get(request) }); });
      await context.route('**/*', async route => {
        const request = route.request(), url = new URL(request.url());
        if (!['localhost', '127.0.0.1', '[::1]'].includes(url.hostname)) return route.abort();
        if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) {
          result.writes.push(url.pathname); return route.abort();
        }
        if (mode === 'hold-hidden-diff' && url.pathname.startsWith(`/api/plugins/git-changes/projects/${project.id}/`)) {
          item.held.push(url.pathname); await gate.promise;
        }
        return route.continue();
      });
      try {
        origin = performance.now();
        await page.goto(`${base}/projects/${project.id}/worktree?${new URLSearchParams({ directory: tree.path })}`);
        await page.waitForFunction(() => { const node = document.querySelector('tg-development-chat'); return node?.state && !node.loading; });
        item.chatReadyMs = performance.now() - origin;
        await page.waitForFunction(() => document.querySelector('app-worktree-page .header-actions button')?.disabled === false);
        item.worktreeReadyMs = performance.now() - origin;
        item.ui = await page.locator('tg-development-chat').evaluate(node => ({ error: node.error, loading: node.loading,
          composerDisabled: node.shadowRoot.querySelector('textarea')?.disabled, width: innerWidth }));
        assert(!item.ui.error, item.ui.error);
        if (round === 0) await page.screenshot({ path: join(output, mode + '.png'), fullPage: true });
      } finally { gate.resolve(); }
      await page.waitForFunction(() => { const node = document.querySelector('tg-git-changes'); return node && !node.loading && !node.parentLoading; });
      await page.waitForFunction(() => { const node = document.querySelector('tg-git-commit'), push = node?.shadowRoot?.querySelector('tg-git-push'); return node && !node.loading && push && !push.countsLoading; });
      item.allReadyMs = performance.now() - origin;
      result.cases.push(item); await save();
      console.log(JSON.stringify(item));
      await context.close();
    }
  }
  const median = values => values.toSorted((a, b) => a - b)[Math.floor(values.length / 2)];
  result.summary = { catalogMs: median(result.api.map(item => item.ms)), ...Object.fromEntries(['normal', 'hold-hidden-diff'].map(mode => [mode,
    Object.fromEntries(['chatReadyMs', 'worktreeReadyMs', 'allReadyMs'].map(metric => [metric, median(result.cases.filter(item => item.mode === mode).map(item => item[metric]))]))])) };
  assert.deepEqual(result.errors, []); assert.deepEqual(result.writes, []);
  console.log('SUMMARY', JSON.stringify(result.summary));
} catch (error) { result.failure = String(error); throw error; }
finally { await save(); await browser.close(); }
