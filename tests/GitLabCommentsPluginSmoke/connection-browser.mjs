import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [base, firstId, secondId, server, folder] = process.argv.slice(2), output = resolve(folder);
assert(output.includes(join('artifacts', 'gitlab-comments')), 'Connection changes are isolated-fixture only'); await mkdir(output, { recursive: true });
const secret = 'fixture-private-token-not-a-real-secret';
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(35000);
const errors = [], requests = [], checks = []; page.on('pageerror', error => errors.push(error.message));
page.on('request', request => {
  const path = new URL(request.url()).pathname;
  if (path.startsWith('/api/')) requests.push({ method: request.method(), path }); // Never serialize request bodies containing credentials.
});
await context.route('**/*', route => new URL(route.request().url()).origin === new URL(base).origin ? route.continue() : route.abort());
const widget = page.locator('tg-gitlab-comments');
const panel = widget.getByRole('region', { name: 'GitLab review', exact: true });
const form = widget.getByRole('form', { name: 'Настройка подключения GitLab', exact: true });
const settled = () => page.waitForFunction(() => { const node = document.querySelector('tg-gitlab-comments'); return node?.subscriptions && node.connection && !node.loading && !node.busy; });
const connectionPath = id => `/api/plugins/gitlab-comments/projects/${id}/connection`;
const getConnection = async id => (await page.request.get(base + connectionPath(id))).json();
const tokenInput = form.getByLabel('Личный токен read_api', { exact: true });
const save = form.getByRole('button', { name: 'Сохранить и проверить', exact: true });
async function open() { await widget.evaluate(node => node.context = { ...node.context, active: true }); await panel.waitFor(); await settled(); }
async function safeBrowserStorage() {
  const state = await page.evaluate(() => ({ local: JSON.stringify(localStorage), session: JSON.stringify(sessionStorage), url: location.href }));
  assert(!JSON.stringify(state).includes(secret), 'Secret reached browser storage/URL');
  assert.equal(await widget.locator(`input[value="${secret}"]`).count(), 0, 'Secret became a reflected DOM attribute');
}
async function geometry(name) {
  const result = await panel.evaluate(node => {
    const nodes = [...node.querySelectorAll('*')].filter(node => node.getClientRects().length);
    return { overflow: document.documentElement.scrollWidth > innerWidth + 1 || node.scrollWidth > node.clientWidth + 2,
      inputs: nodes.filter(node => node.matches('input,select,textarea')).map(node => getComputedStyle(node).fontSize),
      buttons: nodes.filter(node => node.matches('button')).map(node => getComputedStyle(node).fontSize),
      clipped: nodes.filter(node => node.matches('button,label,select') && node.scrollWidth > node.clientWidth + 3).map(node => node.getAttribute('aria-label') ?? node.textContent.trim()) };
  });
  assert.equal(result.overflow, false, name); assert(result.inputs.every(size => parseFloat(size) >= 16), name); assert(result.buttons.every(size => parseFloat(size) >= 14), name); assert.deepEqual(result.clipped, [], name);
  checks.push({ name, ...result }); await page.screenshot({ path: join(output, name + '.png') });
}
let release; const delayed = new Promise(resolve => release = resolve); let delayedOnce = false;
try {
  const secondBefore = await getConnection(secondId);
  await page.goto(base); await open();
  await widget.getByRole('button', { name: 'Настроить подключение', exact: true }).click();
  await form.getByLabel('Сервер GitLab', { exact: true }).fill(server);
  await form.getByLabel('Сервер GitLab', { exact: true }).focus(); await page.keyboard.press('Tab');
  assert(await tokenInput.evaluate(node => node === node.getRootNode().activeElement), 'Keyboard Tab did not reach token input');
  const focusBefore = await focusEvidence();
  await writeFile(join(output, 'connection-focus-before.json'), JSON.stringify(focusBefore, null, 2));
  await page.waitForFunction(() => {
    const node = document.querySelector('tg-gitlab-comments')?.shadowRoot?.querySelector('[name="gitlab-token"]');
    // Chromium snaps outline widths to whole device pixels. At DPR1.25 an
    // authored 2 CSS px outline computes to 1.6 CSS px (2 device pixels).
    const expected = Math.max(1, Math.floor(2 * devicePixelRatio)) / devicePixelRatio;
    const authored = node && [...node.getRootNode().adoptedStyleSheets].flatMap(sheet => [...sheet.cssRules]).some(rule =>
      rule.selectorText?.includes('focus-visible') && node.matches(rule.selectorText) && rule.style.outlineWidth === '2px');
    return node && node === node.getRootNode().activeElement && node.matches(':focus-visible') && authored && getComputedStyle(node).outlineStyle !== 'none' && parseFloat(getComputedStyle(node).outlineWidth) >= expected - 0.01;
  });
  assert(await tokenInput.evaluate(node => node.matches(':focus-visible') && getComputedStyle(node).outlineStyle !== 'none' &&
    parseFloat(getComputedStyle(node).outlineWidth) >= Math.max(1, Math.floor(2 * devicePixelRatio)) / devicePixelRatio - 0.01), 'Keyboard focus is not visible');
  await page.screenshot({ path: join(output, 'connection-keyboard.png') }); await tokenInput.fill(secret);
  await context.route('**/projects/*/connection', async route => {
    if (route.request().method() === 'PUT' && !delayedOnce) { delayedOnce = true; await delayed; }
    return route.continue();
  });
  await save.click();
  await widget.getByRole('status', { name: 'Выполняется действие', exact: true }).waitFor();
  assert.equal(await tokenInput.inputValue(), '', 'Secret retained while HTTP save waits');
  assert(await save.isDisabled());
  assert.equal((await getConnection(firstId)).configured, false, 'Pending save looked like a committed result');
  await page.screenshot({ path: join(output, 'connection-loading.png') }); release();
  await settled();
  await widget.getByText('Подключение сохранено для проекта.', { exact: false }).waitFor();
  const firstSaved = await getConnection(firstId);
  assert(firstSaved.configured && firstSaved.authenticated && firstSaved.verifiedAt && firstSaved.source === 'Project');
  assert(!JSON.stringify(firstSaved).includes(secret), 'Settings read returned secret');
  assert.deepEqual(await getConnection(secondId), secondBefore, 'First project changed second project');
  await safeBrowserStorage();
  await widget.getByRole('button', { name: 'Настроить подключение', exact: true }).click();
  assert.equal(await tokenInput.inputValue(), '');
  await tokenInput.fill('fixture-rejected-token'); await save.click(); await settled();
  await widget.getByRole('alert').filter({ hasText: 'HTTP 401' }).waitFor();
  assert.equal(await tokenInput.inputValue(), ''); assert.deepEqual(await getConnection(firstId), firstSaved, 'Rejected credentials replaced working settings');
  assert.equal(await form.getByLabel('Сервер GitLab', { exact: true }).inputValue(), firstSaved.serverUrl, 'Correctable error lost the server draft');
  await widget.getByRole('button', { name: 'Перечитать состояние', exact: true }).click(); await settled();
  await tokenInput.fill(secret); await page.keyboard.press('Escape'); await form.waitFor({ state: 'hidden' });
  await open(); await widget.getByRole('button', { name: 'Настроить подключение', exact: true }).click(); assert.equal(await tokenInput.inputValue(), '', 'Escape preserved token draft');
  const beforeClose = requests.filter(request => request.method === 'PUT').length;
  await tokenInput.fill(secret); await widget.evaluate(node => node.context = { ...node.context, active: false }); await form.waitFor({ state: 'hidden' }); await open();
  await widget.getByRole('button', { name: 'Настроить подключение', exact: true }).click(); assert.equal(await tokenInput.inputValue(), '', 'Close/reopen preserved token draft');
  assert.equal(requests.filter(request => request.method === 'PUT').length, beforeClose, 'Dialog close sent credentials');
  await geometry('connection-wide');
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 920 } });
  await page.waitForFunction(() => innerWidth < 650); await geometry('connection-narrow');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } }); await page.waitForFunction(() => innerWidth > 1000);
  await tokenInput.fill(secret);
  await widget.evaluate((node, projectId) => { node.context = { ...node.context, projectId }; }, secondId);
  await page.waitForFunction(id => document.querySelector('tg-gitlab-comments')?.projectId === id && !document.querySelector('tg-gitlab-comments')?.connectionEditing, secondId); await settled(); await open();
  await widget.getByRole('button', { name: 'Настроить подключение', exact: true }).click(); assert.equal(await tokenInput.inputValue(), '', 'Project switch carried a secret draft');
  assert.deepEqual(await getConnection(secondId), secondBefore);
  await safeBrowserStorage();
  // An explicitly entered new token is never replayed automatically after losing
  // the local save response. GET reconciliation reports the committed revision.
  await widget.evaluate((node, projectId) => { node.context = { ...node.context, projectId }; }, firstId);
  await page.waitForFunction(id => document.querySelector('tg-gitlab-comments')?.projectId === id && !document.querySelector('tg-gitlab-comments')?.connectionEditing, firstId); await settled(); await open();
  await widget.getByRole('button', { name: 'Настроить подключение', exact: true }).click(); await tokenInput.fill(secret);
  let dropped = false;
  await context.route('**/projects/*/connection', async route => {
    if (route.request().method() === 'PUT' && !dropped) { dropped = true; await route.fetch(); return route.abort('failed'); }
    return route.continue();
  });
  const putCount = requests.filter(request => request.method === 'PUT').length;
  await save.click(); await settled(); assert.equal(await tokenInput.inputValue(), '');
  await widget.getByRole('button', { name: 'Перечитать состояние', exact: true }).click(); await settled();
  assert.equal(requests.filter(request => request.method === 'PUT').length, putCount + 1, 'Unknown save automatically resent credentials');
  assert.notEqual((await getConnection(firstId)).revision, firstSaved.revision);
  await page.reload(); await open();
  assert.equal(await form.count(), 0, 'Reload reopened a credential editor'); await safeBrowserStorage();
  await widget.getByRole('button', { name: 'Настроить подключение', exact: true }).click();
  await widget.getByText('Хранение токена и управление доступом', { exact: true }).click();
  page.once('dialog', dialog => dialog.accept());
  await widget.getByRole('button', { name: 'Отключить для проекта', exact: true }).click(); await settled();
  assert.equal((await getConnection(firstId)).source, 'Disconnected'); assert.deepEqual(await getConnection(secondId), secondBefore);
  assert(!requests.some(request => request.path.endsWith('/reviews')), 'Settings interaction launched review');
  assert.deepEqual(errors, []);
  await writeFile(join(output, 'connection-browser-result.json'), JSON.stringify({ passed: true, checks, errors, requests,
    isolatedProject: true, realSaveViaUi: true, loadingAndError: true, keyboardFocusVerified: true, serverDraftPreservedOnError: true, clearedSecretOnSendCloseEscapeProjectChange: true,
    noSecretInBrowserStorage: true, lostResponseNotReplayed: true, reload: true, disconnect: true }, null, 2));
  console.log('PASS visible Chrome project GitLab settings: save/loading/error, secret clearing, two projects, close/reload, lost-response reconciliation, disconnect, wide/narrow. ' + output);
} catch (error) {
  // Exclude DOM/input values and raw request/response bodies from diagnostic output.
  const focus = await focusEvidence().catch(() => null);
  console.log('Connection focus evidence: ' + JSON.stringify(focus));
  await writeFile(join(output, 'connection-browser-failure.json'), JSON.stringify({ error: error.message.replaceAll(secret, '[redacted]'), errors, requests, focus }, null, 2));
  await widget.evaluate(node => node.clearToken()).catch(() => {}); await page.screenshot({ path: join(output, 'connection-browser-failure.png') }); throw error;
} finally { release(); await browser.close(); }
async function focusEvidence() {
  return tokenInput.evaluate(node => {
    const style = getComputedStyle(node), root = node.getRootNode();
    return { active: root.activeElement === node, focusVisible: node.matches(':focus-visible'), documentFocus: document.hasFocus(), devicePixelRatio,
      outlineStyle: style.outlineStyle, outlineWidth: style.outlineWidth, outlineColor: style.outlineColor, boxShadow: style.boxShadow,
      borderColor: style.borderColor, activeTag: root.activeElement?.tagName, activeName: root.activeElement?.getAttribute('name'),
      rules: [...root.adoptedStyleSheets].flatMap(sheet => [...sheet.cssRules]).filter(rule => rule.selectorText?.includes('focus')).map(rule => rule.cssText) };
  });
}
