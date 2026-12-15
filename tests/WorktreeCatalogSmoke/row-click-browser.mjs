import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const base = process.argv[2] ?? 'http://127.0.0.1:5207';
const output = resolve('artifacts/worktree-catalog/row-click');
await mkdir(output, { recursive: true });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null, permissions: ['clipboard-read', 'clipboard-write'] });
const page = await context.newPage();
page.setDefaultTimeout(20000);
const checks = [], errors = [], writes = [];
let unavailable = false;
page.on('pageerror', error => errors.push(error.message));
// No test action may mutate the running application or launch Explorer.
await context.route('**/api/**', async route => {
  const request = route.request();
  if (!['GET', 'HEAD', 'OPTIONS'].includes(request.method())) { writes.push(request.url()); return route.abort(); }
  if (unavailable && new URL(request.url()).pathname.endsWith('/git/worktrees')) {
    const response = await route.fetch(), data = await response.json();
    data.worktrees = data.worktrees.map(tree => ({ ...tree, exists: false }));
    return route.fulfill({ response, json: data }); // Explicitly synthetic unavailable-UI coverage.
  }
  return route.continue();
});
try {
  const projects = await (await page.request.get(base + '/api/projects')).json();
  let project, tree;
  for (const candidate of projects) {
    const response = await page.request.get(`${base}/api/projects/${candidate.id}/git/worktrees?details=true`, { timeout: 120000 });
    if (!response.ok()) continue;
    const data = await response.json();
    const available = data.worktrees.filter(row => row.exists && !row.prunable && row.summary?.accessible !== false);
    tree = available.find(row => !row.isMainWorktree) ?? available[0];
    if (tree) { project = candidate; break; }
  }
  assert(project && tree, 'A readable installed worktree is required');
  const catalog = `${base}/projects/${project.id}`;
  const cards = page.locator('.worktree-card');
  const row = cards.filter({ has: page.locator('.worktree-path').filter({ hasText: tree.path }) }).first();
  async function openCatalog() {
    await page.goto(catalog);
    await page.waitForFunction(() => document.querySelector('section[aria-labelledby="worktrees-heading"]')?.getAttribute('aria-busy') === 'false', null, { timeout: 120000 });
    await row.waitFor();
  }
  async function navigated(name) {
    await page.waitForURL(url => url.pathname === `/projects/${project.id}/worktree` && url.searchParams.get('directory') === tree.path);
    await page.locator('app-worktree-page .repository-path code').filter({ hasText: tree.path }).waitFor();
    checks.push(name);
  }
  // Real pointer hit testing: force-click is intentionally not used. The link overlay
  // is the expected target, so click coordinates rather than the covered text node.
  async function clickArea(selector, name) {
    await openCatalog();
    const node = row.locator(selector);
    await node.scrollIntoViewIfNeeded();
    const box = await node.boundingBox(); assert(box, name);
    await page.mouse.click(box.x + box.width / 2, box.y + box.height / 2);
    await navigated(name);
  }
  await clickArea('h3', 'branch heading opens selected worktree');
  await clickArea('.worktree-path', 'directory opens selected worktree');
  await clickArea('.branch-icon', 'icon opens selected worktree');
  await clickArea('.commit-meta', 'commit metadata opens selected worktree');
  await openCatalog();
  const box = await row.boundingBox();
  await page.mouse.click(box.x + 3, box.y + box.height / 2);
  await navigated('row padding opens selected worktree');
  await openCatalog();
  const link = row.locator('.open-worktree');
  await link.focus();
  await page.keyboard.press('Enter');
  await navigated('keyboard Enter opens selected worktree');
  await openCatalog();
  await row.locator('.row-menu-trigger').click();
  const menu = page.locator('.row-menu:popover-open'); await menu.waitFor();
  assert.equal(page.url(), catalog);
  await menu.getByRole('button', { name: 'Скопировать путь', exact: true }).click();
  await page.getByRole('status').filter({ hasText: 'Путь скопирован' }).waitFor();
  assert.equal(await page.evaluate(() => navigator.clipboard.readText()), tree.path);
  assert.equal(page.url(), catalog);
  checks.push('menu and copy act independently, without navigation');
  await page.screenshot({ path: resolve(output, 'row-click.png'), fullPage: true });
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } });
  await page.waitForFunction(() => innerWidth <= 650);
  await clickArea('.worktree-path', 'narrow layout row opens selected worktree');
  await openCatalog();
  await row.locator('.row-menu-trigger').click(); await menu.waitFor();
  assert.equal(page.url(), catalog);
  assert.equal(await page.evaluate(() => document.documentElement.scrollWidth > innerWidth + 1), false);
  await page.screenshot({ path: resolve(output, 'row-click-narrow.png'), fullPage: true });
  checks.push('narrow layout menu stays independent; no horizontal overflow');
  unavailable = true;
  await openCatalog();
  assert.equal(await row.locator('.open-worktree').count(), 0);
  const unavailableBox = await row.boundingBox();
  await page.mouse.click(unavailableBox.x + 3, unavailableBox.y + unavailableBox.height / 2);
  assert.equal(page.url(), catalog);
  await row.locator('.row-menu-trigger').click(); await menu.waitFor();
  assert.equal(await menu.getByRole('button', { name: 'Открыть worktree', exact: true }).isDisabled(), true);
  checks.push('synthetic unavailable row does not navigate; its menu remains usable');
  assert.deepEqual(writes, []); assert.deepEqual(errors, []);
  await writeFile(resolve(output, 'result.json'), JSON.stringify({ passed: true, base, projectId: project.id, directory: tree.path, checks, writes, errors }, null, 2));
  console.log(`PASS visible Chrome: ${checks.length} row-click checks. ${output}`);
} finally { await browser.close(); }
