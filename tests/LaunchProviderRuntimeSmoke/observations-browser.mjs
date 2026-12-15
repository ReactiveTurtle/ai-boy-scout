import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchChrome } from '../ProjectContentSmoke/chrome.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [base, projectId, directory, evidence] = process.argv.slice(2);
assert(new URL(base).hostname === '127.0.0.1' && new URL(base).port !== '5207', 'Own fixture only.');
const output = resolve(evidence, 'observations-browser'); await mkdir(output);
const endpoint = `${base}/api/projects/${projectId}/worktree/application`, query = '?' + new URLSearchParams({ directory });
const get = async path => { const response = await fetch(base + path); assert(response.ok, `${response.status} ${path}`); return response.json(); };
const state = () => get(new URL(endpoint).pathname + query);
const control = async path => { const response = await fetch(base + '/fixture/' + path, { method: 'POST' }); assert(response.ok, path); };
const catalog = await get(`/api/plugin-catalog?projectId=${projectId}`);
let sourcePath;
for (const plugin of catalog.plugins.filter(plugin => plugin.contractVersion)) {
  const descriptor = await get(`/api/plugin-catalog/${plugin.id}?projectId=${projectId}`);
  const operation = descriptor.api?.operations.find(op => op.responseSchema?.properties?.contract?.enum?.includes('application-launch-observation-v1'));
  if (operation) sourcePath = `${base}/api/plugins/${plugin.id}${operation.path.replace('{projectId}', projectId)}${query}`;
}
assert(sourcePath, 'Actual host catalog must declare the source.');
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
const disableGpu = process.env.LAUNCH_UI_DISABLE_GPU === '1';
const ownedChrome = await launchChrome(chromium, output, { disableGpu }), browser = ownedChrome.browser;
const errors = [], refused = [], posts = [], checks = [], layouts = [];
let release = () => {};
try {
  const context = await browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  await context.route('**/api/**', route => {
    const request = route.request(), path = new URL(request.url()).pathname;
    if (['GET', 'HEAD', 'OPTIONS'].includes(request.method()) || path.startsWith(new URL(endpoint).pathname + '/components/')) return route.continue();
    refused.push(path); return route.abort();
  });
  const page = await context.newPage(); page.setDefaultTimeout(45000); page.on('pageerror', error => errors.push(error.message));
  page.on('request', request => { if (request.method() === 'POST' && request.url().startsWith(endpoint)) posts.push({ path: new URL(request.url()).pathname, body: request.postDataJSON() }); });
  const shot = async name => { console.log('Screenshot: ' + name); await page.bringToFront(); return page.screenshot({ path: join(output, name + '.png'), fullPage: true, animations: 'disabled', timeout: 15000 }); };
  let hold = true, gate = new Promise(resolve => { release = resolve; });
  await page.route(endpoint + '?*', async route => { const response = await route.fetch(); if (hold) await gate; return route.fulfill({ response }); });
  await page.goto(`${base}/projects/${projectId}`, { waitUntil: 'domcontentloaded' });
  const row = page.locator('tg-worktree-catalog article').filter({ has: page.getByRole('heading', { name: 'feature/launch-ui', exact: true }) });
  const summary = row.locator('tg-application-launch-summary');
  await summary.getByRole('listitem', { name: 'ExtranetApi: Запущено по реестру', exact: true }).waitFor();
  assert.equal(await summary.evaluate(node => node.state), null);
  assert.equal(await summary.locator('.launch-loading,.observation-sources,.management-loading').count(), 0);
  const start = (widget, name) => widget.getByRole('button', { name: `Запустить ${name}`, exact: true });
  const stop = (widget, name) => widget.getByRole('button', { name: `Остановить ${name}`, exact: true });
  assert.equal(await stop(summary, 'ExtranetApi').count(), 0); assert.equal(await start(summary, 'ExtranetApi').count(), 0);
  const search = page.locator('tg-worktree-catalog').getByRole('searchbox', { name: 'Поиск worktree' });
  await search.fill('feature/launch-ui'); assert.equal(await search.inputValue(), 'feature/launch-ui');
  await shot('source-before-management-list');
  hold = false; release();
  await page.waitForFunction(() => {
    const find = root => [...root.querySelectorAll('*')].flatMap(node => [node, ...(node.shadowRoot ? find(node.shadowRoot) : [])]);
    return find(document).some(node => node.localName === 'tg-application-launch-summary' && node.state?.services.length === 5);
  });
  assert.equal(posts.length, 0);
  checks.push('real SM library/IPC source discovered dynamically and displayed before held legacy GET; search stays usable, observation grants no Stop');

  hold = true; gate = new Promise(resolve => { release = resolve; });
  await summary.getByRole('link', { name: 'Запуск и диагностика', exact: true }).click();
  const full = page.locator('tg-application-launch'), toolbar = page.locator('app-plugin-slot[slot="worktree.toolbar"] tg-application-launch-summary');
  await full.locator('.observed-preview').getByRole('heading', { name: 'ExtranetApi', exact: true }).waitFor();
  assert.equal(await full.evaluate(node => node.state), null);
  await shot('source-before-management-worktree');
  hold = false; release();
  await full.getByRole('article', { name: 'Компонент ExtranetApi', exact: true }).waitFor();
  await toolbar.getByRole('listitem', { name: 'ExtranetApi: Запущено по реестру', exact: true }).waitFor();
  checks.push('full tab and toolbar load observations independently; real management services merge without adopting the registry UUID');
  const refresh = widget => widget.evaluate(async node => { await node.observations.load(); });
  const observed = (widget, expression) => widget.evaluate((node, expression) => {
    const source = node.observations.values[0]; return expression === 'at' ? source.value.runs.find(run => run.component === 'ExtranetApi')?.observedAt : source.error;
  }, expression);
  await control('observation/lock');
  await page.waitForFunction(() => document.querySelector('app-plugin-slot[slot="worktree.toolbar"] tg-application-launch-summary')?.observations.values.some(source => source.value?.runs.some(run => run.state === 'invalid')));
  assert(await toolbar.getByRole('listitem', { name: 'ExtranetApi: Состояние не подтверждено', exact: true }).isVisible());
  await shot('source-invalid-last-good');
  await control('observation/unlock');
  await toolbar.getByRole('listitem', { name: 'ExtranetApi: Запущено по реестру', exact: true }).waitFor();
  // Isolate the explicit retry from automatic recovery, then restore the normal lifecycle by reload.
  await toolbar.evaluate(node => clearInterval(node.timer));
  const lastGood = await observed(toolbar, 'at');
  const failRead = route => route.fulfill({ status: 503, json: { error: 'Контрольная ошибка источника' } });
  await page.route(sourcePath, failRead); await refresh(toolbar);
  assert.equal(await observed(toolbar, 'at'), lastGood); assert.match(await observed(toolbar, 'error'), /Контрольная ошибка/);
  await toolbar.getByRole('button', { name: 'Повторить проверку', exact: true }).waitFor();
  await page.unroute(sourcePath, failRead); await toolbar.getByRole('button', { name: 'Повторить проверку', exact: true }).click();
  await page.waitForFunction(() => document.querySelector('app-plugin-slot[slot="worktree.toolbar"] tg-application-launch-summary')?.observations.values.some(source => source.error === '' && !source.reading));
  await page.reload({ waitUntil: 'domcontentloaded' });
  await toolbar.getByRole('listitem', { name: 'ExtranetApi: Запущено по реестру', exact: true }).waitFor();
  await page.waitForFunction(() => document.querySelector('app-plugin-slot[slot="worktree.toolbar"] tg-application-launch-summary')?.observations.values.some(source => source.value?.complete));
  checks.push('actual manifest read failure shows uncertainty and recovers; HTTP fault retains last-good server time and has local retry');

  await control('observation-enabled/false'); await refresh(toolbar);
  assert(await toolbar.getByRole('button', { name: 'Повторить проверку', exact: true }).isVisible());
  assert(await start(toolbar, 'ExtranetWeb').isEnabled(), 'Optional source cannot disable independent managed controls.');
  await shot('source-disabled');
  await control('observation-enabled/true'); await toolbar.getByRole('button', { name: 'Повторить проверку', exact: true }).click();
  await toolbar.getByRole('listitem', { name: 'ExtranetApi: Запущено по реестру', exact: true }).waitFor();
  checks.push('real project disable returns 403, not zero; unrelated management remains available; addressed rediscovery recovers');

  await control('observation/empty');
  await page.waitForFunction(() => document.querySelector('app-plugin-slot[slot="worktree.toolbar"] tg-application-launch-summary')?.observations.values.some(source => source.value?.complete && !source.value.runs.length));
  assert.equal(await toolbar.locator('.observation-sources').count(), 0);
  await start(toolbar, 'ExtranetWeb').click();
  await page.waitForFunction(() => document.querySelector('app-plugin-slot[slot="worktree.toolbar"] tg-application-launch-summary')?.state?.services.some(service => service.name === 'ExtranetWeb' && service.state === 'Running' && service.canStop));
  const instance = (await state()).services.find(service => service.name === 'ExtranetWeb');
  assert.equal((await fetch(`http://127.0.0.1:${instance.ports[0].port}/`)).status, 204);
  await toolbar.getByRole('listitem', { name: 'ExtranetWeb: Процесс запущен', exact: true }).waitFor();
  assert(await stop(toolbar, 'ExtranetWeb').isEnabled());
  await shot('compact-managed-running');
  await stop(toolbar, 'ExtranetWeb').click();
  await page.waitForFunction(() => document.querySelector('app-plugin-slot[slot="worktree.toolbar"] tg-application-launch-summary')?.state?.services.find(service => service.name === 'ExtranetWeb')?.canStart);
  assert.equal(posts.find(post => post.path.endsWith('/stop')).body.expectedInstanceId, instance.instanceId);
  await control('component/InternalApi/throw'); await start(toolbar, 'InternalApi').click();
  await toolbar.getByRole('listitem', { name: 'InternalApi: Состояние не подтверждено', exact: true }).waitFor();
  assert.equal(await start(toolbar, 'InternalApi').count(), 0);
  await toolbar.getByRole('button', { name: 'Проверить состояние InternalApi', exact: true }).click();
  assert.equal(await toolbar.locator('.decision,textarea').count(), 0);
  await shot('empty-source-preserves-unknown');
  checks.push('real empty schema1 never clears legacy Running/exact Stop or callback Unknown/inline decision; only tiny owned Node process started/stopped');

  await control('observation/restore'); await toolbar.getByRole('listitem', { name: 'ExtranetApi: Запущено по реестру', exact: true }).waitFor();
  await shot('final-wide');
  const geometry = async label => {
    const result = await toolbar.evaluate(node => ({ width: innerWidth, overflow: document.documentElement.scrollWidth > innerWidth + 1 || node.scrollWidth > node.clientWidth + 1,
      sizes: [...node.shadowRoot.querySelectorAll('button,strong,.component-label')].map(element => getComputedStyle(element).fontSize) }));
    assert(!result.overflow); assert(result.sizes.every(size => parseFloat(size) >= 14)); layouts.push({ label, ...result });
  };
  await geometry('wide');
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 950 } });
  await page.waitForFunction(() => innerWidth < 700); await geometry('narrow'); await toolbar.scrollIntoViewIfNeeded(); await shot('final-narrow');
  await page.goto(`${base}/projects/${projectId}`, { waitUntil: 'domcontentloaded' });
  await summary.getByRole('listitem', { name: 'ExtranetApi: Запущено по реестру', exact: true }).waitFor(); await shot('list-narrow');
  assert.deepEqual(errors, []); assert.deepEqual(refused, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, chromeMode: process.env.PROJECT_CONTENT_CHROME_MODE, disableGpu, installed: false, actualAdapterAndLibrary: true, realServiceManagementStarted: false, checks, layouts, errors, refused, posts }, null, 2));
  console.log('PASS observations before management/actual SM library/Chrome/legacy controls: ' + output);
} catch (error) {
  const page = browser.contexts()[0]?.pages()[0]; await page?.screenshot({ path: join(output, 'failure.png'), fullPage: true }).catch(() => {});
  const widgets = await page?.evaluate(() => {
    const find = root => [...root.querySelectorAll('*')].flatMap(node => [node, ...(node.shadowRoot ? find(node.shadowRoot) : [])]);
    return find(document).filter(node => ['tg-application-launch', 'tg-application-launch-summary'].includes(node.localName)).map(node => ({ element: node.localName, context: node.context, state: node.state, readError: node.readError, observations: node.observations.values.map(source => ({ value: source.value, error: source.error })) }));
  }).catch(() => null);
  await writeFile(join(output, 'failure.json'), JSON.stringify({ message: error.message, chromeMode: process.env.PROJECT_CONTENT_CHROME_MODE, disableGpu, errors, refused, posts, checks, widgets }, null, 2)); throw error;
} finally {
  release(); await control('observation/unlock').catch(() => {});
  const current = await state().catch(() => ({ services: [] }));
  for (const service of current.services.filter(service => service.canStop && service.instanceId)) await fetch(endpoint + '/components/stop', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ directory, component: service.name, expectedInstanceId: service.instanceId }) }).catch(() => {});
  await ownedChrome.close();
}
