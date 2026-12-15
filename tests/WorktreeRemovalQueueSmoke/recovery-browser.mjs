import assert from 'node:assert/strict';
import { writeFile } from 'node:fs/promises';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [base, projectId, output, directory] = process.argv.slice(2);
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(45000);
const errors = [], writes = [], confirmations = [], geometry = [];
let accept = false;
page.on('pageerror', error => errors.push(error.message));
page.on('request', request => { const url = new URL(request.url()); if (url.pathname.startsWith('/api/') && request.method() === 'POST') writes.push({ path: url.pathname, body: request.postDataJSON() }); });
page.on('dialog', async dialog => { confirmations.push(dialog.message()); if (accept) await dialog.accept(); else await dialog.dismiss(); });
const exact = value => new RegExp('^' + value.replace(/[.*+?^${}()|[\]\\]/g, '\\$&') + '$');
const row = page.locator('.worktree-card').filter({ has: page.locator('.worktree-path').filter({ hasText: exact(directory) }) }).first();
const widget = row.locator('tg-worktree-remove');
async function openSource() {
  // Scrolling/resizing closes native popovers in the host. Finish those events
  // before opening, then await the host's toggle/ResizeObserver positioning.
  const trigger = row.locator('.row-menu-trigger'); await trigger.scrollIntoViewIfNeeded();
  await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
  if (!await row.locator('.row-menu').evaluate(menu => menu.matches(':popover-open'))) await trigger.click();
  await page.waitForFunction(path => [...document.querySelectorAll('tg-worktree-remove')].some(element => {
    if (element.context.tree?.path !== path) return false;
    const menu = element.closest('.row-menu'), rect = menu.getBoundingClientRect();
    return menu.matches(':popover-open') && rect.width > 0 && rect.left >= 0 && rect.right <= innerWidth + 1 && rect.top >= 0 && rect.bottom <= innerHeight + 1;
  }), directory);
}
async function shot(name) {
  await openSource(); await widget.getByRole('button').first().waitFor();
  const result = await widget.evaluate(element => {
    const menu = element.closest('.row-menu'), rect = menu.getBoundingClientRect();
    const buttons = [...element.shadowRoot.querySelectorAll('button')].filter(node => node.getClientRects().length);
    return { width: innerWidth, rect: { left: rect.left, right: rect.right, top: rect.top, bottom: rect.bottom }, open: menu.matches(':popover-open'), inside: rect.left >= 0 && rect.right <= innerWidth + 1 && rect.top >= 0 && rect.bottom <= innerHeight + 1,
      overflow: document.documentElement.scrollWidth > innerWidth + 1, buttons: buttons.map(node => ({ text: node.textContent.trim(), size: getComputedStyle(node).fontSize, clipped: node.scrollWidth > node.clientWidth + 2 })) };
  });
  assert(result.inside && !result.overflow && result.buttons.length > 0 && result.buttons.every(button => parseFloat(button.size) >= 14 && !button.clipped), JSON.stringify(result));
  geometry.push({ name, ...result }); await page.screenshot({ path: resolve(output, name + '.png'), fullPage: true });
}
try {
  await page.goto(`${base}/projects/${projectId}`); await openSource();
  await widget.getByRole('button', { name: 'Проверить прежнее удаление', exact: true }).waitFor();
  assert.equal(await widget.getByRole('button', { name: 'Архивировать и удалить', exact: true }).count(), 0);
  assert.equal(await widget.getByText('Исход проверен вручную — закрыть ожидание', { exact: true }).count(), 0);
  await shot('recovery-unknown-wide');
  // The response is deliberately held to make the actual preloader observable.
  let release, seen, fulfilled; const ready = new Promise(resolve => { seen = resolve; }), finished = new Promise(resolve => { fulfilled = resolve; });
  await page.route('**/removal-queue/*/recovery', async route => {
    const response = await route.fetch(); seen(); await new Promise(resolve => { release = resolve; }); await route.fulfill({ response }); fulfilled();
  });
  await widget.getByRole('button', { name: 'Проверить прежнее удаление', exact: true }).click(); await ready;
  await widget.getByRole('status', { name: 'Обновление очереди удаления', exact: true }).waitFor();
  await page.screenshot({ path: resolve(output, 'recovery-checking.png'), fullPage: true }); release(); await finished;
  await page.unroute('**/removal-queue/*/recovery');
  await openSource();
  const continueButton = widget.getByRole('button', { name: 'Архивировать остатки и продолжить', exact: true });
  await continueButton.waitFor(); await widget.getByText(/Ранее удалённые файлы в новый архив не попадут/).waitFor();
  await shot('recovery-decision-wide');
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } }); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 940 } });
  await page.waitForFunction(() => innerWidth < 650); await shot('recovery-decision-narrow');
  await page.evaluate(() => document.documentElement.style.fontSize = '125%'); await shot('recovery-decision-narrow-125');
  await page.evaluate(() => document.documentElement.style.fontSize = ''); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  await page.waitForFunction(() => innerWidth > 650); await openSource(); await continueButton.waitFor();
  const before = writes.length; await continueButton.click(); assert.equal(writes.length, before, 'Dismissed recovery confirmation wrote a decision');
  assert(confirmations.at(-1).includes(directory) && confirmations.at(-1).includes('Ранее удалённые'));
  await widget.getByRole('button', { name: 'Отложить', exact: true }).click();
  await widget.getByText('Продолжение отложено.', { exact: true }).waitFor();
  assert(await row.locator('.row-menu').evaluate(menu => menu.matches(':popover-open')), 'Recovery decision must not close the original source menu');
  await page.reload(); await openSource(); await widget.getByRole('button', { name: 'Проверить заново', exact: true }).click();
  await openSource(); await continueButton.waitFor();
  accept = true; await continueButton.click(); accept = false;
  await page.keyboard.press('Escape');
  const panel = page.locator('tg-worktree-removal-queue'); await panel.getByRole('button', { name: 'Очередь удаления', exact: true }).click();
  const dialog = panel.getByRole('dialog', { name: 'Очередь удаления worktree', exact: true });
  const jobs = dialog.locator('.queue-item').filter({ hasText: directory });
  await jobs.getByText('Удалено', { exact: true }).waitFor(); await jobs.getByText('Создано связанное продолжение', { exact: true }).waitFor();
  await jobs.getByText('Создано связанное продолжение', { exact: true }).scrollIntoViewIfNeeded();
  await page.screenshot({ path: resolve(output, 'recovery-linked.png'), fullPage: true });
  await jobs.getByText('Удалено', { exact: true }).scrollIntoViewIfNeeded();
  await page.screenshot({ path: resolve(output, 'recovery-completed.png'), fullPage: true });
  assert(!writes.some(write => write.path.endsWith('/acknowledge') || write.path.endsWith('/remove')));
  assert.deepEqual(errors, []);
  await writeFile(resolve(output, 'recovery-browser-result.json'), JSON.stringify({ passed: true, errors, writes, confirmations, geometry }, null, 2));
  console.log('PASS integrated recovery visible Chrome: source check/addressed consent/defer/reload/linked ZIP completion, no manual acknowledge. ' + output);
} catch (error) {
  await page.screenshot({ path: resolve(output, 'recovery-browser-failure.png'), fullPage: true });
  await writeFile(resolve(output, 'recovery-browser-failure.json'), JSON.stringify({ error: error.message, errors, writes, confirmations, geometry }, null, 2)); throw error;
} finally { await browser.close(); }
