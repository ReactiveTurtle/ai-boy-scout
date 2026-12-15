import assert from 'node:assert/strict';
import { writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchChrome } from '../ProjectContentSmoke/chrome.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.PLAYWRIGHT_MODULE) throw new Error('Use invoke-verify.ps1 and PLAYWRIGHT_MODULE.');
const [base, projectId, output, directory] = process.argv.slice(2);
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
const result = { directory, checks: [], layouts: [], errors: [], writes: [], confirmations: [] };
let owned, page, accept = false;
try {
  owned = await launchChrome(chromium, output);
  const browser = owned.browser;
  const context = await browser.newContext({ viewport: null });
  page = await context.newPage(); page.setDefaultTimeout(30000);
  page.on('pageerror', error => result.errors.push(error.message));
  page.on('request', request => {
    const url = new URL(request.url());
    if (url.pathname.startsWith('/api/') && request.method() === 'POST') result.writes.push({ path: url.pathname, body: request.postDataJSON() });
  });
  page.on('dialog', async dialog => { result.confirmations.push(dialog.message()); if (accept) await dialog.accept(); else await dialog.dismiss(); });
  const catalog = page.locator('tg-worktree-catalog');
  const row = catalog.locator('.worktree-card').filter({ has: page.locator('tg-worktree-remove') }).filter({ hasText: 'feature/recovery-browser' });
  const widget = row.locator('tg-worktree-remove');
  const modal = widget.getByRole('dialog', { name: 'Удаление worktree', exact: true });
  async function open() {
    await widget.locator('.removal-trigger').click(); await modal.waitFor();
    await modal.getByText(directory, { exact: true }).waitFor();
  }
  async function shot(name) {
    const layout = await modal.evaluate(dialog => {
      const rect = dialog.getBoundingClientRect();
      return { width: innerWidth, height: innerHeight, rootSize: getComputedStyle(document.documentElement).fontSize,
        inside: rect.left >= 0 && rect.right <= innerWidth + 1 && rect.top >= 0 && rect.bottom <= innerHeight + 1,
        overflow: dialog.scrollWidth > dialog.clientWidth + 2 || document.documentElement.scrollWidth > innerWidth + 1,
        controls: [...dialog.querySelectorAll('button')].filter(node => node.getClientRects().length).map(node => ({ text: node.textContent.trim(), size: parseFloat(getComputedStyle(node).fontSize), clipped: node.scrollWidth > node.clientWidth + 2 })) };
    });
    assert(layout.inside && !layout.overflow && layout.controls.every(control => control.size >= 14 && !control.clipped), JSON.stringify(layout));
    result.layouts.push({ name, ...layout }); await page.screenshot({ path: join(output, name + '.png'), fullPage: true, timeout: 10000 });
  }
  await page.goto(`${base}/projects/${projectId}`);
  await open(); await modal.getByRole('button', { name: 'Проверить прежнее удаление', exact: true }).waitFor();
  await shot('nested-recovery-unknown-wide');
  await modal.getByRole('button', { name: 'Проверить прежнее удаление', exact: true }).click();
  const next = modal.getByRole('button', { name: 'Архивировать остатки и продолжить', exact: true });
  await next.waitFor(); assert(await next.isEnabled());
  await modal.getByText(/Ранее удалённые файлы в новый архив не попадут/).waitFor();
  await shot('nested-recovery-decision-wide');
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 940 } });
  await page.waitForFunction(() => innerWidth < 650); await shot('nested-recovery-decision-narrow');
  await page.evaluate(() => document.documentElement.style.fontSize = '125%'); await shot('nested-recovery-decision-narrow-125');
  await page.evaluate(() => document.documentElement.style.fontSize = '');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  await page.waitForFunction(() => innerWidth >= 650);
  const before = result.writes.length; await next.click();
  assert.equal(result.writes.length, before, 'Dismissed confirmation must not answer AInbox');
  assert(result.confirmations.at(-1).includes(directory));
  await modal.getByRole('button', { name: 'Отложить', exact: true }).click();
  await modal.getByText('Продолжение отложено.', { exact: true }).waitFor();
  await page.reload(); await open();
  await modal.getByRole('button', { name: 'Проверить заново', exact: true }).click();
  await next.waitFor(); accept = true; await next.click(); accept = false;
  await page.keyboard.press('Escape');
  const panel = catalog.locator('tg-worktree-removal-queue');
  await panel.getByRole('button', { name: 'Очередь удаления', exact: true }).click();
  const queue = panel.getByRole('dialog', { name: 'Очередь удаления worktree', exact: true });
  const jobs = queue.locator('.queue-item').filter({ hasText: directory });
  await jobs.getByText('Удалено', { exact: true }).waitFor();
  await jobs.getByText('Создано связанное продолжение', { exact: true }).waitFor();
  await jobs.getByText('Удалено', { exact: true }).scrollIntoViewIfNeeded();
  await page.screenshot({ path: resolve(output, 'nested-recovery-completed.png'), fullPage: true, timeout: 10000 });
  assert(!result.writes.some(write => write.path.endsWith('/acknowledge') || write.path.endsWith('/remove')));
  assert.deepEqual(result.errors, []);
  result.checks.push('nested registered worktree without .git: source dialog check → addressed choice → dismissed confirmation → defer/reload/recheck → linked archived removal');
  await writeFile(join(output, 'nested-recovery-browser-result.json'), JSON.stringify({ passed: true, ...result }, null, 2));
  console.log('PASS visible Chrome nested recovery: ' + output);
} catch (error) {
  await writeFile(join(output, 'nested-recovery-browser-failure.json'), JSON.stringify({ error: error.stack, ...result }, null, 2));
  if (page) { try { await page.screenshot({ path: join(output, 'nested-recovery-failure.png'), fullPage: true, timeout: 10000 }); } catch { } }
  throw error;
} finally { if (owned) await owned.close(); }
