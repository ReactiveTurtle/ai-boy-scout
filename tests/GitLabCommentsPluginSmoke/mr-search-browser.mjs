import assert from 'node:assert/strict';
import { readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [base, projectId, folder] = process.argv.slice(2), output = resolve(folder);
assert(output.includes(join('artifacts', 'gitlab-comments')));
const targets = JSON.parse(await readFile(join(output, 'search-targets.json'), 'utf8'));
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(45000);
const errors = [], writes = [], searches = [], checks = [];
page.on('pageerror', error => errors.push(error.message));
page.on('request', request => { const url = new URL(request.url()); if (request.method() !== 'GET') writes.push(url.pathname); if (url.pathname.endsWith('/merge-requests')) searches.push(url.search); });
await context.route('**/*', route => new URL(route.request().url()).origin === new URL(base).origin ? route.continue() : route.abort());
const widget = page.locator('tg-gitlab-comments');
let release; let held = false; const delayed = new Promise(resolve => release = resolve);
await context.route('**/merge-requests?**', async route => { if (!held) { held = true; await delayed; } await route.continue(); });
let releaseConnection, connectionHeld = false; const connectionGate = new Promise(resolve => releaseConnection = resolve);
await context.route('**/subscriptions', async route => {
  if (route.request().method() === 'POST' && !connectionHeld) { connectionHeld = true; await connectionGate; }
  await route.continue().catch(() => {});
});
const ready = () => page.waitForFunction(() => { const v = document.querySelector('tg-gitlab-comments'); return v?.worktree && !v.loading && !v.refreshing && !v.mrSearch.running; });
async function switchTo(name) {
  await widget.evaluate((node, directory) => node.context = { ...node.context, directory }, targets[name]);
  await page.waitForFunction(directory => document.querySelector('tg-gitlab-comments')?.worktree?.directory === directory, targets[name]);
}
async function geometry(name) {
  await page.evaluate(() => scrollTo(0, 0));
  const result = await widget.evaluate(node => { const visible = [...node.shadowRoot.querySelectorAll('*')].filter(n => n.getClientRects().length); return {
    overflow: document.documentElement.scrollWidth > innerWidth + 1,
    inputs: visible.filter(n => n.matches('input,textarea,select')).map(n => parseFloat(getComputedStyle(n).fontSize)),
    buttons: visible.filter(n => n.matches('button')).map(n => parseFloat(getComputedStyle(n).fontSize)),
    clipped: visible.filter(n => n.matches('button,label') && n.scrollWidth > n.clientWidth + 3).map(n => n.textContent.trim())
  }; });
  assert.equal(result.overflow, false); assert(result.inputs.every(n => n >= 16)); assert(result.buttons.every(n => n >= 14)); assert.deepEqual(result.clipped, []);
  checks.push({ name, ...result }); await page.screenshot({ path: join(output, name + '.png') });
}
try {
  await page.goto(base);
  await widget.getByRole('status', { name: 'Поиск MR ветки', exact: true }).waitFor();
  assert.equal(await widget.getByRole('button', { name: 'Найти MR ветки' }).count(), 0);
  assert(await widget.getByRole('button', { name: 'Обновить', exact: true }).isEnabled(), 'Local search blocked unrelated controls');
  await geometry('search-loading-wide'); release();
  const found = widget.getByRole('status', { name: 'Подключение найденного MR', exact: true });
  await found.getByText('MR найден', { exact: true }).waitFor();
  assert.equal(await found.locator('.mr-found-heading .material-symbols-rounded').textContent(), 'check_circle');
  await found.getByText('Загружаем обсуждения', { exact: true }).waitFor();
  assert.equal(await widget.getByRole('region', { name: 'Автоматический поиск MR', exact: true }).getAttribute('aria-busy'), 'true');
  assert.equal(await found.evaluate(node => getComputedStyle(node).backgroundColor), 'rgb(232, 247, 237)');
  assert.equal(await widget.evaluate(view => view.busy), false, 'Connecting one MR must not set a workspace-wide action lock');
  await geometry('search-found-wide');
  const foundCdp = await context.newCDPSession(page), foundWindow = await foundCdp.send('Browser.getWindowForTarget');
  await foundCdp.send('Browser.setWindowBounds', { windowId: foundWindow.windowId, bounds: { windowState: 'normal' } });
  await foundCdp.send('Browser.setWindowBounds', { windowId: foundWindow.windowId, bounds: { width: 560, height: 920 } });
  await page.waitForFunction(() => innerWidth < 650, null, { polling: 250 }); await geometry('search-found-narrow');
  await page.emulateMedia({ reducedMotion: 'reduce' });
  assert.equal(await found.locator('.preloader').evaluate(node => getComputedStyle(node, '::before').animationName), 'none');
  await page.emulateMedia({ reducedMotion: 'no-preference' });
  await foundCdp.send('Browser.setWindowBounds', { windowId: foundWindow.windowId, bounds: { windowState: 'maximized' } });
  await page.waitForFunction(() => innerWidth > 1000, null, { polling: 250 }); releaseConnection();
  await widget.locator('section[aria-label="MR 7"]').waitFor(); await ready();
  assert.equal(await found.count(), 0, 'Loading success banner remained after connection completed');
  assert.equal(writes.filter(path => path.endsWith('/subscriptions')).length, 1, 'Automatic connection missing or duplicated');
  await geometry('search-auto-connected');
  const count = searches.length; await page.reload(); await ready();
  assert.equal(searches.length, count, 'Existing MR was searched/replaced');
  await switchTo('empty'); await ready(); await widget.getByText('MR этой ветки пока нет.', { exact: true }).waitFor();
  await geometry('search-empty-wide');
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 920 } });
  await page.waitForFunction(() => innerWidth < 650); await geometry('search-empty-narrow');
  await switchTo('multiple'); await ready();
  await widget.getByText('У ветки несколько открытых MR — выберите нужный.', { exact: true }).waitFor();
  assert.equal(writes.filter(path => path.endsWith('/subscriptions')).length, 1, 'Ambiguous search auto-connected');
  await geometry('search-multiple-narrow');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } }); await page.waitForFunction(() => innerWidth > 1000);
  await geometry('search-multiple-wide');
  await widget.getByRole('button', { name: 'Выбрать !8', exact: true }).click();
  assert((await widget.getByRole('textbox', { name: 'URL merge request', exact: true }).inputValue()).endsWith('/8'));
  await widget.getByRole('button', { name: 'Подключить MR', exact: true }).click();
  await widget.locator('section[aria-label="MR 8"]').waitFor(); await ready();
  await switchTo('failure'); await ready(); await widget.getByRole('alert').filter({ hasText: 'HTTP 403' }).waitFor();
  assert.equal(await widget.locator('.mr-found').count(), 0, 'Search error must not look successful');
  await widget.getByRole('button', { name: 'Настроить подключение', exact: true }).click();
  await widget.getByRole('form', { name: 'Настройка подключения GitLab', exact: true }).waitFor();
  await widget.getByRole('button', { name: 'Отмена', exact: true }).click();
  await widget.getByText('Указать ссылку вручную', { exact: true }).click();
  const draft = base + '/manual/draft/-/merge_requests/123'; await widget.getByRole('textbox', { name: 'URL merge request', exact: true }).fill(draft);
  await widget.getByRole('button', { name: 'Повторить поиск', exact: true }).click(); await ready();
  assert.equal(await widget.getByRole('textbox', { name: 'URL merge request', exact: true }).inputValue(), draft, 'Search retry discarded draft');
  await geometry('search-error-wide');
  // Hold a response for an empty worktree, navigate elsewhere, and release it late.
  let releaseLate, heldLate = false; const late = new Promise(resolve => releaseLate = resolve);
  await context.route('**/merge-requests?**', async route => {
    if (!heldLate && new URL(route.request().url()).searchParams.get('directory') === targets.empty) { heldLate = true; await late; }
    await route.continue().catch(() => {});
  });
  await switchTo('empty'); await widget.getByRole('status', { name: 'Поиск MR ветки', exact: true }).waitFor();
  await switchTo('other'); releaseLate();
  await widget.locator('section[aria-label="MR 10"]').waitFor(); await ready();
  assert.equal(await widget.locator('section[aria-label="MR 7"]').count(), 0);
  assert(!writes.some(path => /reviews|implementations|replies|deletions|resolutions/.test(path)), 'Automatic search launched AI or GitLab writes');
  assert.deepEqual(errors, []);
  await writeFile(join(output, 'search-browser-result.json'), JSON.stringify({ passed: true, searches, writes, errors, checks, noButtonsForUniqueMr: true, ambiguityExplicit: true, lateResponseIgnored: true, manualDraftPreserved: true }, null, 2));
  console.log('PASS visible Chrome automatic MR discovery/connection, no action for unique MR, empty/multiple/error/draft/reload/late-response, wide+narrow. ' + output);
} catch (error) {
  await writeFile(join(output, 'search-browser-failure.json'), JSON.stringify({ error: error.message, errors, writes, searches, state: await widget.evaluate(v => ({ error: v.error, search: { error: v.mrSearch.error, running: v.mrSearch.running, result: v.mrSearch.result }, worktree: v.worktree })).catch(() => null) }, null, 2));
  await page.screenshot({ path: join(output, 'search-browser-failure.png') }); throw error;
} finally { release(); releaseConnection(); await browser.close(); }
