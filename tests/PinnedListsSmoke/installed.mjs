import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, dirname, join } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const output = resolve(process.argv[2]), project = process.argv[3] ?? '37db93da-0111-4b8f-ba22-db7b003d91bb', base = 'http://127.0.0.1:5207';
await mkdir(dirname(output), { recursive: true }); await mkdir(output, { recursive: false });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? 'C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/workshop-images-browser-itr048-dc8cee/node_modules/playwright/index.mjs'));
const options = { channel: 'chrome', headless: false, args: ['--start-maximized'], viewport: null, timeout: 15000 }, profile = join(output, 'owned-profile');
let context; const errors = [], writes = [], checks = [];
async function open() {
  context = await chromium.launchPersistentContext(profile, options);
  await context.route('**/api/**', route => { if (!['GET', 'HEAD', 'OPTIONS'].includes(route.request().method())) { writes.push(route.request().url()); return route.abort(); } return route.continue(); });
  context.on('page', page => page.on('pageerror', error => errors.push(error.message)));
  const page = context.pages()[0] ?? await context.newPage(); page.setDefaultTimeout(15000); return page;
}
try {
  const catalog = await (await fetch(base + '/api/plugins')).json(), plugin = catalog.plugins.find(item => item.id === 'git-worktrees'); assert.equal(plugin.version, '2.0.7.3');
  let page = await open(); await page.goto(base, { waitUntil: 'domcontentloaded', timeout: 15000 });
  const rows = page.locator('.project-card'), target = rows.locator('.pin-action').last(); await target.waitFor();
  const projectId = await target.locator('..').getAttribute('data-project-id');
  await target.click(); assert.equal(await rows.first().getAttribute('data-project-id'), projectId); assert.equal(new URL(page.url()).pathname, '/');
  await page.reload(); await rows.first().waitFor(); assert.equal(await rows.first().getAttribute('data-project-id'), projectId);
  await page.screenshot({ path: join(output, 'projects-wide.png'), timeout: 5000 }); checks.push('installed host: project pin, no navigation, reload');
  await page.goto(`${base}/projects/${project}`, { waitUntil: 'domcontentloaded', timeout: 15000 });
  const widget = page.locator('tg-worktree-catalog'), trees = widget.locator('.worktree-card'); await trees.first().waitFor();
  const path = await trees.last().getAttribute('data-tree');
  const pinnedRow = widget.locator(`[data-tree=${JSON.stringify(path)}]`), pin = pinnedRow.locator('.pin-action');
  await pin.click(); assert.equal(await trees.first().getAttribute('data-tree'), path); assert.equal(await pin.getAttribute('aria-pressed'), 'true');
  await pin.focus(); await page.keyboard.press('Space'); assert.equal(await pin.getAttribute('aria-pressed'), 'false'); await pin.click();
  await page.reload(); await pin.waitFor(); assert.equal(await trees.first().getAttribute('data-tree'), path); checks.push('installed exact plugin2.0.7.3: pin/unpin/keyboard/reload');
  await page.screenshot({ path: join(output, 'worktrees-wide.png'), timeout: 5000 });
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } }); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } }); await page.waitForFunction(() => innerWidth < 600);
  assert(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1)); await page.screenshot({ path: join(output, 'worktrees-narrow.png'), timeout: 5000 });
  await page.goto(base, { waitUntil: 'domcontentloaded', timeout: 15000 }); await page.locator('.pin-action').first().waitFor(); assert(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1)); await page.screenshot({ path: join(output, 'projects-narrow.png'), timeout: 5000 });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } }); await cdp.detach(); await context.close();
  page = await open(); await page.goto(base, { waitUntil: 'domcontentloaded', timeout: 15000 }); await page.locator('.project-card').first().waitFor(); assert.equal(await page.locator('.project-card').first().getAttribute('data-project-id'), projectId);
  await page.goto(`${base}/projects/${project}`, { waitUntil: 'domcontentloaded', timeout: 15000 }); await page.locator('tg-worktree-catalog .pin-action').first().waitFor(); assert.equal(await page.locator('tg-worktree-catalog .worktree-card').first().getAttribute('data-tree'), path);
  await page.screenshot({ path: join(output, 'final.png'), timeout: 5000 }); checks.push('wide/narrow and actual Chrome restart retain both preferences');
  assert.deepEqual(writes, []); assert.deepEqual(errors, []); await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, installed: true, version: plugin.version, project, projectId, worktreePath: path, checks, errors, writes, ownProfileOnly: true }, null, 2));
  console.log('PASS installed pinned projects/worktrees: actual Chrome actions/reload/restart/wide/narrow, no server or Git writes.');
} catch (error) {
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: false, installed: true, error: error.message, errors, writes, checks }, null, 2));
  for (const page of context?.pages() ?? []) await page.screenshot({ path: join(output, 'failure.png'), timeout: 5000 }).catch(() => {}); throw error;
} finally { await context?.close(); }
