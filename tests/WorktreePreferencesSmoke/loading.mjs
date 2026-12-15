import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
const output = resolve(process.env.WORKTREE_PROFILE_OUTPUT ?? 'artifacts/worktree-preferences/loading'); await mkdir(output, { recursive: true });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null });
const page = await context.newPage(); page.setDefaultTimeout(20000);
const errors = [], writes = [], requests = [], checks = [];
page.on('pageerror', error => errors.push(error.message));
await context.route('**/api/**', route => {
  if (['GET', 'HEAD', 'OPTIONS'].includes(route.request().method())) return route.continue();
  writes.push(route.request().url()); return route.abort();
});
let mode = 'hold', gate, entered, snapshot;
await context.route('**/git/worktrees*', async route => {
  const url = new URL(route.request().url()); requests.push(url.search);
  if (!url.searchParams.has('details')) return route.continue();
  if (mode === 'fail') return route.fulfill({ status: 503, json: { message: 'Fixture: Git temporarily unavailable' } });
  const response = await route.fetch({ timeout: 120000 }); snapshot = await response.json();
  if (mode === 'empty') snapshot = { ...snapshot, worktrees: [] };
  const payload = snapshot;
  if (gate) { entered.resolve(); await gate.promise; }
  return route.fulfill({ response, json: payload });
});
const cards = page.locator('.worktree-card'), initialLoader = page.getByRole('status', { name: 'Загрузка списка worktree', exact: true });
const busy = page.locator('section[aria-labelledby="worktrees-heading"]');
const ready = () => page.waitForFunction(() => document.querySelector('section[aria-labelledby="worktrees-heading"]')?.getAttribute('aria-busy') === 'false', null, { timeout: 120000 });
const rows = () => page.locator('.worktree-card .worktree-path').allTextContents();
function hold() { gate = Promise.withResolvers(); entered = Promise.withResolvers(); }
async function release() { gate.resolve(); gate = null; await ready(); }
async function settledFrames() { await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)))); }
function expected(sort, states = []) {
  const comparer = new Intl.Collator('ru', { sensitivity: 'base', numeric: true });
  const rank = tree => { const s = tree.summary, available = tree.exists && !tree.prunable && s?.accessible !== false, ready = available && s?.state === 'Ready';
    return !available ? 0 : s?.hasConflicts ? 1 : !ready ? 2 : s.behind > 0 ? 3 : s.isDirty ? 4 : s.ahead > 0 ? 5 : s.upstreamState !== 'Ready' ? 6 : 7; };
  return snapshot.worktrees.filter(tree => !states.length || tree.summary?.state === 'Ready' && tree.summary.isDirty === true).sort((a, b) => {
    if (a.isMainWorktree !== b.isMainWorktree) return a.isMainWorktree ? -1 : 1;
    const name = comparer.compare(a.branch ?? 'Detached HEAD', b.branch ?? 'Detached HEAD') || comparer.compare(a.path, b.path);
    if (sort === 'problems') return rank(a) - rank(b) || name;
    const date = tree => tree.summary?.state === 'Ready' && tree.summary.lastCommitAt ? Date.parse(tree.summary.lastCommitAt) : null;
    const left = date(a), right = date(b);
    return left === null || right === null ? left === right ? name : left === null ? 1 : -1 : (sort === 'commit-new' ? right - left : left - right) || name;
  }).map(tree => tree.path);
}
try {
  const projects = await (await page.request.get(base + '/api/projects')).json(); assert(projects.length);
  const project = projects[0], url = `${base}/projects/${project.id}`;
  await context.addInitScript(() => {
    window.catalogFrames = [];
    const record = () => {
      const rows = [...document.querySelectorAll('.worktree-card .worktree-path')].map(node => node.textContent);
      if (rows.length && JSON.stringify(rows) !== JSON.stringify(window.catalogFrames.at(-1))) window.catalogFrames.push(rows);
      requestAnimationFrame(record);
    }; requestAnimationFrame(record);
  });
  await context.addInitScript(id => {
    const key = `todograph.worktree-selection.v1.${id}`;
    if (!localStorage.getItem(key)) localStorage.setItem(key, JSON.stringify({ search: '', states: [], type: 'all', sort: 'commit-new' }));
  }, project.id);
  for (const [sort, states] of [['commit-new', []], ['commit-old', []], ['problems', []], ['commit-new', ['dirty']]]) {
    if (page.url().startsWith(base)) await page.evaluate(([id, sort, states]) => {
      localStorage.setItem(`todograph.worktree-selection.v1.${id}`, JSON.stringify({ search: '', states, type: 'all', sort }));
      localStorage.removeItem(`todograph.worktree-snapshot.v1.${id}`);
    }, [project.id, sort, states]);
    hold(); mode = 'hold';
    await page.goto(url); await entered.promise;
    await settledFrames();
    await page.screenshot({ path: resolve(output, 'initial-held.png'), fullPage: true });
    assert.equal(await cards.count(), 0, 'Do not render lightweight inventory before details and sorting are ready');
    await initialLoader.waitFor();
    assert.equal(await initialLoader.evaluate(node => node.closest('[aria-busy]')?.getAttribute('aria-busy')), 'true');
    assert.equal(await page.locator('.empty-card,.result-count,#worktrees-heading span').count(), 0, 'No premature empty state or confirmed counts');
    await page.emulateMedia({ reducedMotion: 'reduce' });
    assert.equal(await initialLoader.evaluate(node => getComputedStyle(node, '::before').animationName), 'none');
    await page.emulateMedia({ reducedMotion: 'no-preference' });
    const order = expected(sort, states); await release(); await settledFrames();
    assert.deepEqual(await rows(), order); assert.deepEqual(await page.evaluate(() => window.catalogFrames), order.length ? [order] : [], 'First painted rows already have final order');
    checks.push({ name: 'native first paint ' + sort, states, count: order.length });
  }
  await page.getByRole('button', { name: 'Сбросить всё', exact: true }).click(); await settledFrames();
  const previous = await rows(); hold(); mode = 'hold';
  const previousTime = await page.locator('.snapshot-freshness time').getAttribute('datetime');
  await page.getByRole('button', { name: 'Обновить', exact: true }).click(); await entered.promise;
  assert.equal(await busy.getAttribute('aria-busy'), 'true'); assert.deepEqual(await rows(), previous, 'Refresh retains the complete prior snapshot');
  assert.equal(await page.locator('.snapshot-freshness time').getAttribute('datetime'), previousTime);
  assert.equal(await page.locator('.loading-preloader').count(), 0, 'Background refresh must not flash a spinner');
  await release(); assert.deepEqual(await rows(), expected('commit-new'));
  mode = 'fail'; await page.getByRole('button', { name: 'Обновить', exact: true }).click();
  await page.getByRole('alert').waitFor(); await ready(); assert.deepEqual(await rows(), previous); await page.locator('.stale').waitFor();
  await page.reload(); await page.getByRole('alert').waitFor();
  assert.deepEqual(await rows(), previous, 'Reload during failure restores the last successful snapshot');
  assert.equal(await initialLoader.count(), 0); await page.getByText('Сохранённый снимок', { exact: true }).waitFor();
  hold(); mode = 'hold'; await page.getByRole('button', { name: 'Обновить', exact: true }).click(); await entered.promise;
  assert.equal(await initialLoader.count(), 0); await release(); assert.deepEqual(await rows(), expected('commit-new'));
  await page.evaluate(id => localStorage.removeItem(`todograph.worktree-snapshot.v1.${id}`), project.id);
  hold(); mode = 'empty'; await page.reload(); await entered.promise; await initialLoader.waitFor();
  assert.equal(await page.locator('.empty-card').count(), 0); await release();
  await page.getByRole('heading', { name: 'Git не вернул зарегистрированных worktree.', exact: true }).waitFor();
  await page.screenshot({ path: resolve(output, 'empty-result.png'), fullPage: true });
  assert.deepEqual(errors, []); assert.deepEqual(writes, []); assert(requests.every(query => query.includes('details=true')), 'Catalog requests only the complete snapshot');
  await writeFile(resolve(output, 'result.json'), JSON.stringify({ passed: true, checks, requests, errors, writes, fixtures: ['HTTP503', 'empty inventory'], nativeInventoryHeld: true }, null, 2));
  console.log('PASS installed catalog preloader, first painted sort order, stable refresh, error/retry/empty and reduced motion. ' + output);
} finally { gate?.resolve(); await browser.close(); }
