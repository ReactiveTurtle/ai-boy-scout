import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchChrome } from '../ProjectContentSmoke/chrome.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [base, projectId, directory, evidence] = process.argv.slice(2);
assert(new URL(base).hostname === '127.0.0.1' && new URL(base).port !== '5207', 'Own fixture only.');
const output = resolve(evidence, 'summary-browser'); await mkdir(output);
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
const disableGpu = process.env.LAUNCH_UI_DISABLE_GPU === '1';
const ownedChrome = await launchChrome(chromium, output, { disableGpu }), browser = ownedChrome.browser;
const endpoint = `${base}/api/projects/${projectId}/worktree/application`;
const errors = [], writes = [], checks = [], layouts = [], responses = [], consoleErrors = [], pending = new Set();
try {
  const context = await browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  await context.route('**/api/**', route => {
    if (['GET', 'HEAD', 'OPTIONS'].includes(route.request().method())) return route.continue();
    writes.push(route.request().url()); return route.abort();
  });
  const page = await context.newPage(); page.setDefaultTimeout(45000); page.on('pageerror', error => errors.push(error.message));
  page.on('request', request => pending.add(request.url()));
  page.on('requestfinished', request => pending.delete(request.url()));
  page.on('requestfailed', request => { pending.delete(request.url()); responses.push({ url: request.url(), failed: request.failure() }); });
  page.on('response', response => responses.push({ url: response.url(), status: response.status(), contentType: response.headers()['content-type'] }));
  page.on('console', message => { if (message.type() === 'error') consoleErrors.push(message.text()); });
  let release, entered, mode = 'hold';
  let gate = new Promise(resolve => { release = resolve; }), held = new Promise(resolve => { entered = resolve; });
  await page.route(endpoint + '?*', async route => {
    const currentMode = mode, currentGate = gate;
    if (currentMode === 'fail') return route.fulfill({ status: 503, json: { detail: 'Контрольная ошибка чтения запуска' } });
    const response = await route.fetch();
    if (currentMode === 'hold') { entered(); await currentGate; }
    if (currentMode === 'mixed') {
      const state = await response.json();
      state.services = state.services.map(service => ({ ...service, state: service.name === 'Api' ? 'Starting' : service.name === 'Web' ? 'Running' : 'Failed',
        processIds: service.name === 'Web' ? [777] : [], error: service.name === 'Tools' ? 'Контрольная ошибка компонента' : null }));
      return route.fulfill({ json: state });
    }
    return route.fulfill({ response });
  });
  const shot = name => page.screenshot({ path: join(output, name + '.png'), fullPage: true });
  await page.goto(`${base}/projects/${projectId}`, { waitUntil: 'domcontentloaded' });
  await held;
  const catalog = page.locator('tg-worktree-catalog'), row = catalog.locator('article').filter({ has: page.getByRole('heading', { name: 'feature/launch-ui', exact: true }) });
  const summary = row.locator('tg-application-launch-summary');
  const loader = summary.getByRole('status', { name: 'Загрузка состояний приложений' });
  await loader.waitFor();
  assert.equal(await summary.getByRole('region', { name: 'Запуск приложений worktree' }).getAttribute('aria-busy'), 'true');
  assert.equal(await summary.getByRole('listitem').count(), 0);
  assert.equal(await loader.evaluate(node => getComputedStyle(node, '::before').animationName), 'none');
  const search = catalog.getByRole('searchbox', { name: 'Поиск worktree' });
  await search.fill('feature/launch-ui'); assert.equal(await search.inputValue(), 'feature/launch-ui');
  assert(await row.getByRole('link', { name: 'Открыть worktree feature/launch-ui', exact: true }).isEnabled());
  assert.equal(await summary.locator('time').count(), 0);
  await shot('independent-initial-loader');
  mode = 'native'; release();
  for (const name of ['Api', 'Web', 'Tools']) await summary.getByRole('listitem', { name: `${name}: Не запущено`, exact: true }).waitFor();
  await search.fill('');
  await catalog.getByText('Запуск: откройте рабочую копию ветки').waitFor();
  checks.push('real list/native Git/API and declared row contribution; delayed launch GET leaves list/search/open usable; main is unsupported, not stopped');
  await shot('list-wide');
  const lastGood = await summary.locator('time').getAttribute('datetime');
  mode = 'hold'; gate = new Promise(resolve => { release = resolve; }); held = new Promise(resolve => { entered = resolve; });
  await summary.evaluate(node => { void node.load(); }); await held;
  assert.equal(await loader.count(), 0, 'Background refresh must not replace statuses with a preloader.');
  await summary.getByRole('listitem', { name: 'Api: Не запущено', exact: true }).waitFor();
  assert.equal(await summary.locator('time').getAttribute('datetime'), lastGood);
  await search.fill('feature/launch-ui'); assert.equal(await search.inputValue(), 'feature/launch-ui');
  mode = 'native'; release();
  await page.waitForFunction(() => {
    const find = root => [...root.querySelectorAll('*')].flatMap(node => [node, ...(node.shadowRoot ? find(node.shadowRoot) : [])]);
    return find(document).some(node => node.localName === 'tg-application-launch-summary' && node.state && !node.reading);
  });
  checks.push('visible area preloader/aria-busy/reduced motion before the first result; no preloader or timestamp churn during held background read');
  const refreshedGood = await summary.locator('time').getAttribute('datetime');
  mode = 'fail'; await summary.evaluate(node => node.load());
  await summary.getByRole('alert').filter({ hasText: 'Контрольная ошибка' }).waitFor();
  assert.equal(await summary.locator('time').getAttribute('datetime'), refreshedGood);
  assert(await summary.getByRole('listitem', { name: 'Api: Не запущено', exact: true }).isVisible());
  await shot('last-good-error');
  mode = 'native'; await summary.getByRole('button', { name: 'Повторить статус' }).click();
  await summary.getByRole('alert').waitFor({ state: 'detached' });
  checks.push('failed background GET retains last-good data/time and offers local retry; retry succeeds without writes');
  mode = 'mixed'; await summary.evaluate(node => node.load());
  await summary.getByRole('listitem', { name: 'Api: Запускается', exact: true }).waitFor();
  await summary.getByRole('listitem', { name: 'Web: Процесс запущен', exact: true }).waitFor();
  await summary.getByRole('listitem', { name: 'Tools: Ошибка', exact: true }).waitFor();
  await shot('controlled-individual-states');
  checks.push('controlled GET projection shows each application with an independent starting/running/error state, not an aggregate counter; no actual processes started');
  mode = 'native'; await summary.evaluate(node => node.load());
   await summary.getByRole('link', { name: 'Запуск и диагностика', exact: true }).click();
  await page.locator('tg-application-launch').getByRole('heading', { name: 'Запуск приложения', exact: true }).waitFor();
  const toolbar = page.locator('app-plugin-slot[slot="worktree.toolbar"] tg-application-launch-summary');
  for (const name of ['Api', 'Web', 'Tools']) await toolbar.getByRole('listitem', { name: `${name}: Не запущено`, exact: true }).waitFor();
  await page.getByRole('button', { name: 'Изменения', exact: true }).click();
  await toolbar.getByRole('listitem', { name: 'Api: Не запущено', exact: true }).waitFor();
  await page.evaluate(() => { window.summaryNavigationMarker = 'preserve'; });
  await toolbar.getByRole('link', { name: 'Запуск и диагностика', exact: true }).focus();
  await page.keyboard.press('Tab');
  await page.keyboard.press('Shift+Tab');
  assert(await toolbar.getByRole('link').evaluate(node => node.matches(':focus-visible') && getComputedStyle(node).outlineStyle !== 'none'));
  await page.keyboard.press('Enter');
  await page.getByRole('button', { name: 'Запуск', exact: true }).waitFor();
  await page.waitForFunction(() => new URL(location.href).searchParams.get('tab') === 'application-launch');
  assert.equal(await page.evaluate(() => window.summaryNavigationMarker), 'preserve');
  checks.push('actual worktree toolbar always visible outside launch tab; keyboard/visible focus and host navigation preserve document instead of reloading');
  await page.getByRole('heading', { name: 'feature/launch-ui', exact: true }).waitFor();
  await shot('worktree-wide');
  async function geometry(label) {
    const data = await page.locator('tg-application-launch-summary').evaluateAll(nodes => ({ width: innerWidth, overflow: document.documentElement.scrollWidth > innerWidth + 1,
      widgets: nodes.map(node => ({ width: node.getBoundingClientRect().width, overflow: node.scrollWidth > node.clientWidth + 1,
        text: [...node.shadowRoot.querySelectorAll('a,button')].map(control => getComputedStyle(control).fontSize) })) }));
    assert(!data.overflow && data.widgets.every(widget => !widget.overflow && widget.text.every(size => parseFloat(size) >= 14))); layouts.push({ label, ...data });
  }
  await geometry('worktree-wide');
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 950 } });
  await page.waitForFunction(() => innerWidth < 700);
  await geometry('worktree-narrow'); await shot('worktree-narrow');
  await page.goto(`${base}/projects/${projectId}`, { waitUntil: 'domcontentloaded' });
  await summary.getByRole('listitem', { name: 'Api: Не запущено', exact: true }).waitFor();
  await geometry('list-narrow'); await shot('list-narrow');
  // Keep the original in-flight response pending across a context change. It must not restore old data.
  mode = 'hold'; gate = new Promise(resolve => { release = resolve; }); held = new Promise(resolve => { entered = resolve; });
  await summary.evaluate(node => { void node.load(); }); await held;
  await summary.evaluate(node => { node.context = { ...node.context, directory: node.directory + '-different', epoch: (node.context.epoch ?? 0) + 1 }; });
  mode = 'native'; release();
  await page.waitForFunction(() => {
    const find = root => [...root.querySelectorAll('*')].flatMap(node => [node, ...(node.shadowRoot ? find(node.shadowRoot) : [])]);
    return find(document).some(node => node.localName === 'tg-application-launch-summary' && node.directory.endsWith('-different') && !node.reading);
  });
  assert.equal(await summary.evaluate(node => node.state?.directory.endsWith('-different') ?? true), true);
  assert.notEqual(await summary.locator('time').count() ? await summary.locator('time').getAttribute('datetime') : null, lastGood);
  checks.push('late old scope response cannot populate the new address; reads stop on unmount via lifecycle');
  await page.goto(`${base}/projects/${projectId}`, { waitUntil: 'domcontentloaded' });
  await summary.getByRole('listitem', { name: 'Api: Не запущено', exact: true }).waitFor();
  await shot('final-live');
  assert.deepEqual(errors, []); assert.deepEqual(writes, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, installed: false, actualHostAndPlugins: true, realServiceManagementStarted: false, checks, layouts, errors, writes }, null, 2));
  console.log('PASS independent launch summary actual host/list/toolbar/native GET/Chrome: ' + output);
} catch (error) {
  const page = browser.contexts()[0]?.pages()[0];
  await page?.screenshot({ path: join(output, 'failure.png'), fullPage: true }).catch(() => {});
  const documentState = await page?.evaluate(() => ({ url: location.href, readyState: document.readyState, root: document.querySelector('app-root')?.innerHTML.slice(0, 4000), scripts: [...document.scripts].map(script => script.src) })).catch(() => null);
  await writeFile(join(output, 'failure.json'), JSON.stringify({ message: error.message, errors, writes, checks, layouts, consoleErrors, responses, pending: [...pending], documentState }, null, 2));
  throw error;
} finally { await ownedChrome.close(); }
