import assert from 'node:assert/strict';
import { writeFile } from 'node:fs/promises';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
import { queuePresentation } from './queue-presentation.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [base, projectId, output, expiredId, legacyId, protectedId] = process.argv.slice(2);
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(45000);
const errors = [], writes = [], geometry = [], confirmations = [];
let accept = false;
let releasePending, pendingFinished = Promise.resolve();
page.on('pageerror', error => errors.push(error.message));
page.on('request', request => { if (request.method() === 'POST') writes.push({ path: new URL(request.url()).pathname, body: request.postDataJSON() }); });
page.on('dialog', async dialog => { confirmations.push(dialog.message()); if (accept) await dialog.accept(); else await dialog.dismiss(); });
const panel = page.locator('tg-worktree-removal-queue'), dialog = panel.getByRole('dialog', { name: 'Очередь удаления worktree', exact: true });
const job = id => dialog.locator(`.queue-item[data-request-id="${id}"]`);
async function open() { if (!await dialog.isVisible()) await panel.getByRole('button', { name: 'Очередь удаления', exact: true }).click(); }
async function shot(name, target) {
  await target.scrollIntoViewIfNeeded();
  const value = await dialog.evaluate(element => {
    const rect = element.getBoundingClientRect();
    return { width: innerWidth, inside: rect.left >= 0 && rect.right <= innerWidth + 1 && rect.top >= 0 && rect.bottom <= innerHeight + 1, overflow: document.documentElement.scrollWidth > innerWidth + 1 };
  });
  const controls = await target.locator('button').evaluateAll(nodes => nodes.filter(node => node.getClientRects().length).map(node => ({ text: node.textContent.trim(), size: getComputedStyle(node).fontSize, clipped: node.scrollWidth > node.clientWidth + 2 })));
  assert(value.inside && !value.overflow && controls.every(control => parseFloat(control.size) >= 14 && !control.clipped), JSON.stringify({ value, controls }));
  const presentation = await queuePresentation(target);
  geometry.push({ name, ...value, controls, presentation }); await page.screenshot({ path: resolve(output, name + '.png'), fullPage: true });
}
try {
  let releaseQueue, queueSeen, queueDone;
  const queueReady = new Promise(resolve => { queueSeen = resolve; }), queueFinished = new Promise(resolve => { queueDone = resolve; });
  await page.route(`**/projects/${projectId}/removal-queue`, async route => { const response = await route.fetch(); queueSeen(); await new Promise(resolve => { releaseQueue = resolve; }); await route.fulfill({ response }); queueDone(); });
  await page.goto(`${base}/projects/${projectId}`); await queueReady;
  await page.locator('.worktree-card').first().waitFor();
  assert(await page.getByRole('searchbox', { name: 'Поиск worktree', exact: true }).isEnabled(), 'Catalog search blocked by unrelated queue loading');
  await panel.getByRole('status', { name: 'Загрузка очереди удаления', exact: true }).waitFor();
  await page.screenshot({ path: resolve(output, 'retention-partial-loading.png'), fullPage: true });
  releaseQueue(); await queueFinished; await page.unroute(`**/projects/${projectId}/removal-queue`); await open();
  await job(expiredId).getByText('ZIP удалён', { exact: true }).waitFor(); await shot('retention-expired', job(expiredId));
  await job(protectedId).getByText('Сохраняется', { exact: true }).waitFor(); await shot('retention-protected', job(protectedId));
  await job(legacyId).getByRole('button', { name: 'Разрешить очистку выбранного ZIP', exact: true }).waitFor();
  assert.equal(await dialog.locator(`.queue-item[data-request-id="${legacyId}"]`).count(), 1, 'Archive needing attention duplicated in terminal history');
  await shot('retention-decision-wide', job(legacyId));
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } }); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 940 } });
  await page.waitForFunction(() => innerWidth < 650); await shot('retention-decision-narrow', job(legacyId));
  await page.evaluate(() => document.documentElement.style.fontSize = '125%'); await shot('retention-decision-narrow-125', job(legacyId));
  await page.evaluate(() => document.documentElement.style.fontSize = ''); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } }); await page.waitForFunction(() => innerWidth > 650);

  // Delay the reply response while allowing the server-owned choice to persist.
  // The user can close this local dialog and navigate; late success is not applied to another page.
  let release, seen, done; const ready = new Promise(resolve => { seen = resolve; }), finished = new Promise(resolve => { done = resolve; });
  pendingFinished = finished;
  await page.route('**/cleanup/decision', async route => { const response = await route.fetch(); seen(); await new Promise(resolve => { release = resolve; }); await route.fulfill({ response }); done(); });
  await job(legacyId).getByRole('button', { name: 'Отложить очистку', exact: true }).click(); await ready;
  releasePending = release;
  assert(await panel.evaluate(element => element.busy === true), 'Delayed response must protect repeat mutation');
  assert(await dialog.getByRole('button', { name: 'Закрыть', exact: true }).isEnabled(), 'Independent close action blocked by archive reply');
  await dialog.getByRole('button', { name: 'Закрыть', exact: true }).click();
  await page.getByRole('navigation', { name: 'Хлебные крошки', exact: true }).getByRole('link', { name: 'Проекты', exact: true }).click(); await page.waitForURL(url => url.pathname === '/' || url.pathname === '/projects');
  release(); await finished; await page.unroute('**/cleanup/decision');
  await page.goto(`${base}/projects/${projectId}`); await open();
  await job(legacyId).getByText('Очистка отложена', { exact: true }).waitFor();
  accept = true; await job(legacyId).getByRole('button', { name: 'Возобновить автоочистку ZIP', exact: true }).click(); accept = false;
  const confirm = job(legacyId).getByRole('button', { name: 'Разрешить очистку выбранного ZIP', exact: true }); await confirm.waitFor();
  const before = writes.length; await confirm.click(); assert.equal(writes.length, before, 'Canceled legacy cleanup confirmation sent consent');
  assert(confirmations.at(-1).includes('выбранного') && confirmations.at(-1).includes('.zip'));
  accept = true; await confirm.click(); accept = false;
  await job(legacyId).getByText('ZIP удалён', { exact: true }).waitFor(); await shot('retention-completed-final', job(legacyId));
  assert.equal(await job(legacyId).getByText(/архивы доступны в подробностях/).count(), 0, 'Expired ZIP must not be presented as still available');
  await job(legacyId).getByText('Сведения об удалённом ZIP', { exact: true }).waitFor();
  assert.deepEqual(errors, []);
  await writeFile(resolve(output, 'retention-browser-result.json'), JSON.stringify({ passed: true, errors, writes, confirmations, geometry, navigationDuringDelayedReply: true }, null, 2));
  console.log('PASS visible Chrome archive retention: expired/protected/legacy decision, defer/navigation during delayed response, resume/confirmation/deleted, wide/narrow/125%. ' + output);
} catch (error) {
  await page.screenshot({ path: resolve(output, 'retention-browser-failure.png'), fullPage: true });
  await writeFile(resolve(output, 'retention-browser-failure.json'), JSON.stringify({ error: error.message, errors, writes, confirmations, geometry }, null, 2)); throw error;
} finally { releasePending?.(); await pendingFinished; await browser.close(); }
