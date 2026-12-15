import assert from 'node:assert/strict';
import { writeFile } from 'node:fs/promises';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [base, projectId, output, first, canceled, third, ignored] = process.argv.slice(2);
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null });
const page = await context.newPage(); page.setDefaultTimeout(30000);
const errors = [], dialogs = [], checks = [];
const removalBodies = [];
page.on('request', request => { if (request.method() === 'POST' && new URL(request.url()).pathname.endsWith('/removal-queue')) removalBodies.push(request.postDataJSON()); });
let expectedConfirm = false, delayed = true, failQueue = false, failAdmission = false, releaseRead;
const readGate = new Promise(resolve => releaseRead = resolve);
page.on('pageerror', error => errors.push(error.message));
page.on('dialog', async dialog => { dialogs.push(dialog.message()); if (expectedConfirm && dialog.type() === 'confirm' && dialog.message().startsWith('Поставить удаление worktree в очередь?')) { expectedConfirm = false; await dialog.accept(); } else await dialog.dismiss(); });
await page.route('**/removal-queue', async route => {
  if (route.request().method() !== 'GET') return failAdmission ? route.fulfill({ status: 400, body: '' }) : route.continue();
  if (delayed) await readGate;
  if (failQueue) return route.fulfill({ status: 503, json: { error: 'Fixture: очередь временно недоступна' } });
  return route.continue();
});
const panel = page.locator('tg-worktree-removal-queue');
const catalog = `${base}/projects/${projectId}`;
const row = path => page.locator('.worktree-card').filter({ has: page.locator('.worktree-path').filter({ hasText: path }) }).first();
const queueDialog = panel.getByRole('dialog', { name: 'Очередь удаления worktree', exact: true });
async function enqueue(path, includeIgnored = false) {
  const card = row(path); await card.locator('.row-menu-trigger').click();
  const checkbox = card.locator('tg-worktree-remove').getByRole('checkbox', { name: 'Включая игнорируемые файлы', exact: true });
  assert.equal(await checkbox.isChecked(), false);
  if (includeIgnored) { await checkbox.check(); await removalGeometry(card, 'ignored-option-wide'); }
  const button = card.locator('tg-worktree-remove').getByRole('button', { name: 'В очередь удаления', exact: true });
  await button.waitFor(); expectedConfirm = true;
  const admitted = page.waitForResponse(response => response.request().method() === 'POST' && new URL(response.url()).pathname.endsWith('/removal-queue'));
  await button.click(); assert.equal(expectedConfirm, false); const response = await admitted;
  assert.equal(response.ok(), true); assert.equal(response.request().postDataJSON().includeIgnored ?? false, includeIgnored);
  if (includeIgnored) { assert(dialogs.at(-1).includes('БЕЗВОЗВРАТНО')); assert(dialogs.at(-1).includes('БЕЗ АРХИВА')); assert(dialogs.at(-1).includes(path)); }
  // The row is retained and now exposes its server-owned queued/running state.
  await page.waitForFunction(path => [...document.querySelectorAll('.worktree-card')].some(card => card.querySelector('.worktree-path')?.textContent === path && /В очереди удаления|Удаление worktree/.test(card.textContent)), path);
}
async function removalGeometry(card, name) {
  await page.waitForFunction(() => {
    const panels = [...document.querySelectorAll('.row-menu:popover-open')];
    return panels.length > 0 && panels.every(panel => { const rect = panel.getBoundingClientRect(); return rect.left >= 0 && rect.right <= innerWidth + 1 && rect.top >= 0 && rect.bottom <= innerHeight + 1; });
  });
  const result = await card.locator('tg-worktree-remove').evaluate(element => {
    const label = element.shadowRoot.querySelector('.removal-option'), rect = label.getBoundingClientRect();
    const menu = element.closest('.row-menu').getBoundingClientRect();
    const action = element.shadowRoot.querySelector('button.danger').getBoundingClientRect();
    return { inside: rect.left >= 0 && rect.right <= innerWidth + 1, clipped: label.scrollWidth > label.clientWidth + 2,
      menuInside: menu.left >= 0 && menu.right <= innerWidth + 1 && menu.top >= 0 && menu.bottom <= innerHeight + 1,
      actionInside: action.left >= 0 && action.right <= innerWidth + 1 && action.top >= 0 && action.bottom <= innerHeight + 1,
      font: parseFloat(getComputedStyle(label).fontSize), inputFont: parseFloat(getComputedStyle(label.querySelector('input')).fontSize),
      overflow: document.documentElement.scrollWidth > innerWidth + 1 };
  });
  assert(result.inside && result.menuInside && result.actionInside && !result.clipped && !result.overflow); assert(result.font >= 14 && result.inputFont >= 16);
  checks.push({ name, ...result }); await page.screenshot({ path: resolve(output, name + '.png'), fullPage: true });
}
async function openQueue() { await panel.getByRole('button', { name: /^Очередь удаления/ }).click(); await queueDialog.waitFor(); }
function job(path) { return queueDialog.locator('.queue-item').filter({ hasText: path }); }
async function geometry(name) {
  const result = await panel.evaluate(element => {
    const root = element.shadowRoot, dialog = root.querySelector('dialog'), rect = dialog.getBoundingClientRect();
    return { width: innerWidth, overflow: document.documentElement.scrollWidth > innerWidth + 1,
      dialogInside: rect.left >= 0 && rect.right <= innerWidth + 1 && rect.top >= 0 && rect.bottom <= innerHeight + 1,
      controls: [...root.querySelectorAll('button')].filter(node => node.getClientRects().length).map(node => ({ text: node.textContent, font: parseFloat(getComputedStyle(node).fontSize), clipped: node.scrollWidth > node.clientWidth + 2 })) };
  });
  assert.equal(result.overflow, false); assert(result.dialogInside);
  assert(result.controls.every(control => control.font >= 14 && !control.clipped));
  checks.push({ name, ...result }); await page.screenshot({ path: resolve(output, name + '.png'), fullPage: true });
}
try {
  await page.goto(catalog);
  await panel.getByRole('status', { name: 'Загрузка очереди удаления', exact: true }).first().waitFor();
  assert.equal(await panel.getByText('Очередь пуста', { exact: true }).count(), 0);
  await row(first).locator('.row-menu-trigger').click();
  assert.equal(await row(first).locator('tg-worktree-remove').getByRole('button', { name: 'В очередь удаления', exact: true }).isDisabled(), true);
  await page.keyboard.press('Escape');
  delayed = false; releaseRead();
  await page.waitForFunction(() => document.querySelector('tg-worktree-removal-queue')?.shadowRoot?.querySelector('.queue-summary')?.getAttribute('aria-busy') === 'false');
  // Reproduce an old server rejecting an unknown JSON field before its endpoint
  // filter: a bare 400 must become actionable text, not a blank technical badge.
  const beforeBadRequest = await (await page.request.get(`${base}/api/plugins/git-worktrees/projects/${projectId}/removal-queue`)).json();
  const rejectedCard = row(canceled); await rejectedCard.locator('.row-menu-trigger').click();
  const rejectedWidget = rejectedCard.locator('tg-worktree-remove');
  await rejectedWidget.getByRole('checkbox', { name: 'Включая игнорируемые файлы', exact: true }).check();
  await rejectedWidget.getByRole('note').filter({ hasText: 'Безвозвратно, без архива' }).waitFor();
  failAdmission = true; expectedConfirm = true;
  await rejectedWidget.getByRole('button', { name: 'В очередь удаления', exact: true }).click();
  await rejectedWidget.getByRole('alert').filter({ hasText: 'интерфейс и сервер TodoGraph обновлены вместе' }).waitFor();
  await rejectedWidget.getByText('Не удалось подтвердить постановку в очередь', { exact: true }).waitFor();
  assert.deepEqual(await (await page.request.get(`${base}/api/plugins/git-worktrees/projects/${projectId}/removal-queue`)).json(), beforeBadRequest);
  await removalGeometry(rejectedCard, 'admission-error-wide');
  failAdmission = false;
  await rejectedWidget.getByRole('checkbox', { name: 'Включая игнорируемые файлы', exact: true }).uncheck();
  await page.keyboard.press('Escape');
  await enqueue(first);
  // The option alone is not permission: dismissing confirm sends no POST and resets consent.
  await row(ignored).locator('.row-menu-trigger').click();
  const ignoredOption = row(ignored).locator('tg-worktree-remove').getByRole('checkbox', { name: 'Включая игнорируемые файлы', exact: true });
  assert.equal(await ignoredOption.isChecked(), false); await ignoredOption.check();
  const beforeCancel = removalBodies.length;
  await row(ignored).locator('tg-worktree-remove').getByRole('button', { name: 'В очередь удаления', exact: true }).click();
  assert.equal(removalBodies.length, beforeCancel); assert.equal(await ignoredOption.isChecked(), false);
  await page.keyboard.press('Escape');
  await enqueue(canceled);
  await openQueue();
  await job(first).getByRole('status', { name: 'Удаление worktree', exact: true }).waitFor();
  assert.equal(await job(first).getByRole('button', { name: 'Убрать из очереди' }).count(), 0);
  await job(canceled).getByRole('button', { name: 'Убрать из очереди', exact: true }).click();
  await job(canceled).getByText('Убрано из очереди', { exact: true }).waitFor();
  await geometry('queue-wide');
  await queueDialog.getByRole('button', { name: 'Закрыть', exact: true }).click();
  await enqueue(third);
  await enqueue(ignored, true);
  await page.reload(); await openQueue();
  await job(ignored).getByText('Включая игнорируемые файлы — без архива', { exact: true }).waitFor();
  await job(third).getByRole('button', { name: 'Убрать из очереди', exact: true }).waitFor();
  await job(canceled).getByText('Убрано из очереди', { exact: true }).waitFor();
  await queueDialog.getByRole('button', { name: 'Закрыть', exact: true }).click();
  await page.locator('a[href="/"]').first().click();
  await page.waitForURL(url => url.pathname === '/');
  await page.goBack(); await page.waitForURL(catalog); await openQueue();
  await job(third).getByRole('button', { name: 'Убрать из очереди', exact: true }).waitFor();
  await queueDialog.getByRole('button', { name: 'Закрыть', exact: true }).click();

  failQueue = true; await page.reload();
  await panel.getByText('Нет данных', { exact: true }).waitFor();
  await openQueue();
  await queueDialog.getByRole('alert').filter({ hasText: 'Не удалось обновить очередь' }).waitFor();
  await geometry('queue-read-error');
  await queueDialog.getByRole('button', { name: 'Закрыть', exact: true }).click();
  await row(third).locator('.row-menu-trigger').click();
  assert.equal(await row(third).locator('tg-worktree-remove').getByRole('button', { name: 'В очередь удаления', exact: true }).isDisabled(), true);
  await page.keyboard.press('Escape');
  failQueue = false; await openQueue(); await queueDialog.getByRole('button', { name: 'Повторить', exact: true }).click();
  await job(third).getByRole('button', { name: 'Убрать из очереди', exact: true }).waitFor();
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } });
  await page.waitForFunction(() => innerWidth <= 650); await geometry('queue-narrow');
  for (const [name, scale] of [['ignored-option-narrow', '100%'], ['ignored-option-narrow-125', '125%']]) {
    await page.evaluate(scale => document.documentElement.style.fontSize = scale, scale);
    await queueDialog.getByRole('button', { name: 'Закрыть', exact: true }).click();
    await row(canceled).locator('.row-menu-trigger').click();
    const option = row(canceled).locator('tg-worktree-remove').getByRole('checkbox', { name: 'Включая игнорируемые файлы', exact: true });
    await option.check(); await removalGeometry(row(canceled), name); await option.uncheck();
    await page.keyboard.press('Escape'); await openQueue();
  }
  await geometry('queue-narrow-125');
  // Allow only the fixture's already-confirmed first/third intents to execute.
  await page.request.post(base + '/fixture/release');
  await job(first).getByText('Удалено', { exact: true }).waitFor();
  await job(third).getByText('Удалено', { exact: true }).waitFor();
  await job(ignored).getByText('Удалено', { exact: true }).waitFor();
  await queueDialog.getByRole('button', { name: 'Закрыть', exact: true }).click();
  await row(canceled).waitFor();
  await row(first).waitFor({ state: 'detached' }); await row(third).waitFor({ state: 'detached' }); await row(ignored).waitFor({ state: 'detached' });
  assert.equal(dialogs.length, 6); assert.equal(removalBodies.filter(body => body.includeIgnored === true).length, 2); assert.deepEqual(errors, []);
  await writeFile(resolve(output, 'browser-result.json'), JSON.stringify({ passed: true, checks, errors, dialogs, removalBodies, loadingDelayAndError: true, cancellationPreservesWorktree: true, reloadAndRouterNavigation: true, nativeRemoval: 'owned isolated fixture only' }, null, 2));
  console.log('PASS visible Chrome: queue admission, cancel, FIFO, reload/router navigation, loading/error, wide/narrow/125%. ' + output);
} catch (error) { await page.screenshot({ path: resolve(output, 'failure.png'), fullPage: true }); throw error; }
finally { releaseRead(); await browser.close(); }
