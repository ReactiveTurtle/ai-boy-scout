import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [base, projectId, folder] = process.argv.slice(2), output = resolve(folder);
assert(output.includes(join('artifacts', 'gitlab-comments')), 'Deletion checks are fixture only'); await mkdir(output, { recursive: true });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(45000);
const widget = page.locator('tg-gitlab-comments'), panel = widget.getByRole('region', { name: 'Удаление комментариев', exact: true });
const note = id => widget.getByRole('article', { name: `Комментарий ${id}`, exact: true });
const menu = id => note(id).locator('details.note-menu');
const settled = () => page.waitForFunction(() => { const node = document.querySelector('tg-gitlab-comments'); return node?.worktree && !node.busy && !node.loading && !node.deletion.loading; });
const stats = async () => (await (await page.request.get(base + '/fixture/delete-stats')).json()).deleteRequests;
const mode = async value => assert((await page.request.post(base + '/fixture/delete-mode/' + value)).ok());
const errors = [], checks = []; page.on('pageerror', error => errors.push(error.message));
await page.addInitScript(() => document.addEventListener('plugintabstatus', event => globalThis.lastGitLabTabStatus = event.detail));
await context.route('**/*', route => new URL(route.request().url()).origin === new URL(base).origin ? route.continue() : route.abort());
let releaseAccount, releaseDelete; const delayedAccount = new Promise(resolve => releaseAccount = resolve), delayedDelete = new Promise(resolve => releaseDelete = resolve);
let heldAccount = false, heldDelete = false;
await context.route('**/account', async route => { if (!heldAccount) { heldAccount = true; await delayedAccount; } return route.continue(); });
async function openMenu(id) { await note(id).scrollIntoViewIfNeeded(); await menu(id).locator('summary').click(); }
async function remove(id, accept = true) {
  await openMenu(id);
  page.once('dialog', async dialog => { assert.equal(dialog.type(), 'confirm'); assert(dialog.message().includes('Это необратимо')); await (accept ? dialog.accept() : dialog.dismiss()); });
  await note(id).getByRole('button', { name: 'Удалить свой комментарий', exact: true }).click();
}
async function geometry(name, target = note(10)) {
  await target.scrollIntoViewIfNeeded();
  const result = await widget.evaluate(node => {
    const nodes = [...node.shadowRoot.querySelectorAll('*')].filter(el => el.getClientRects().length);
    return { overflow: document.documentElement.scrollWidth > innerWidth + 1,
      inputs: nodes.filter(el => el.matches('textarea,input,select')).map(el => getComputedStyle(el).fontSize),
      controls: nodes.filter(el => el.matches('button,summary')).map(el => getComputedStyle(el).fontSize),
      clipped: nodes.filter(el => el.matches('button,label,summary') && el.scrollWidth > el.clientWidth + 3).map(el => el.getAttribute('aria-label') ?? el.textContent.trim()) };
  });
  assert.equal(result.overflow, false); assert(result.inputs.every(size => parseFloat(size) >= 16)); assert(result.controls.every(size => parseFloat(size) >= 14)); assert.deepEqual(result.clipped, []);
  checks.push({ name, ...result }); await page.screenshot({ path: join(output, name + '.png') }); await target.screenshot({ path: join(output, name + '-detail.png') });
}
try {
  await page.goto(base); await panel.getByRole('status', { name: 'Проверка аккаунта GitLab', exact: true }).waitFor();
  assert.equal(await widget.locator('.note-menu').count(), 0, 'Own status guessed before account response');
  await page.screenshot({ path: join(output, 'delete-account-loading.png') }); releaseAccount(); await settled();
  await menu(8).waitFor(); assert.equal(await note(1001).locator('.note-menu').count(), 0, 'Foreign comment has delete UI');
  const avatarColor = id => note(id).locator('.note-avatar').evaluate(node => ({ background: getComputedStyle(node).backgroundColor, foreground: getComputedStyle(node).color }));
  const originalColor = await avatarColor(10);
  assert.deepEqual(await avatarColor(8), originalColor, 'Same author has inconsistent avatar colors');
  assert.notDeepEqual(await avatarColor(1001), originalColor, 'Fixture users1/2 received identical hash colors');
  const before = await stats(); await remove(8, false); await settled(); assert.equal(await stats(), before); assert.equal(await note(8).count(), 1, 'Cancel deleted note');
  // Historical views never expose a delete action, even for current account.
  await widget.getByRole('combobox', { name: 'Редакция MR 7', exact: true }).selectOption('1');
  await widget.getByText('Исторический снимок от', { exact: false }).waitFor();
  assert.equal(await note(1).locator('.note-menu').count(), 0, 'Historical note has delete action');
  await widget.getByRole('combobox', { name: 'Редакция MR 7', exact: true }).selectOption('');
  await openMenu(8); await menu(8).locator('summary').press('Escape'); assert.equal(await menu(8).getAttribute('open'), null, 'Escape did not close menu');
  await menu(8).locator('summary').press('Enter'); assert.notEqual(await menu(8).getAttribute('open'), null, 'Keyboard did not open menu');
  await geometry('delete-own-menu-wide', note(8)); await menu(8).locator('summary').press('Escape');
  await context.route('**/subscriptions/*/deletions', async route => {
    if (!heldDelete) { heldDelete = true; const response = await route.fetch(); await delayedDelete; return route.fulfill({ response }); }
    return route.continue();
  });
  await remove(8); await panel.getByRole('status', { name: 'Удаление комментария', exact: true }).waitFor();
  assert.equal(await widget.evaluate(node => node.busy), true); await page.screenshot({ path: join(output, 'delete-pending-wide.png') });
  releaseDelete(); await settled(); await note(8).waitFor({ state: 'detached' }); assert.equal(await stats(), before + 1);
  await widget.getByText('Комментарий удалён в GitLab.', { exact: false }).waitFor();
  await mode('Forbidden'); await remove(9); await settled(); await panel.getByRole('alert').filter({ hasText: 'HTTP 403' }).waitFor();
  assert.equal(await note(9).count(), 1); await geometry('delete-rejected-wide', panel);
  await mode('Unknown'); await remove(9); await settled();
  await panel.getByText('Исход удаления не подтверждён.', { exact: false }).waitFor();
  const unknownCount = await stats(); await widget.evaluate(node => sessionStorage.removeItem(node.deletion.key));
  await page.reload(); await settled(); assert.equal(await stats(), unknownCount, 'Reload repeated DELETE');
  assert.deepEqual(await avatarColor(10), originalColor, 'Avatar changed on reload');
  assert.equal(await widget.evaluate(node => node.deletion.pending), null, 'Local intent not cleared by test');
  assert.equal(await page.evaluate(() => globalThis.lastGitLabTabStatus.attention), true);
  await panel.getByRole('button', { name: 'Проверить исходное удаление', exact: true }).click(); await settled(); assert.equal(await stats(), unknownCount, 'Receipt check repeated DELETE');
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 920 } }); await page.waitForFunction(() => innerWidth < 650);
  await geometry('delete-unknown-narrow', panel);
  page.once('dialog', dialog => dialog.accept());
  await panel.getByRole('button', { name: 'Проверено в GitLab — закрыть ожидание удаления', exact: true }).click(); await settled();
  assert.equal(await stats(), unknownCount, 'Acknowledgement deleted anything'); await mode('Normal');
  await widget.getByRole('button', { name: 'Настроить подключение', exact: true }).click();
  await widget.getByRole('checkbox', { name: 'Разрешить удаление своих комментариев', exact: true }).uncheck();
  await widget.getByRole('button', { name: 'Сохранить и проверить', exact: true }).click(); await settled();
  assert.equal(await widget.locator('.note-menu').count(), 0, 'Disable left a legacy delete UI');
  await widget.getByRole('button', { name: 'Настроить подключение', exact: true }).click();
  await widget.getByRole('checkbox', { name: 'Разрешить удаление своих комментариев', exact: true }).check();
  await widget.getByRole('button', { name: 'Сохранить и проверить', exact: true }).click(); await settled();
  await openMenu(10); await geometry('delete-own-menu-narrow');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } }); await page.waitForFunction(() => innerWidth > 1000);
  await geometry('delete-final-wide');
  assert.deepEqual(errors, []);
  await writeFile(join(output, 'delete-browser-result.json'), JSON.stringify({ passed: true, checks, errors, ownOnly: true, historicalReadOnly: true, cancel: true,
    delete204: true, forbidden403: true, unknownNoReplay: true, noBrowserIntentRecovery: true, keyboard: true, disable: true }, null, 2));
  console.log('PASS visible maximized Chrome own note delete: menu/keyboard, cancel/204/403/Unknown/reload, wide/narrow. ' + output);
} catch (error) {
  await writeFile(join(output, 'delete-browser-failure.json'), JSON.stringify({ error: error.message, errors, state: await widget.evaluate(node => ({ error: node.deletion.error, busy: node.busy, loading: node.loading, account: node.deletion.account, pending: node.deletion.pending })).catch(() => null) }, null, 2));
  await page.screenshot({ path: join(output, 'delete-browser-failure.png') }); throw error;
} finally { releaseAccount(); releaseDelete(); await browser.close(); }
