import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const installed = process.argv.includes('--installed');
const base = installed ? (process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207') : process.argv[2];
const output = installed ? resolve('artifacts/worktree-removal-queue/installed-settings') : resolve(process.argv[3]);
await mkdir(output, { recursive: true });
const api = '/api/plugins/git-worktrees/settings';
const before = await (await fetch(base + api)).json();
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(30000);
const errors = [], writes = [], checks = [];
page.on('pageerror', error => errors.push(error.message));
let release; const gate = new Promise(resolve => release = resolve);
let delayRead = !installed, failRead = false, failSave = false, failImport = false;
await context.route('**/*', async route => {
  const request = route.request(), url = new URL(request.url());
  if (url.origin !== new URL(base).origin) return route.abort();
  if (!['GET', 'HEAD', 'OPTIONS'].includes(request.method()) && url.pathname.startsWith('/api/')) {
    writes.push({ method: request.method(), path: url.pathname, body: request.postDataJSON() });
    if (installed) return route.abort();
    assert.equal(url.pathname, api); assert.equal(request.method(), 'PUT');
    if (failSave) return route.fulfill({ status: 503, json: { error: 'Не удалось сохранить настройку: проверочная ошибка сервера' } });
  }
  if (url.pathname === api && request.method() === 'GET') {
    if (failRead) { failRead = false; return route.fulfill({ status: 503, json: { error: 'Не удалось загрузить срок: проверочная ошибка сервера' } }); }
    if (delayRead) { delayRead = false; await gate; }
  }
  if (failImport && url.pathname === '/api/plugins/git-worktrees/assets/ui/main.js') { failImport = false; return route.abort(); }
  return route.continue();
});
const widget = page.locator('tg-worktree-archive-settings');
const days = () => widget.getByRole('spinbutton', { name: 'Хранить архивы, дней', exact: true });
const save = () => widget.getByRole('button', { name: 'Сохранить', exact: true });
const reread = () => widget.getByRole('button', { name: 'Перечитать сохранённое значение', exact: true });
async function select(id) { await page.locator('.plugin-card').filter({ has: page.locator('code', { hasText: new RegExp('^' + id + '$') }) }).locator('.plugin-select').click(); }
async function ready(expected) { await days().waitFor(); await page.waitForFunction(() => document.querySelector('tg-worktree-archive-settings')?.saved != null); assert.equal(await days().inputValue(), String(expected)); }
async function geometry(name) {
  await widget.scrollIntoViewIfNeeded();
  const result = await widget.evaluate(host => {
    const nodes = [...host.shadowRoot.querySelectorAll('h3,p,label,input,button')].filter(node => node.getClientRects().length);
    return { width: innerWidth, overflow: document.documentElement.scrollWidth > innerWidth + 1,
      clipped: nodes.filter(node => node.scrollWidth > node.clientWidth + 2).map(node => node.tagName),
      inputSize: getComputedStyle(host.shadowRoot.querySelector('input')).fontSize,
      buttonSizes: [...host.shadowRoot.querySelectorAll('button')].map(node => getComputedStyle(node).fontSize),
      small: nodes.filter(node => parseFloat(getComputedStyle(node).fontSize) < 12).map(node => node.tagName) };
  });
  assert.equal(result.overflow, false, JSON.stringify(result)); assert.deepEqual(result.clipped, [], JSON.stringify(result));
  assert.equal(result.inputSize, '16px'); assert.deepEqual(result.small, []); assert(result.buttonSizes.every(value => parseFloat(value) >= 14));
  checks.push({ name, ...result }); await page.screenshot({ path: join(output, name + '.png'), fullPage: true });
}
try {
  await page.goto(base + '/plugins'); await select('git-worktrees');
  if (!installed) {
    await widget.getByRole('status', { name: 'Загрузка настроек архивов', exact: true }).waitFor();
    assert.equal(await days().inputValue(), '', 'Pending read is not a confirmed default'); assert(await save().isDisabled());
    assert.equal(await widget.locator('section').getAttribute('aria-busy'), 'true');
    await page.screenshot({ path: join(output, 'settings-loading.png'), fullPage: true }); release();
  }
  await ready(before.archiveRetentionDays);
  await widget.getByRole('note').filter({ hasText: 'Автоочистка включена' }).waitFor();
  if (!installed) {
    await select('fixture-settings-other'); await page.getByText('Настройки другого пакета', { exact: true }).waitFor(); assert.equal(await widget.count(), 0);
    await select('fixture-settings-owned'); assert.equal(await page.locator('tg-fixture-settings-owned').count(), 0);
    await select('git-worktrees'); await ready(30);
    const loaded = await page.evaluate(() => performance.getEntriesByType('resource').map(entry => entry.name));
    assert(!loaded.some(url => url.includes('/fixture-settings-owned/assets/')), 'Project-owned code must not import in global scope');
    failSave = true; await days().fill('61'); await save().click(); await widget.getByRole('alert').filter({ hasText: 'проверочная ошибка сервера' }).waitFor();
    assert.equal(await days().inputValue(), '61'); assert(await save().isDisabled());
    await geometry('settings-save-error');
    failSave = false; await reread().click(); await ready(61); await widget.getByText('Сохранённый срок: 30 дн.', { exact: true }).waitFor();
    await save().click(); await widget.getByRole('status').filter({ hasText: 'Срок хранения сохранён' }).waitFor();
    assert.equal((await (await fetch(base + api)).json()).archiveRetentionDays, 61);
    await page.reload(); await select('git-worktrees'); await ready(61);
    const external = await (await fetch(base + api)).json();
    const changed = await page.request.put(base + api, { data: { archiveRetentionDays: 90, expectedRevision: external.revision } }); assert(changed.ok());
    await days().fill('7'); await save().click(); await widget.getByRole('alert').filter({ hasText: 'уже изменена' }).waitFor();
    await reread().click(); await ready(7); await widget.getByText('Сохранённый срок: 90 дн.', { exact: true }).waitFor();
    await save().click(); await widget.getByRole('status').filter({ hasText: 'Срок хранения сохранён' }).waitFor();
    failRead = true; await page.reload(); await select('git-worktrees'); await widget.getByRole('alert').filter({ hasText: 'проверочная ошибка сервера' }).waitFor();
    assert.equal(await days().inputValue(), ''); assert(await save().isDisabled()); await reread().click(); await ready(7);
    failImport = true; await page.reload(); await select('git-worktrees'); await page.getByRole('alert').filter({ hasText: 'не загрузился' }).waitFor();
    await page.getByRole('button', { name: 'Повторить загрузку настроек', exact: true }).click(); await ready(7);
    // Restore only this isolated fixture's preference before the final screenshot.
    await days().fill('30'); await save().click(); await widget.getByRole('status').filter({ hasText: 'Срок хранения сохранён' }).waitFor();
    await days().fill('0'); assert.equal(await days().evaluate(input => input.checkValidity()), false);
    await days().fill('1.5'); assert.equal(await days().evaluate(input => input.checkValidity()), false); await days().fill('30');
  }
  await geometry('settings-wide');
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 940 } });
  await page.waitForFunction(() => innerWidth < 650); await geometry('settings-narrow');
  await page.evaluate(() => document.documentElement.style.zoom = '1.25'); await geometry('settings-narrow-125');
  await page.evaluate(() => document.documentElement.style.zoom = '');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  await page.reload(); await select('git-worktrees'); await ready(installed ? before.archiveRetentionDays : 30); await geometry('settings-final');
  assert.deepEqual(errors, []);
  if (installed) { assert.deepEqual(writes, []); assert.deepEqual(await (await fetch(base + api)).json(), before, 'Installed settings must remain unchanged'); }
  await writeFile(join(output, 'settings-browser-result.json'), JSON.stringify({ passed: true, installed, checks, errors, writes }, null, 2));
  console.log('PASS embedded archive settings visible Chrome. ' + output);
} catch (error) {
  await page.screenshot({ path: join(output, 'settings-failure.png'), fullPage: true });
  await writeFile(join(output, 'settings-failure.json'), JSON.stringify({ error: error.message, errors, writes, checks }, null, 2)); throw error;
} finally { release(); await browser.close(); }
