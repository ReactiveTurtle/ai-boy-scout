import assert from 'node:assert/strict';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchChrome } from '../ProjectContentSmoke/chrome.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.PLAYWRIGHT_MODULE) throw new Error('Use invoke-verify.ps1 and PLAYWRIGHT_MODULE.');
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
const output = resolve(process.env.WORKTREE_SIZE_OUTPUT ?? 'artifacts/worktree-size/baseline');
await mkdir(output, { recursive: true });
let owned;
try { owned = await launchChrome(chromium, output); }
catch (error) {
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: false, blockedAt: 'chrome-bootstrap', failure: error.stack, screenshots: [], visualVerified: false }, null, 2));
  throw error;
}
const browser = owned.browser;
const context = await browser.newContext({ viewport: null }), page = await context.newPage();
page.setDefaultTimeout(30000);
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207', result = { errors: [], writes: [], layouts: [], checks: [] };
const baseline = process.argv.includes('--baseline'), candidate = process.env.WORKTREE_SIZE_PACKAGE;
let mode = 'cold', sizeRows = [], releaseFirst, releaseRefresh, refreshCalls = 0;
const firstGate = new Promise(resolve => releaseFirst = resolve);
const envelope = () => ({ loaded: true, updating: false, observedAt: '2026-12-07T10:00:00Z', error: null, storageError: null,
  contextLimitReached: false, snapshot: { repositoryPath: result.repository, worktrees: sizeRows } });
