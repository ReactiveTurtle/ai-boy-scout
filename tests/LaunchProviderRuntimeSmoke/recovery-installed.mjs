import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1. This script permits only GET/HEAD.');
const out = resolve(process.argv[2]); await mkdir(out, { recursive: false });
const base = 'http://127.0.0.1:5207', projectId = '37db93da-0111-4b8f-ba22-db7b003d91bb';
const directory = 'C:\\projects\\service-management\\.worktrees\\34756';
const get = async path => { const response = await fetch(base + path, { signal: AbortSignal.timeout(20000) }); assert(response.ok); return response.json(); };
const plugins = (await get('/api/plugins')).plugins;
assert.equal(plugins.find(plugin => plugin.id === 'application-launch')?.version, '1.3.5');
assert.equal(plugins.find(plugin => plugin.id === 'service-management-launch')?.version, '1.0.7.2');
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? join(process.env.LOCALAPPDATA, 'npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null });
const page = await context.newPage(), writes = [], errors = [], screenshots = [];
try {
  await context.route('**/*', route => {
    const request = route.request();
    if (!['GET', 'HEAD', 'OPTIONS'].includes(request.method())) { writes.push({ method: request.method(), url: request.url() }); return route.abort('blockedbyclient'); }
    return route.continue();
  });
  page.on('pageerror', error => errors.push(error.message));
  await page.goto(`${base}/projects/${projectId}`, { waitUntil: 'domcontentloaded', timeout: 60000 });
  const catalog = page.locator('tg-worktree-catalog');
  await catalog.getByRole('searchbox', { name: 'Поиск worktree' }).fill('34756');
  const row = catalog.locator(`.worktree-card[data-tree=${JSON.stringify(directory)}]`);
  const summary = row.locator('tg-application-launch-summary');
  const open = summary.locator('.indicator-group'); await open.waitFor({ timeout: 60000 });
  await open.scrollIntoViewIfNeeded(); await open.press('Enter');
  const panel = summary.locator('.launch-popover'); await panel.waitFor();
  await panel.getByRole('button', { name: 'Сверить старый запуск', exact: true }).waitFor({ timeout: 30000 });
  const before = await summary.evaluate(node => ({ ids: node.recovery.entries.map(entry => entry.operationId), services: node.state.services.map(service => ({ name: service.name, state: service.state })) }));
  assert.equal(await summary.evaluate(node => node.recovery.error), '', 'An untouched original attempt must not produce a client recovery error.');
  assert(before.ids.includes('591eb65a-68bf-4dec-a8d1-3a88af00d58c'));
  assert.equal(before.services.find(service => service.name === 'nginx')?.state, 'Unknown');
  const buttonSize = await panel.getByRole('button', { name: 'Сверить старый запуск', exact: true }).evaluate(node => parseFloat(getComputedStyle(node).fontSize));
  assert(buttonSize >= 14);
  const firstBounds = await panel.boundingBox();
  await writeFile(join(out, 'initial-placement.json'), JSON.stringify({ firstBounds, window: await page.evaluate(() => ({ width: innerWidth, height: innerHeight })) }));
  await page.screenshot({ path: join(out, 'placement-before-settle.png') });
  // Recovery content arrives after popover open; Floating UI repositions on its ResizeObserver.
  // Wait for that real placement rather than asserting against the preceding loading layout.
  await page.waitForFunction(node => {
    const b = node.getBoundingClientRect();
    return b.x >= 0 && b.y >= 0 && b.right <= innerWidth + 1 && b.bottom <= innerHeight + 1;
  }, await panel.elementHandle(), { timeout: 5000 });
  const bounds = await panel.boundingBox(), window = await page.evaluate(() => ({ width: innerWidth, height: innerHeight }));
  assert(bounds.x >= 0 && bounds.y >= 0 && bounds.x + bounds.width <= window.width + 1 && bounds.y + bounds.height <= window.height + 1);
  const shot = join(out, 'installed-recovery-before-check.png'); await page.screenshot({ path: shot }); screenshots.push(shot);
  await page.keyboard.press('Escape'); await panel.waitFor({ state: 'hidden' });
  assert(await open.evaluate(node => node.getRootNode().activeElement === node));
  const finalShot = join(out, 'installed-recovery-list.png'); await page.screenshot({ path: finalShot }); screenshots.push(finalShot);
  assert.deepEqual(writes, []); assert.deepEqual(errors, []);
  await writeFile(join(out, 'result.json'), JSON.stringify({ passed: true, installedGenericVersion: '1.3.5', legacyOwnerVersion: '1.0.7.2',
    visibleChrome: true, viewportNull: true, actualOriginalAttemptOffered: true, noCheckOrReplySent: true, keyboardOpenEscapeFocus: true,
    realClaimsUnchanged: true, buttonSize, before, writes, errors, screenshots }, null, 2));
  console.log('PASS installed recovery entry point / original Unknown / maximized Chrome / GET only: ' + out);
} catch (error) {
  try { const file = join(out, 'failure-screen.png'); await page.screenshot({ path: file }); screenshots.push(file); } catch { /* Preserve original failure. */ }
  await writeFile(join(out, 'failure.json'), JSON.stringify({ error: error.stack, writes, errors, screenshots })); throw error;
} finally { await browser.close(); }
