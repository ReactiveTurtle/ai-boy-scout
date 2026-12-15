import assert from 'node:assert/strict';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { createHash } from 'node:crypto';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207', output = resolve(process.env.REMARKS_PROFILE_OUTPUT ?? 'artifacts/plugin-workflow/remarks-before');
await mkdir(output, { recursive: true });
const result = { scan: [], api: [], opens: [], errors: [], writes: [] };
const save = () => writeFile(join(output, 'timing.json'), JSON.stringify(result, null, 2));
async function get(path) { const start = performance.now(), response = await fetch(base + path), body = await response.json(); assert(response.ok, `${path}: ${response.status}`); return { body, ms: performance.now() - start }; }
const digest = items => createHash('sha256').update(JSON.stringify(items)).digest('hex');
let browser;
try {
  let selected;
  for (const project of (await get('/api/projects')).body) {
    const inventory = (await get(`/api/projects/${project.id}/git/worktrees`)).body;
    for (const tree of inventory.worktrees.filter(tree => tree.exists && !tree.prunable)) {
      const query = new URLSearchParams({ directory: tree.path }), path = `/api/projects/${project.id}/git/review/comments?${query}`;
      const { body, ms } = await get(path);
      const scan = { projectId: project.id, directory: tree.path, ms, totalCount: body.totalCount, openCount: body.openCount,
        lines: body.items.filter(item => item.target.line).length, replies: body.items.filter(item => item.latestReply).length };
      result.scan.push(scan);
      if (body.totalCount > 0 && (!selected || scan.openCount > selected.openCount || scan.openCount === selected.openCount && scan.lines > selected.lines)) selected = { ...scan, path };
    }
  }
  assert(selected, 'No existing local remarks were found; do not create remarks in the user database just for profiling.');
  result.selected = selected; await save();
  for (let round = 0; round < 3; round++) {
    const { body, ms } = await get(selected.path);
    result.api.push({ ms, items: body.items.length, totalCount: body.totalCount, openCount: body.openCount, digest: digest(body.items) }); await save();
  }
  const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
  browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  for (let round = 0; round < 2; round++) {
    const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(90000);
    const origin = performance.now(), starts = new Map(), pending = new Set(), open = { round, requests: [] };
    const relevant = request => /\/git\/review\/comments(?:\/[0-9a-f-]+)?$|\/discussion$|\/line-sources$/.test(new URL(request.url()).pathname);
    result.opens.push(open);
    page.on('pageerror', error => result.errors.push(error.message));
    page.on('request', request => { if (request.url().includes('/api/')) starts.set(request, performance.now()); if (relevant(request)) pending.add(request); });
    page.on('requestfinished', request => { pending.delete(request); if (starts.has(request)) open.requests.push({ path: new URL(request.url()).pathname,
      startMs: starts.get(request) - origin, ms: performance.now() - starts.get(request), method: request.method() }); });
    page.on('requestfailed', request => { pending.delete(request); if (relevant(request)) open.failedRequests = [...(open.failedRequests ?? []), { path: new URL(request.url()).pathname, error: request.failure()?.errorText }]; });
    const waitEnrichment = async () => {
      const settled = lines => {
        const node = document.querySelector('app-worktree-review .remarks');
        return node?.getAttribute('aria-busy') === 'false' && node.querySelectorAll('.line-relevance').length === lines &&
          !node.querySelector('[aria-busy="true"]') && !node.textContent.includes('Проверяем строку');
      };
      do {
        await Promise.all([...pending].map(async request => { const response = await request.response(); assert(response?.ok()); await response.finished(); }));
        await page.waitForFunction(settled, selected.lines, { timeout: 120000 });
      } while (pending.size);
      // Guard the measurement itself, immediately before timing/screenshot.
      assert.equal(await page.evaluate(settled, selected.lines), true, 'The displayed enrichment must actually be complete');
    };
    await context.route('**/*', route => {
      const request = route.request(), url = new URL(request.url());
      if (!['localhost', '127.0.0.1', '[::1]'].includes(url.hostname)) return route.abort();
      const evidenceRead = request.method() === 'POST' && url.pathname === `/api/plugins/git-changes/projects/${selected.projectId}/line-sources` && request.postDataJSON()?.directory === selected.directory;
      if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method()) && !evidenceRead) { result.writes.push(url.pathname); return route.abort(); }
      return route.continue();
    });
    try {
      await page.goto(`${base}/projects/${selected.projectId}/worktree?${new URLSearchParams({ directory: selected.directory })}`);
      const tab = page.locator('.workspace-tabs').getByRole('button', { name: /^Замечания/ }); await tab.waitFor();
      const start = performance.now(); await tab.click();
      const remarks = page.locator('app-worktree-review .remarks'); await remarks.waitFor();
      await page.waitForFunction(() => { const node = document.querySelector('app-worktree-review .remarks'); return node?.getAttribute('aria-busy') === 'false' && (node.querySelector('.remark') || node.textContent.includes('В загруженной части списка')); });
      open.tabReadyMs = performance.now() - start; open.pageReadyMs = performance.now() - origin;
      // A default Open filter can hide every existing remark. Profile actual visible bodies,
      // not an empty state whose hidden relevance/discussion requests are still running.
      if (!selected.openCount) { await remarks.getByRole('combobox', { name: 'Фильтр замечаний', exact: true }).selectOption('all'); open.filter = 'all'; }
      for (const card of await remarks.locator('.remark').all()) {
        const toggle = card.getByRole('button', { name: 'Раскрыть замечание', exact: true });
        if (await toggle.count()) { await toggle.click(); await card.getByRole('button', { name: 'Свернуть замечание', exact: true }).waitFor(); }
      }
      open.cards = await remarks.locator('.remark').count();
      assert(open.cards > 0, 'Existing remark bodies must actually be visible for this measurement');
      open.visibleBodiesMs = performance.now() - start;
      await page.screenshot({ path: join(output, `opened-${round}.png`), fullPage: true });
      await save();
      await waitEnrichment();
      open.initialAllMs = performance.now() - start;
      open.initialLines = await remarks.locator('.line-relevance').allTextContents();
      await page.screenshot({ path: join(output, `initial-complete-${round}.png`), fullPage: true });
      await save();
      await page.waitForFunction(() => { const node = document.querySelector('tg-git-changes'); return node?.state && !node.loading && !node.parentLoading; });
      const listResponse = page.waitForResponse(response => response.request().method() === 'GET' && new URL(response.url()).pathname === new URL(base + selected.path).pathname);
      // Observe a new source response, not a stale DOM state left by the previous check.
      const sourceResponse = page.waitForResponse(response => new URL(response.url()).pathname.endsWith('/line-sources'));
      const refresh = performance.now(); await remarks.getByRole('button', { name: 'Обновить замечания', exact: true }).click();
      const list = await listResponse; assert(list.ok()); await list.finished();
      await page.waitForFunction(() => document.querySelector('app-worktree-review .remarks')?.getAttribute('aria-busy') === 'false');
      open.refreshedListMs = performance.now() - refresh;
      try {
        const source = await sourceResponse; assert(source.ok()); await source.finished();
        await waitEnrichment();
        open.refreshedAllMs = performance.now() - refresh;
      } catch { open.enrichmentTimedOut = true; }
      open.lineReads = open.requests.filter(request => request.path.endsWith('/line-sources')).length;
      open.discussionReads = open.requests.filter(request => request.path.endsWith('/discussion')).length;
      open.detailReads = open.requests.filter(request => /\/git\/review\/comments\/[0-9a-f-]+$/.test(request.path)).length;
      open.current = await remarks.locator('.line-relevance.current').count(); open.outdated = await remarks.locator('.line-relevance.outdated').count();
      open.finalLines = await remarks.locator('.line-relevance').allTextContents();
      await page.screenshot({ path: join(output, `refreshed-${round}.png`), fullPage: true });
      await save(); console.log(JSON.stringify({ ...open, requests: undefined }));
      if (round === 1 && process.env.REMARKS_PROFILE_UI_STATES === '1') {
        const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
        await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
        await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } });
        await remarks.scrollIntoViewIfNeeded();
        await page.screenshot({ path: join(output, 'narrow.png'), fullPage: true });
        open.narrow = await page.evaluate(() => ({ width: innerWidth, scrollWidth: document.documentElement.scrollWidth,
          fontSizes: [...document.querySelectorAll('app-worktree-review .remarks .comment-text')].map(node => getComputedStyle(node).fontSize) }));
        assert(open.narrow.scrollWidth <= open.narrow.width + 1, 'Remarks must not overflow the narrow window');
        await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
        await remarks.scrollIntoViewIfNeeded();
        await page.screenshot({ path: join(output, 'final-wide.png'), fullPage: true });
        await save();
      }
    } finally { await context.close(); }
    if (result.opens.at(-1)?.enrichmentTimedOut) break;
  }
  assert.deepEqual(result.errors, []); assert.deepEqual(result.writes, []);
  assert(result.opens.every(open => !open.enrichmentTimedOut && open.initialAllMs && open.refreshedAllMs), 'Every measurement must finish the actual enrichment');
  if (process.env.REMARKS_PROFILE_BASELINE) {
    const before = JSON.parse(await readFile(resolve(process.env.REMARKS_PROFILE_BASELINE), 'utf8'));
    assert.equal(result.selected.projectId, before.selected.projectId); assert.equal(result.selected.directory, before.selected.directory);
    assert(result.api.every(sample => sample.digest === before.api[0].digest), 'The same saved comments/replies must be measured');
    assert.deepEqual(result.opens.map(open => open.finalLines), before.opens.map(open => open.finalLines), 'Line conclusions must be preserved');
    const median = values => { const sorted = [...values].sort((a, b) => a - b), mid = Math.floor(sorted.length / 2); return sorted.length % 2 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2; };
    result.comparison = Object.fromEntries(['visibleBodiesMs', 'initialAllMs', 'refreshedAllMs'].map(key => {
      const beforeMs = median(before.opens.map(open => open[key])), afterMs = median(result.opens.map(open => open[key]));
      return [key, { beforeMs, afterMs, reductionPercent: (1 - afterMs / beforeMs) * 100 }];
    }));
    console.log('COMPARISON', JSON.stringify(result.comparison));
  }
  console.log('REMARKS', JSON.stringify({ selected, api: result.api, output }));
} catch (error) { result.failure = String(error); throw error; }
finally { await save(); await browser?.close(); }
