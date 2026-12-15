import assert from 'node:assert/strict';
import { writeFile } from 'node:fs/promises';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
import { queuePresentation } from './queue-presentation.mjs';
import { inlinePresentation } from './inline-presentation.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [base, projectId, output, full, incomplete] = process.argv.slice(2);
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(45000);
const errors = [], writes = [], confirmations = [], geometry = [];
const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
const settleResize = () => page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
async function narrow() {
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 940 } });
  await page.waitForFunction(() => innerWidth < 650);
  await settleResize();
}
async function maximize() {
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  await page.waitForFunction(() => innerWidth >= 650); await settleResize();
}
let accept = false;
page.on('pageerror', error => errors.push(error.message));
page.on('dialog', async dialog => { confirmations.push(dialog.message()); if (accept) await dialog.accept(); else await dialog.dismiss(); });
await context.route('**/*', route => {
  const request = route.request(), url = new URL(request.url());
  if (url.origin !== new URL(base).origin) return route.abort();
  if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) writes.push({ path: url.pathname, body: request.postDataJSON() });
  return route.continue();
});
const exact = path => new RegExp('^' + path.replace(/[.*+?^${}()|[\]\\]/g, '\\$&') + '$');
const row = path => page.locator('.worktree-card').filter({ has: page.locator('.worktree-path').filter({ hasText: exact(path) }) }).first();
const panel = page.locator('tg-worktree-removal-queue'), dialog = panel.getByRole('dialog', { name: 'Очередь удаления worktree', exact: true });
const job = path => dialog.locator('.queue-item').filter({ hasText: path });
async function openRow(path) {
  const card = row(path); await card.locator('.row-menu-trigger').click();
  const widget = card.locator('tg-worktree-remove');
  await widget.getByRole('button', { name: 'Архивировать и удалить', exact: true }).waitFor();
  await page.waitForFunction(path => [...document.querySelectorAll('tg-worktree-remove')].some(node => node.context.tree?.path === path && node.queueItems !== null && !node.queueError), path);
  assert.equal(await widget.getByRole('checkbox').count(), 0);
  return widget;
}
async function enqueue(path) {
  const widget = await openRow(path); accept = true;
  await widget.getByRole('button', { name: 'Архивировать и удалить', exact: true }).click(); accept = false;
  assert(confirmations.at(-1).includes(path) && confirmations.at(-1).includes('AInbox'));
  await page.waitForFunction(path => [...document.querySelectorAll('tg-worktree-remove')].some(node => node.context.tree?.path === path && !node.busy && node.job), path);
  await page.keyboard.press('Escape');
}
async function fixture(path) {
  const response = await fetch(base + '/fixture/inbox/' + path, { method: 'POST' }); assert(response.ok);
}
async function openDecision(path) {
  await page.waitForFunction(path => [...document.querySelectorAll('tg-worktree-remove')].some(node => node.context.tree?.path === path && !node.busy && ['AwaitingDecision', 'AwaitingDelivery'].includes(node.job?.state)), path);
  const card = row(path);
  if (!await card.locator('.row-menu').evaluate(menu => menu.matches(':popover-open'))) await card.locator('.row-menu-trigger').click();
  const widget = card.locator('tg-worktree-remove');
  await widget.getByRole('region', { name: 'Решение об удалении worktree' }).waitFor(); return widget;
}
async function snapshot(name, target) {
  await settleResize();
  // The host intentionally closes popovers on window resize; reopen via the
  // actual trigger, as the installed source-menu scenarios do.
  const closedPath = await target.evaluate(element => element.closest('.row-menu') && !element.closest('.row-menu').matches(':popover-open') ? element.context.tree.path : null);
  if (closedPath) await row(closedPath).locator('.row-menu-trigger').click();
  await target.scrollIntoViewIfNeeded();
  const result = await target.evaluate(element => {
    const container = element.closest('dialog') ?? element.closest('.row-menu'), rect = container.getBoundingClientRect();
    const controls = [...(element.shadowRoot ?? element).querySelectorAll('button')].filter(node => node.getClientRects().length);
    return { width: innerWidth, inside: rect.left >= 0 && rect.right <= innerWidth + 1 && rect.top >= 0 && rect.bottom <= innerHeight + 1,
      overflow: document.documentElement.scrollWidth > innerWidth + 1,
      controls: controls.map(node => ({ text: node.textContent, size: getComputedStyle(node).fontSize, clipped: node.scrollWidth > node.clientWidth + 2 })) };
  });
  assert(result.inside && !result.overflow, JSON.stringify(result)); assert(result.controls.every(node => parseFloat(node.size) >= 14 && !node.clipped), JSON.stringify(result));
  const presentation = await target.evaluate(element => element.matches('.queue-item')) ? await queuePresentation(target) : null;
  const question = target.getByRole('region', { name: 'Решение об удалении worktree' });
  const inline = await question.count() ? await inlinePresentation(question) : null;
  geometry.push({ name, ...result, presentation, inline }); await page.screenshot({ path: resolve(output, name + '.png'), fullPage: true });
}
try {
  await page.goto(`${base}/projects/${projectId}`);
  let widget = await openRow(full);
  await widget.getByRole('note').filter({ hasText: 'Сначала архив' }).waitFor(); await snapshot('archive-action-wide', widget);
  await page.keyboard.press('Escape'); widget = await openRow(full);
  const before = writes.length; await widget.getByRole('button', { name: 'Архивировать и удалить', exact: true }).click(); assert.equal(writes.length, before, 'Canceled confirmation sent a removal');
  await page.keyboard.press('Escape');
  await enqueue(full); await panel.getByRole('button', { name: 'Очередь удаления', exact: true }).click();
  await job(full).getByText('Удалено', { exact: true }).waitFor();
  await job(full).getByText('Проверенный архив файлов и метаданных', { exact: true }).click();
  await job(full).locator('code').filter({ hasText: '.zip' }).waitFor(); await snapshot('archive-completed', job(full));
  await dialog.getByRole('button', { name: 'Закрыть', exact: true }).click();
  await fixture('hold/true'); await enqueue(incomplete);
  widget = await openDecision(incomplete);
  const question = widget.getByRole('region', { name: 'Решение об удалении worktree' });
  await question.getByText('Разрешить удаление без полного архива?', { exact: true }).waitFor();
  await question.getByText(/Не все данные удалось сохранить/).waitFor();
  await question.getByText(/Незаархивированные данные этой копии будут безвозвратно потеряны/).waitFor();
  for (const name of ['Удалить без полного архива', 'Повторить после исправления', 'Отложить']) {
    const button = question.getByRole('button', { name, exact: true }); assert(await button.isVisible()); assert(await button.isDisabled());
  }
  assert(await question.getByRole('button', { name: 'Отменить удаление', exact: true }).isEnabled());
  await question.getByText(/Варианты ответа станут доступны после подтверждения AInbox/).waitFor();
  await snapshot('archive-inline-publishing-wide', widget);
  await narrow(); await snapshot('archive-inline-publishing-narrow', widget);
  await page.evaluate(() => document.documentElement.style.fontSize = '125%'); await snapshot('archive-inline-publishing-narrow-125', widget);
  await page.evaluate(() => document.documentElement.style.fontSize = ''); await maximize();
  const beforeReload = writes.length;
  await page.reload(); widget = await openDecision(incomplete);
  await widget.getByText('Разрешить удаление без полного архива?', { exact: true }).waitFor();
  assert.equal(writes.length, beforeReload, 'Reload must not republish/answer the decision from the browser');
  await fixture('available/false'); await fixture('hold/false');
  await widget.getByRole('alert').filter({ hasText: 'AInbox unavailable' }).waitFor();
  assert(await widget.getByRole('button', { name: 'Удалить без полного архива', exact: true }).isDisabled());
  await snapshot('archive-inline-undelivered-wide', widget);
  await fixture('available/true');
  await widget.getByRole('button', { name: 'Проверить доставку', exact: true }).click();
  await widget.getByText(/Ответить можно здесь или в AInbox/).waitFor();
  assert(await widget.getByRole('button', { name: 'Удалить без полного архива', exact: true }).isEnabled());
  await snapshot('archive-inline-delivered-wide', widget);
  await page.keyboard.press('Escape'); await panel.getByRole('button', { name: 'Очередь удаления', exact: true }).click();
  await job(incomplete).getByRole('button', { name: 'Удалить без полного архива', exact: true }).waitFor();
  await job(incomplete).getByText('Неполный / неподтверждённый архив', { exact: true }).waitFor();
  const summary = job(incomplete).locator('.archive-warning > summary').first();
  await summary.focus(); await page.keyboard.press('Enter');
  assert(await summary.evaluate(element => element.parentElement.open), 'Archive warning details must open from the keyboard');
  assert.equal(await summary.evaluate(element => getComputedStyle(element).outlineStyle), 'solid', 'Keyboard focus must remain visible');
  assert(await job(incomplete).getByText(/Обращение AInbox №/).isVisible());
  await snapshot('archive-incomplete-wide', job(incomplete));
  const beforeLoss = writes.length; await job(incomplete).getByRole('button', { name: 'Удалить без полного архива', exact: true }).click();
  assert.equal(writes.length, beforeLoss, 'Dismissed loss confirmation sent a decision'); assert(confirmations.at(-1).includes('БЕЗ ПОЛНОГО АРХИВА'));
  await narrow(); await snapshot('archive-incomplete-narrow', job(incomplete));
  await page.evaluate(() => document.documentElement.style.fontSize = '125%'); await snapshot('archive-incomplete-narrow-125', job(incomplete));
  await page.evaluate(() => document.documentElement.style.fontSize = ''); await maximize();
  await dialog.getByRole('button', { name: 'Закрыть', exact: true }).click();
  widget = await openDecision(incomplete);
  accept = true; await widget.getByRole('button', { name: 'Удалить без полного архива', exact: true }).click(); accept = false;
  // Only the fixture's own available files are deleted; its held locked.txt survives.
  if (!await row(incomplete).locator('.row-menu').evaluate(menu => menu.matches(':popover-open'))) await row(incomplete).locator('.row-menu-trigger').click();
  await widget.getByText('Продолжить удаление копии?', { exact: true }).waitFor();
  await widget.getByText(/Оставшиеся файлы не трогались повторно/).waitFor();
  assert.equal(await widget.getByRole('button', { name: 'Удалить без полного архива', exact: true }).count(), 0, 'Partial/repair decision must not offer new loss consent');
  const cause = widget.locator('.decision-error p'); await cause.waitFor(); assert(await cause.isVisible(), 'First concrete failure must not be hidden in details');
  await widget.getByText(/Уже удалённые файлы автоматически не возвращаются/).waitFor();
  await snapshot('archive-inline-partial-wide', widget);
  await narrow(); await snapshot('archive-inline-partial-narrow', widget);
  await page.evaluate(() => document.documentElement.style.fontSize = '125%'); await snapshot('archive-inline-partial-narrow-125', widget);
  await page.evaluate(() => document.documentElement.style.fontSize = ''); await maximize();
  widget = await openDecision(incomplete);
  await widget.getByText(/Ответить можно здесь или в AInbox/).waitFor();
  await widget.getByRole('button', { name: 'Отложить', exact: true }).click();
  await widget.getByText('Операция отложена', { exact: true }).waitFor();
  assert(await row(incomplete).locator('.row-menu').evaluate(menu => menu.matches(':popover-open')), 'Local answer must not close the source menu before its result is visible');
  await page.keyboard.press('Escape'); await panel.getByRole('button', { name: 'Очередь удаления', exact: true }).click();
  await job(incomplete).getByText('Отложено', { exact: true }).waitFor();
  await page.reload(); await panel.getByRole('button', { name: 'Очередь удаления', exact: true }).click();
  await job(incomplete).getByRole('button', { name: 'Отменить удаление', exact: true }).click(); await job(incomplete).getByText('Продолжение отменено', { exact: true }).waitFor();
  await snapshot('archive-canceled-final', job(incomplete));
  const removals = writes.filter(write => write.path.endsWith('/removal-queue'));
  assert.equal(removals.length, 2); assert(removals.every(write => write.body.archiveUnavailable === true && !write.body.cleanupMissing && !write.body.includeIgnored));
  assert.deepEqual(errors, []); await writeFile(resolve(output, 'archive-browser-result.json'), JSON.stringify({ passed: true, errors, writes, confirmations, geometry }, null, 2));
  console.log('PASS visible Chrome archive removal: inline publishing/failure/restore/reload, local addressed loss-consent/partial/defer/cancel, full ZIP/removal, wide/narrow/125%. ' + output);
} catch (error) {
  await page.screenshot({ path: resolve(output, 'archive-browser-failure.png'), fullPage: true });
  await writeFile(resolve(output, 'archive-browser-failure.json'), JSON.stringify({ error: error.message, errors, writes, confirmations, geometry }, null, 2)); throw error;
} finally { await browser.close(); }
