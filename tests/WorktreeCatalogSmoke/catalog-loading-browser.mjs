import assert from 'node:assert/strict';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
const output = resolve(process.env.WORKTREE_PROFILE_OUTPUT ?? 'artifacts/worktree-loading/catalog-before');
await mkdir(output, { recursive: true });
const response = await fetch(base + '/api/projects'); assert(response.ok);
const projects = await response.json(), project = projects.find(p => p.id === process.env.WORKTREE_PROFILE_PROJECT) ?? projects[0]; assert(project);
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const result = { projectId: project.id, rounds: [], writes: [], errors: [] };
try {
  for (let round = 0; round < 3; round++) {
    const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(120000);
    page.on('pageerror', error => result.errors.push(error.message));
    await context.route('**/*', route => {
      const request = route.request(), url = new URL(request.url());
      if (!['localhost', '127.0.0.1', '[::1]'].includes(url.hostname)) return route.abort();
      if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) { result.writes.push(url.pathname); return route.abort(); }
      return route.continue();
    });
    await page.addInitScript(id => localStorage.setItem(`todograph.worktree-selection.v1.${id}`, JSON.stringify({ search: '', states: [], type: 'all', sort: 'commit-new' })), project.id);
    const origin = performance.now(), pending = page.waitForResponse(r => new URL(r.url()).pathname === `/api/projects/${project.id}/git/worktrees` && r.url().includes('details=true'));
    await page.goto(`${base}/projects/${project.id}`);
    const detailed = await pending; assert(detailed.ok()); const snapshot = await detailed.json();
    const apiReadyMs = performance.now() - origin;
    await page.waitForFunction(() => document.querySelector('section[aria-labelledby="worktrees-heading"]')?.getAttribute('aria-busy') === 'false');
    const readyMs = performance.now() - origin;
    const rows = await page.locator('.worktree-card .worktree-path').allTextContents();
    assert.equal(rows.length, snapshot.worktrees.length);
    assert.equal(await page.getByRole('combobox', { name: 'Сортировка worktree', exact: true }).inputValue(), 'commit-new');
    result.rounds.push({ round, apiReadyMs, readyMs, count: rows.length, states: snapshot.worktrees.map(t => ({ path: t.path, summary: t.summary })) });
    if (round === 0) {
      await page.screenshot({ path: join(output, 'wide.png'), fullPage: true });
      const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
      await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
      await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } });
      await page.waitForFunction(() => innerWidth <= 650);
      assert(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1), 'Narrow page overflow');
      await page.screenshot({ path: join(output, 'narrow.png'), fullPage: true });
      await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
    }
    console.log(JSON.stringify({ round, apiReadyMs, readyMs, count: rows.length }));
    await context.close();
  }
  assert.deepEqual(result.writes, []); assert.deepEqual(result.errors, []);
  result.medianReadyMs = result.rounds.map(r => r.readyMs).toSorted((a, b) => a - b)[1];
  if (process.env.WORKTREE_PROFILE_BASELINE) {
    const before = JSON.parse(await readFile(resolve(process.env.WORKTREE_PROFILE_BASELINE), 'utf8'));
    assert.equal(before.projectId, result.projectId);
    const identity = round => round.states.map(({ path, summary: { observedAt, ...summary } }) => ({ path, summary }));
    for (const round of [...before.rounds, ...result.rounds]) assert.deepEqual(identity(round), identity(before.rounds[0]), 'Cannot compare timings of different catalogue observations');
    result.comparison = { sameObservations: true, beforeMs: before.medianReadyMs, afterMs: result.medianReadyMs,
      reductionPercent: 100 * (before.medianReadyMs - result.medianReadyMs) / before.medianReadyMs };
    console.log('COMPARISON', JSON.stringify(result.comparison));
  }
  console.log('MEDIAN', result.medianReadyMs);
} catch (error) { result.failure = String(error); throw error; }
finally { await writeFile(join(output, 'timing.json'), JSON.stringify(result, null, 2)); await browser.close(); }
