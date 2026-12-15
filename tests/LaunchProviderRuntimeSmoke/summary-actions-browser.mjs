import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchChrome } from '../ProjectContentSmoke/chrome.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [base, projectId, directory, evidence] = process.argv.slice(2);
assert(new URL(base).hostname === '127.0.0.1' && new URL(base).port !== '5207', 'Own fixture only; never start ServiceManagement.');
const output = resolve(evidence, 'summary-actions-browser'); await mkdir(output);
const endpoint = `${base}/api/projects/${projectId}/worktree/application`, query = '?' + new URLSearchParams({ directory });
const get = async path => { const response = await fetch(base + path); assert(response.ok, `${response.status} ${path}`); return response.json(); };
const state = () => get(new URL(endpoint).pathname + query);
const control = async path => { const response = await fetch(base + '/fixture/' + path, { method: 'POST' }); assert(response.ok); };
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
const disableGpu = process.env.LAUNCH_UI_DISABLE_GPU === '1';
const ownedChrome = await launchChrome(chromium, output, { disableGpu }), browser = ownedChrome.browser;
const errors = [], posts = [], refused = [], checks = [];
try {
  const context = await browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  await context.route('**/api/**', route => {
    const request = route.request(), path = new URL(request.url()).pathname;
    if (['GET', 'HEAD', 'OPTIONS'].includes(request.method())) return route.continue();
    if (path === new URL(endpoint).pathname + '/components/start' || path === new URL(endpoint).pathname + '/components/stop') return route.continue();
    refused.push(path); return route.abort();
  });
  const page = await context.newPage(); page.setDefaultTimeout(45000); page.on('pageerror', error => errors.push(error.message));
  page.on('request', request => { if (request.method() === 'POST' && request.url().startsWith(endpoint + '/components/')) posts.push({ path: new URL(request.url()).pathname, body: request.postDataJSON() }); });
  const shot = name => page.screenshot({ path: join(output, name + '.png'), fullPage: true });
  await page.goto(`${base}/projects/${projectId}`, { waitUntil: 'domcontentloaded' });
  const row = page.locator('tg-worktree-catalog article').filter({ has: page.getByRole('heading', { name: 'feature/launch-ui', exact: true }) });
  const summary = row.locator('tg-application-launch-summary');
  const start = (widget, name) => widget.getByRole('button', { name: `Запустить ${name}`, exact: true });
  const stop = (widget, name) => widget.getByRole('button', { name: `Остановить ${name}`, exact: true });
  await start(summary, 'Api').waitFor(); assert(await start(summary, 'Api').isEnabled());
  assert(await start(summary, 'Web').isDisabled()); assert.equal(await stop(summary, 'Api').count(), 0);
  assert.equal(await summary.locator('.component-buttons button').count(), 3);
  assert.equal(posts.length, 0); await shot('inline-idle-wide');

  await control('component/Api/wait');
  await start(summary, 'Api').focus(); await page.keyboard.press('Enter');
  await summary.getByRole('status', { name: 'Команда Api', exact: true }).waitFor();
  await start(summary, 'Api').evaluate(node => node.click());
  await start(summary, 'Tools').click();
  const owned = async (widget, name) => {
    await page.waitForFunction(({ name, toolbar }) => {
      const find = root => [...root.querySelectorAll('*')].flatMap(node => [node, ...(node.shadowRoot ? find(node.shadowRoot) : [])]);
      return find(document).some(node => node.localName === 'tg-application-launch-summary' && (!toolbar || !node.context.tree) &&
        node.state?.services.some(service => service.name === name && service.processIds.length && service.state === 'Running'));
    }, { name, toolbar: widget === toolbar });
    const current = (await state()).services.find(service => service.name === name);
    assert(current.processIds.length > 0);
    assert.equal((await fetch(`http://127.0.0.1:${current.ports[0].port}/`)).status, 204);
    return current;
  };
  // Declare before owned() is called; the list and toolbar are the same element contract.
  const toolbar = page.locator('app-plugin-slot[slot="worktree.toolbar"] tg-application-launch-summary');
  await summary.getByRole('alert').filter({ hasText: 'Контекст worktree занят' }).waitFor();
  assert.equal((await state()).services.find(service => service.name === 'Api').state, 'Starting');
  assert.equal(posts.filter(post => post.body.component === 'Api').length, 1);
  await control('component/Api/release'); await owned(summary, 'Api');
  await start(summary, 'Tools').click(); await owned(summary, 'Tools');
  checks.push('real native list Start through keyboard; one Api UUID under double-click; existing host worktree gate rejects a simultaneous callback, explicit Tools retry after Api completes succeeds');

  await summary.getByRole('link', { name: 'Запуск и диагностика', exact: true }).click();
  const full = page.locator('tg-application-launch');
  await full.getByRole('heading', { name: 'Запуск приложения', exact: true }).waitFor();
  await stop(toolbar, 'Tools').waitFor();
  const toolsInstance = (await state()).services.find(service => service.name === 'Tools').instanceId;
  await stop(toolbar, 'Tools').click();
  await page.waitForFunction(() => document.querySelector('app-plugin-slot[slot="worktree.toolbar"] tg-application-launch-summary')?.state?.services.find(service => service.name === 'Tools')?.canStart);
  const stoppedTools = posts.find(post => post.path.endsWith('/stop') && post.body.component === 'Tools');
  assert.equal(stoppedTools.body.expectedInstanceId, toolsInstance);
  checks.push('toolbar exact-component/instance Stop uses the same canonical host route; main tab sees shared pending intents');

  let releaseReceipt, receiptsHeld = true;
  let receiptGate = new Promise(resolve => { releaseReceipt = resolve; });
  await page.route(endpoint + '/components/operations/*', async route => { if (receiptsHeld) await receiptGate; return route.continue(); });
  const loseAck = async route => { const response = await route.fetch(); assert(response.ok()); await route.abort('failed'); };
  await page.route(endpoint + '/components/start', loseAck);
  await start(toolbar, 'Web').click();
  const storageKey = `todograph:application-launch:v1:${JSON.stringify([projectId, directory])}`;
  await page.waitForFunction(key => JSON.parse(localStorage.getItem(key) ?? '{}').componentCommands?.Web?.kind === 'start', storageKey);
  await toolbar.getByRole('button', { name: 'Проверить исходную квитанцию', exact: true }).waitFor();
  const pendingStart = await page.evaluate(key => JSON.parse(localStorage.getItem(key)).componentCommands.Web, storageKey);
  assert(pendingStart.body.operationId);
  await page.reload({ waitUntil: 'domcontentloaded' });
  await start(toolbar, 'Web').waitFor(); assert(await start(toolbar, 'Web').isDisabled());
  assert.equal(await page.evaluate(key => JSON.parse(localStorage.getItem(key)).componentCommands.Web.body.operationId, storageKey), pendingStart.body.operationId);
  receiptsHeld = false; releaseReceipt();
  await page.waitForFunction(key => !JSON.parse(localStorage.getItem(key) ?? '{}').componentCommands?.Web, storageKey);
  await owned(toolbar, 'Web');
  assert.equal(posts.filter(post => post.path.endsWith('/start') && post.body.component === 'Web').length, 1);
  await page.unroute(endpoint + '/components/start', loseAck);

  receiptsHeld = true; receiptGate = new Promise(resolve => { releaseReceipt = resolve; });
  await page.route(endpoint + '/components/stop', loseAck);
  const webInstance = (await state()).services.find(service => service.name === 'Web').instanceId;
  await stop(toolbar, 'Web').click();
  await toolbar.getByRole('button', { name: 'Проверить исходную квитанцию', exact: true }).waitFor();
  const pendingStop = await page.evaluate(key => JSON.parse(localStorage.getItem(key)).componentCommands.Web, storageKey);
  assert.deepEqual(pendingStop.body, { directory, component: 'Web', expectedInstanceId: webInstance });
  await page.reload({ waitUntil: 'domcontentloaded' });
  await stop(toolbar, 'Web').waitFor();
  assert.equal(await page.evaluate(key => JSON.parse(localStorage.getItem(key)).componentCommands.Web.body.expectedInstanceId, storageKey), webInstance);
  receiptsHeld = false; releaseReceipt();
  await page.waitForFunction(key => !JSON.parse(localStorage.getItem(key) ?? '{}').componentCommands?.Web, storageKey);
  assert.equal(posts.filter(post => post.path.endsWith('/stop') && post.body.component === 'Web').length, 1);
  await page.unroute(endpoint + '/components/stop', loseAck);
  checks.push('lost Start and Stop acknowledgements survive reload with the exact original UUID/component/instance; GET receipts only, zero POST replay');
  await stop(toolbar, 'Api').click();
  await page.waitForFunction(() => document.querySelector('app-plugin-slot[slot="worktree.toolbar"] tg-application-launch-summary')?.state?.services.every(service => service.processIds.length === 0));

  await control('provider/false'); await toolbar.evaluate(node => node.load());
  assert.equal(await toolbar.locator('.decision,textarea').count(), 0);
  assert(await start(toolbar, 'Api').isDisabled());
  await control('provider/true'); await toolbar.evaluate(node => node.load());
  checks.push('provider blocker retains direct reason with no question/reply workflow');

  await control('component/Api/throw');
  const before = await get('/fixture/state');
  await start(toolbar, 'Api').click();
  await toolbar.getByRole('listitem', { name: 'Api: Состояние не подтверждено', exact: true }).waitFor();
  assert.equal(await toolbar.locator('.decision,textarea').count(), 0);
  const after = await get('/fixture/state'); assert.equal(after.callbacks, before.callbacks + 1);
  assert((await state()).services.every(service => service.processIds.length === 0));
  assert.equal(after.requests, 0); assert.equal(after.replies, 0);
  await shot('inline-unknown-wide');
  checks.push('callback Unknown has status check and no appeals/replies or automatic replay');
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 950 } });
  await page.waitForFunction(() => innerWidth < 700);
  await toolbar.scrollIntoViewIfNeeded(); await shot('inline-controls-narrow');
  assert(!await page.evaluate(() => document.documentElement.scrollWidth > innerWidth + 1));
  assert.deepEqual(errors, []); assert.deepEqual(refused, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, chromeMode: process.env.PROJECT_CONTENT_CHROME_MODE, disableGpu, installed: false, nativeOwnFixture: true, realServiceManagementStarted: false, errors, refused, checks, posts }, null, 2));
  console.log('PASS inline summary controls/native Start+Stop/exact receipts/shared intents/human decisions: ' + output);
} catch (error) {
  const page = browser.contexts()[0]?.pages()[0];
  await page?.screenshot({ path: join(output, 'failure.png'), fullPage: true }).catch(() => {});
  await writeFile(join(output, 'failure.json'), JSON.stringify({ message: error.message, errors, refused, posts, checks }, null, 2));
  throw error;
} finally {
  // Only this disposable fixture's known handles; never user projects or foreign PIDs.
  for (const name of ['Web', 'Api', 'Tools']) {
    const service = (await state().catch(() => ({ services: [] }))).services.find(service => service.name === name);
    if (service?.canStop && service.instanceId) await fetch(endpoint + '/components/stop', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ directory, component: name, expectedInstanceId: service.instanceId }) }).catch(() => {});
  }
  await ownedChrome.close();
}