page.on('pageerror', e => result.errors.push(e.message));
await context.route('**/api/**', async route => {
  if (!baseline && candidate && /\/git-worktrees\/projects\/[^/]+\/sizes(?:\/refresh)?(?:\?|$)/.test(route.request().url())) {
    if (mode === 'cold') await firstGate;
    if (route.request().method() === 'POST') { refreshCalls++; await new Promise(resolve => releaseRefresh = resolve); }
    if (mode === 'network-error') return route.fulfill({ status: 503, contentType: 'application/json', body: JSON.stringify({ error: 'Тестовая ошибка чтения размера' }) });
    return route.fulfill({ contentType: 'application/json', body: JSON.stringify(envelope()) });
  }
  if (['GET', 'HEAD', 'OPTIONS'].includes(route.request().method())) return route.continue();
  result.writes.push(route.request().url()); return route.abort();
});
if (!baseline && candidate) {
  const manifest = JSON.parse(await readFile(join(candidate, 'plugin.json'), 'utf8')); assert.equal(manifest.id, 'git-worktrees');
  result.candidate = resolve(candidate); result.candidateVersion = manifest.version; result.controlledSizeProjection = true;
  const bundle = await readFile(join(candidate, 'ui/main.js'), 'utf8');
  await context.route('**/api/plugins/git-worktrees/assets/ui/main.js*', route => route.fulfill({ contentType: 'text/javascript; charset=utf-8', body: bundle }));
}
async function inspect(list, name) {
  const layout = await list.evaluate(element => {
    const root = element.shadowRoot, box = e => { const r = e.getBoundingClientRect(); return { left: r.left, right: r.right, width: r.width }; };
    return { width: innerWidth, overflow: document.documentElement.scrollWidth > innerWidth + 1,
      sizes: [...root.querySelectorAll('.worktree-size')].map(e => ({ text: e.textContent.trim(), font: getComputedStyle(e).fontSize, ...box(e) })),
      clipped: [...root.querySelectorAll('.worktree-card')].flatMap(card => {
        const bounds = box(card); return [...card.querySelectorAll('.worktree-size,.size-warning,.size-retry')].filter(e => {
          const r = box(e); return r.left < bounds.left - 1 || r.right > bounds.right + 1;
        }).map(e => e.textContent.trim());
      }) };
  });
  assert(!layout.overflow, name + ': page overflow'); assert.deepEqual(layout.clipped, [], name + ': clipped size UI');
  assert(layout.sizes.every(size => size.font === '14px'), name + ': semantic text scale');
  result.layouts.push({ name, ...layout });
  await page.screenshot({ path: join(output, name + '.png'), fullPage: true, timeout: 10000 });
}
try {
  let project;
  if (process.env.WORKTREE_SIZE_PROJECT) project = { id: process.env.WORKTREE_SIZE_PROJECT };
  else {
    const response = await page.request.get(base + '/api/projects'); assert(response.ok());
    const projects = await response.json(); project = projects.find(p => /service.management/i.test(p.name)) ?? projects[0];
  }
  assert(project);
  result.project = project.id;
  await page.goto(`${base}/projects/${project.id}`);
  const list = page.locator('tg-worktree-catalog');
  await list.locator('.worktree-card').first().waitFor();
  await page.evaluate(() => document.fonts.ready);
  result.rows = await list.locator('.worktree-card').count();
  result.width = await page.evaluate(() => innerWidth);
  if (baseline) await page.screenshot({ path: join(output, 'baseline-wide.png'), fullPage: true, timeout: 10000 });
  else if (candidate) {
    const inventory = await list.evaluate(element => element.inventory); assert(inventory?.worktrees?.length);
    result.repository = inventory.repositoryPath;
    sizeRows = inventory.worktrees.map((tree, index) => ({ path: tree.path, bytes: index === 0 ? 0 : (index + 1) * 1024 ** 3,
      observedAt: '2026-12-07T10:00:00Z', skippedLinks: index === 1 ? 2 : 0, error: null }));
    assert((await list.locator('.worktree-size').allTextContents()).some(text => text.includes('в очереди')));
    assert.equal(await list.getByRole('status', { name: 'Подсчёт размера worktree' }).count(), 0, 'Unknown queued work must not all appear active');
    assert.equal(await list.locator('.worktree-card').count(), inventory.worktrees.length, 'Delayed sizes must not delay catalog');
    const search = list.getByRole('searchbox', { name: 'Поиск worktree' });
    const term = inventory.worktrees[0].branch ?? inventory.worktrees[0].path;
    await search.fill(term); assert.equal(await search.inputValue(), term);
    await inspect(list, 'pending-wide');
    mode = 'ready'; releaseFirst();
    await list.locator('.worktree-size time').first().waitFor();
    await search.fill(''); await inspect(list, 'sizes-wide');
    assert((await list.locator('.worktree-size').allTextContents()).some(text => text.includes('0 Б')));
    assert.equal(await list.locator('.size-spinner').count(), 0);
    const goodTimes = await list.locator('.worktree-size time').evaluateAll(elements => elements.map(e => e.dateTime));
    await search.fill(term); mode = 'network-error';
    await list.locator('.size-read-error').waitFor();
    assert.equal(await search.inputValue(), term); assert(await list.locator('.worktree-size time').count());
    await inspect(list, 'retained-error-wide');
    const retry = list.locator('.size-read-error').getByRole('button', { name: 'Повторить замер' });
    await retry.click(); assert(await retry.isDisabled());
    assert.equal(refreshCalls, 1, 'One click must send only one refresh');
    mode = 'ready'; releaseRefresh(); await list.locator('.size-read-error').waitFor({ state: 'detached' });
    assert.equal(await search.inputValue(), term); await search.fill('');
    assert.deepEqual(await list.locator('.worktree-size time').evaluateAll(elements => elements.map(e => e.dateTime)), goodTimes, 'A request/retry must not fabricate a new successful timestamp');
    sizeRows[1] = { ...sizeRows[1], error: 'Тестовая недоступность папки: длинная русская причина для проверки переноса текста и сохранения предыдущего размера.' };
    await list.locator('.size-warning').first().waitFor(); await inspect(list, 'row-error-wide');
    result.checks.push('delayed size leaves catalog/search available', 'logical zero and binary units', 'no background spinner', 'error retains data/time/input', 'local retry and duplicate protection', 'per-row stale result');
    const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 1000 } });
    await inspect(list, 'sizes-narrow');
    sizeRows[1] = { ...sizeRows[1], error: null }; await list.locator('.size-warning').waitFor({ state: 'detached' });
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
    await inspect(list, 'final-candidate-controlled');
  } else {
    await list.locator('.worktree-size time').first().waitFor(); await inspect(list, 'installed-wide');
    const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 1000 } });
    await inspect(list, 'installed-narrow');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
    await inspect(list, 'final-installed');
  }
  assert.deepEqual(result.errors, []); assert.deepEqual(result.writes, []); result.passed = true;
} catch (error) { result.failure = error.stack; throw error; }
finally { releaseFirst(); releaseRefresh?.(); await writeFile(join(output, 'result.json'), JSON.stringify(result, null, 2)); await owned.close(); }
console.log(JSON.stringify({ passed: result.passed, output }));
