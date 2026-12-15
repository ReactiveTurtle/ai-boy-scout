import assert from 'node:assert/strict';
import { mkdir, writeFile, stat } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { queuePresentation } from './queue-presentation.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const base = (process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207').replace(/\/$/, ''), output = resolve('artifacts/worktree-removal-queue/installed-retention'); await mkdir(output, { recursive: true });
async function get(path) { const response = await fetch(base + path); assert(response.ok, `${path}: ${response.status}`); return response.json(); }
assert.equal((await get('/api/plugins')).plugins.find(plugin => plugin.id === 'git-worktrees')?.version, '1.7.1');
let selected;
for (const project of await get('/api/projects')) {
  const availability = await get(`/api/plugins/projects/${project.id}`); if (!availability.plugins.some(plugin => plugin.id === 'git-worktrees' && plugin.enabled)) continue;
  const queue = await get(`/api/plugins/git-worktrees/projects/${project.id}/removal-queue`);
  for (const job of queue.items.filter(job => ['Completed', 'Canceled', 'Acknowledged', 'Continued', 'Reconciled'].includes(job.state)).slice(-20).reverse()) {
    const file = job.archive?.archives.find(file => file.path && file.retention?.state === 'Scheduled' && new Date(file.keepUntil).getTime() > Date.now());
    if (file) { selected = { project, job, file }; break; }
  }
  if (selected) break;
}
assert(selected, 'No real unexpired scheduled archive in visible history. Do not fabricate user data for installed verification.');
const { project, job, file } = selected;
const before = await stat(file.path), errors = [], writes = [], geometry = [];
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] }), context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(30000);
page.on('pageerror', error => errors.push(error.message));
await context.route('**/*', route => {
  const request = route.request(), url = new URL(request.url());
  if (url.origin !== new URL(base).origin) return route.abort();
  if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) { writes.push({ path: url.pathname, method: request.method() }); return route.abort(); }
  return route.continue();
});
const panel = page.locator('tg-worktree-removal-queue'), dialog = panel.getByRole('dialog', { name: 'Очередь удаления worktree', exact: true });
const card = dialog.locator(`.queue-item[data-request-id="${job.requestId}"]`), archive = card.locator(`[data-archive-id="${file.id}"]`);
async function shot(name) {
  await archive.scrollIntoViewIfNeeded(); await archive.getByText('Автоочистка по сроку', { exact: true }).waitFor();
  const result = await dialog.evaluate(element => { const rect = element.getBoundingClientRect(); return { width: innerWidth, inside: rect.left >= 0 && rect.right <= innerWidth + 1 && rect.top >= 0 && rect.bottom <= innerHeight + 1, overflow: document.documentElement.scrollWidth > innerWidth + 1 }; });
  assert(result.inside && !result.overflow, JSON.stringify(result));
  const presentation = await queuePresentation(card);
  const warnings = dialog.locator('.queue-item:has(.archive-warning)');
  const warningPresentation = [];
  for (let i = 0; i < await warnings.count(); i++) warningPresentation.push(await queuePresentation(warnings.nth(i)));
  geometry.push({ name, ...result, presentation, warningPresentation }); await page.screenshot({ path: join(output, name + '.png'), fullPage: true });
}
try {
  await page.goto(`${base}/projects/${project.id}`); await panel.getByRole('button', { name: 'Очередь удаления', exact: true }).click();
  await shot('installed-retention-wide'); assert(await archive.getByText(/Хранить как минимум до/).isVisible());
  assert.equal(await archive.getByRole('button', { name: /Удалить|Разрешить очистку|Возобновить автоочистку/ }).count(), 0, 'Unexpired scheduled archive must not offer immediate delete');
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } }); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 940 } });
  await page.waitForFunction(() => innerWidth < 650); await shot('installed-retention-narrow');
  await page.evaluate(() => document.documentElement.style.fontSize = '125%'); await shot('installed-retention-narrow-125');
  await page.evaluate(() => document.documentElement.style.fontSize = ''); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } }); await page.waitForFunction(() => innerWidth > 650); await shot('installed-retention-final');
  const current = (await get(`/api/plugins/git-worktrees/projects/${project.id}/removal-queue`)).items.find(item => item.requestId === job.requestId).archive.archives.find(item => item.id === file.id);
  const after = await stat(file.path); assert.deepEqual(current, file); assert.equal(after.size, before.size); assert.equal(after.mtimeMs, before.mtimeMs); assert.equal(after.birthtimeMs, before.birthtimeMs); assert.deepEqual(writes, []); assert.deepEqual(errors, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, version: '1.7.1', projectId: project.id, requestId: job.requestId, archiveId: file.id, keepUntil: file.keepUntil, readOnly: true, archiveUnchanged: true, writes, errors, geometry }, null, 2));
  console.log('PASS installed archive retention: existing scheduled ZIP and pinned date, wide/narrow/125%, no immediate delete, writes0/archive unchanged. ' + output);
} finally { await browser.close(); }
