import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join, sep } from 'node:path';
import { pathToFileURL } from 'node:url';
import { sameNavigationUrl } from './navigation-url.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [base, projectId, repository, directory, folder] = process.argv.slice(2), output = resolve(folder);
for (const path of [repository, directory]) assert(resolve(path).startsWith(output + sep), 'Only isolated fixture directories');
await mkdir(output, { recursive: true });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? 'C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/sidebar-concept-browser-82d47/node_modules/playwright/index.mjs'));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null }), page = await context.newPage();
page.setDefaultTimeout(30000);
const checks = [], writes = [], imports = [], errors = [], routeTransitions = [], failedRequests = [];
page.on('requestfailed', request => failedRequests.push({ url: request.url(), error: request.failure()?.errorText }));
page.on('pageerror', error => errors.push(error.message));
page.on('request', request => {
  const path = new URL(request.url()).pathname;
  if (path.includes('/assets/')) imports.push(path);
  if (request.method() !== 'GET' && path.startsWith('/api/')) writes.push(path);
});
await context.route('**/*', route => new URL(route.request().url()).origin === new URL(base).origin ? route.continue() : route.abort());
const projectRoute = `/projects/${projectId}`;
const projectTab = element => `${projectRoute}/extensions/fixture-surfaces/${element}`;
const worktreeRoute = (path = directory, tab = 'work') => `${projectRoute}/worktree?${new URLSearchParams({ directory: path, tab })}`;
const first = page.locator('tg-fixture-project-first'), second = page.locator('tg-fixture-project-second');
const fast = page.locator('tg-fixture-panel-fast'), slow = page.locator('tg-fixture-panel-slow'), failed = page.locator('tg-fixture-panel-error');
const editor = node => node.getByRole('textbox', { name: 'Черновик расширения', exact: true });
const panel = name => page.getByRole('region', { name, exact: true });
const readContext = node => node.evaluate(element => element.context);
let releaseSlow, holdSlow = false;
let slowGate = Promise.resolve();
await context.route('**/fixture-surfaces/assets/ui/panel-slow.js*', async route => {
  if (holdSlow) await slowGate;
  await route.continue();
});
let failImport = true;
await context.route('**/fixture-surfaces/assets/ui/panel-error.js*', route => failImport ? route.abort() : route.continue());
let failProjectImport = true;
await context.route('**/fixture-surfaces/assets/ui/project-first.js*', route => failProjectImport ? route.abort() : route.continue());
let holdTab = false, releaseTab;
let tabGate = Promise.resolve();
await context.route('**/fixture-surfaces/assets/ui/tab.js*', async route => { if (holdTab) await tabGate; await route.continue(); });
let availabilityMode = 'pass', releaseAvailability;
let availabilityGate = Promise.resolve();
const availabilityUrl = `**/api/plugins/projects/${projectId}`;
await context.route(availabilityUrl, async route => {
  if (availabilityMode === 'pass') return route.continue();
  const response = await route.fetch();
  await availabilityGate;
  if (availabilityMode === 'fail') return route.fulfill({ status: 503, contentType: 'application/json', body: '{"error":"fixture availability read failed"}' });
  return route.fulfill({ response });
});

async function availabilityRefresh() {
  const requested = page.waitForRequest(availabilityUrl);
  await page.evaluate(projectId => { const channel = new BroadcastChannel('todograph-project-plugins'); channel.postMessage(projectId); channel.close(); }, projectId);
  await requested;
}
async function preserveDuringBackgroundAvailability(node, slot, screenshot) {
  const draft = 'Не терять черновик при фоновой проверке доступности';
  await editor(node).fill(draft); await node.evaluate(element => element.retentionProbe = 'same-element');
  const stamp = slot.locator('[data-availability-updated-at]');
  const surfaceImports = () => imports.filter(path => path.includes('/fixture-surfaces/assets/')).length;
  const before = await stamp.getAttribute('data-availability-updated-at'), importsBefore = surfaceImports();
  assert(before, 'Successful availability read must show its actual timestamp');
  availabilityMode = 'hold'; availabilityGate = new Promise(resolve => releaseAvailability = resolve);
  await availabilityRefresh();
  assert.equal(await node.evaluate(element => element.retentionProbe), 'same-element', 'Delayed availability read replaced mounted DOM');
  assert.equal(await editor(node).inputValue(), draft);
  assert.equal(await stamp.getAttribute('data-availability-updated-at'), before, 'Starting refresh advanced confirmed time');
  assert.equal(await slot.getByRole('status', { name: 'Загрузка плагинов проекта', exact: true }).count(), 0, 'Background refresh flashed primary loading');
  await editor(node).focus();
  availabilityMode = 'fail'; releaseAvailability();
  await slot.getByRole('alert').filter({ hasText: 'Не удалось загрузить плагины проекта.' }).waitFor();
  assert.equal(await node.evaluate(element => element.retentionProbe), 'same-element', 'Failed availability read replaced mounted DOM');
  assert.equal(await editor(node).inputValue(), draft);
  assert.equal(await stamp.getAttribute('data-availability-updated-at'), before, 'Failed refresh advanced confirmed time');
  assert.equal(surfaceImports(), importsBefore, 'Unknown availability admitted a new UI import');
  await page.screenshot({ path: join(output, screenshot + '.png') });
  availabilityMode = 'pass';
  await slot.getByRole('button', { name: 'Повторить загрузку плагинов', exact: true }).click();
  await slot.getByRole('alert').filter({ hasText: 'Не удалось загрузить плагины проекта.' }).waitFor({ state: 'hidden' });
  await page.waitForFunction(before => [...document.querySelectorAll('[data-availability-updated-at]')].some(node => Number(node.getAttribute('data-availability-updated-at')) > Number(before)), before);
  assert.equal(await node.evaluate(element => element.retentionProbe), 'same-element', 'Successful refresh replaced unchanged mounted DOM');
  assert.equal(await editor(node).inputValue(), draft);
  assert(Number(await stamp.getAttribute('data-availability-updated-at')) >= Number(before));
  checks.push({ name: screenshot, delayedAndFailedAvailabilityPreserved: true, timestampUnchangedOnFailure: true, noUnknownImports: true });
}

async function navigateInApp(url) {
  // Browser history navigation exercises Angular's existing route/query subscription,
  // rather than accessing Angular internals or reloading the document.
  const expected = new URL(url, base).href, transition = { before: page.url(), expected, waitUntil: 'domcontentloaded' };
  routeTransitions.push(transition);
  await page.evaluate(url => { history.pushState(null, '', url); dispatchEvent(new PopStateEvent('popstate', { state: null })); }, url);
  transition.afterHistoryUpdate = page.url();
  // Angular normalizes query encoding (e.g. D%3A/+ to D:/%20). Compare every
  // decoded value, not URL bytes. Do not wait for global `load`: a sibling module
  // is deliberately held pending while this same-document route is exercised.
  await page.waitForURL(actual => sameNavigationUrl(actual.href, expected), { waitUntil: 'domcontentloaded' });
  transition.matched = page.url();
}
async function stableContributionOrder(name) {
  const order = await page.evaluate(() => ({
    tabs: [...document.querySelectorAll('.workspace-tabs button')].map(node => node.getAttribute('aria-label')).filter(label => ['Вкладка другого проверочного пакета', 'Вторая вкладка рядом с панелями', 'Вкладка рядом с панелями'].includes(label)),
    panels: [...document.querySelectorAll('.worktree-panel')].map(node => node.getAttribute('aria-label')).filter(label => ['Панель с повторной загрузкой', 'Быстрая панель рабочей копии', 'Независимая медленная панель с длинным русским названием'].includes(label)),
    pages: [...document.querySelectorAll('.main-nav a')].map(node => node.getAttribute('href')).filter(href => ['/extensions/fixture-global-surface', '/extensions/fixture-z-global-surface'].includes(href))
  }));
  assert.deepEqual(order.tabs, ['Вкладка другого проверочного пакета', 'Вторая вкладка рядом с панелями', 'Вкладка рядом с панелями']);
  assert.deepEqual(order.panels, ['Панель с повторной загрузкой', 'Быстрая панель рабочей копии', 'Независимая медленная панель с длинным русским названием']);
  assert.deepEqual(order.pages, ['/extensions/fixture-global-surface', '/extensions/fixture-z-global-surface']);
  checks.push({ name, order });
}
async function geometry(name, companion) {
  const result = await page.evaluate(() => {
    const visible = selector => [...document.querySelectorAll(selector)].filter(node => node.getClientRects().length);
    const main = document.querySelector('.workspace-main')?.getBoundingClientRect(), aside = document.querySelector('.worktree-panels')?.getBoundingClientRect();
    return { width: innerWidth, rootSize: getComputedStyle(document.documentElement).fontSize,
      overflow: document.documentElement.scrollWidth > innerWidth + 1,
      sizes: visible('.project-tabs a,.workspace-tabs button,.worktree-panel h2').map(node => parseFloat(getComputedStyle(node).fontSize)),
      clipped: visible('.project-tabs a,.workspace-tabs button,.worktree-panel h2').filter(node => node.scrollWidth > node.clientWidth + 2).map(node => node.textContent),
      companion: main && aside ? { mainRight: main.right, mainBottom: main.bottom, asideLeft: aside.left, asideTop: aside.top } : null };
  });
  assert.equal(result.overflow, false); assert.deepEqual(result.clipped, []); assert(result.sizes.every(size => size >= 14));
  if (companion === 'side') assert(result.companion.asideLeft >= result.companion.mainRight - 1, 'Panels must be beside, not above chat');
  if (companion === 'below') assert(result.companion.asideTop >= result.companion.mainBottom - 1, 'Narrow panels must follow the main content');
  checks.push({ name, ...result }); await page.screenshot({ path: join(output, name + '.png') });
}
async function composerReachable(name) {
  const composer = page.locator('app-plugin-slot[slot="development.dialog"] textarea');
  await composer.waitFor(); await composer.scrollIntoViewIfNeeded();
  const result = await composer.evaluate(node => { const box = node.getBoundingClientRect(); return { top: box.top, bottom: box.bottom, height: box.height, viewport: innerHeight, font: parseFloat(getComputedStyle(node).fontSize) }; });
  assert(result.height > 20 && result.bottom <= result.viewport + 1 && result.top >= 0, 'Chat composer must remain reachable');
  assert(result.font >= 16); checks.push({ name, composer: result });
  await page.screenshot({ path: join(output, name + '.png') });
}
async function setEnabled(enabled) {
  const response = await page.request.post(base + `/api/plugins/projects/${projectId}/fixture-surfaces/enabled`, { data: { enabled } }); assert(response.ok());
  await page.evaluate(projectId => { const channel = new BroadcastChannel('todograph-project-plugins'); channel.postMessage(projectId); channel.close(); }, projectId);
}

try {
  availabilityMode = 'fail';
  await page.goto(base + projectRoute);
  await page.locator('app-project-navigation').getByRole('alert').filter({ hasText: 'Не удалось загрузить плагины проекта.' }).waitFor();
  assert.equal(imports.filter(path => path.includes('/fixture-surfaces/assets/')).length, 0, 'Failed first availability read imported project surfaces');
  availabilityMode = 'pass';
  await page.getByRole('button', { name: 'Повторить загрузку разделов', exact: true }).click();
  const nav = page.getByRole('navigation', { name: 'Разделы проекта', exact: true });
  await nav.getByRole('link', { name: 'Обзор проектного расширения', exact: true }).click();
  await page.getByRole('alert').filter({ hasText: 'не загрузился' }).waitFor();
  failProjectImport = false; await page.getByRole('button', { name: 'Повторить загрузку интерфейса', exact: true }).click();
  await editor(first).fill('Проектный черновик');
  assert.equal(page.url(), base + projectTab('tg-fixture-project-first'));
  let scope = await readContext(first); assert.equal(scope.projectId, projectId); assert.equal(scope.directory, repository); assert.equal(scope.active, true); assert(Number.isSafeInteger(scope.epoch));
  await nav.getByRole('link', { name: 'Длинное русское название дополнительного раздела проекта для проверки переносов', exact: true }).click();
  await editor(second).waitFor(); assert.equal(await first.count(), 0, 'Project route navigation must unmount prior content');
  assert.deepEqual(await nav.locator('a').evaluateAll(nodes => nodes.filter(node => node.getAttribute('href')?.includes('/extensions/fixture-surfaces/')).map(node => node.getAttribute('href'))), [projectTab('tg-fixture-project-first'), projectTab('tg-fixture-project-second')], 'Project tabs ignored ordinal order ties');
  const breadcrumbs = page.getByRole('navigation', { name: 'Хлебные крошки', exact: true });
  await breadcrumbs.getByText('Длинное русское название дополнительного раздела проекта для проверки переносов', { exact: true }).waitFor();
  assert.equal(await breadcrumbs.getByRole('link', { name: 'Проект проверочных расширений', exact: true }).getAttribute('href'), projectRoute);
  assert.equal(await page.locator('.app-shell.project-workspace').count(), 1, 'Project route classification lost the project layout');
  assert(await page.evaluate(() => fixtureSurfaceEvents.some(item => item.kind === 'unmount' && item.element === 'tg-fixture-project-first')));
  await geometry('extension-project-wide');
  const remembered = await page.evaluate(() => localStorage.getItem('todograph.project-navigation.v1')); assert.equal(remembered, new URL(page.url()).pathname);
  await page.getByRole('link', { name: 'Плагины', exact: true }).first().click();
  await page.getByRole('link', { name: 'Проекты', exact: true }).first().click();
  await editor(second).waitFor(); assert.equal(page.url(), base + projectTab('tg-fixture-project-second'), 'Project resume lost extension route');
  await preserveDuringBackgroundAvailability(second, page.locator('app-plugin-slot[slot="project.tab"]'), 'extension-project-stale');
  await setEnabled(false); await page.getByRole('alert').filter({ hasText: 'отключён' }).waitFor();
  assert.equal(await second.count(), 0); assert.equal(page.url(), base + projectTab('tg-fixture-project-second'), 'Disable must not silently change selected route');
  await setEnabled(true); await editor(second).waitFor();
  await page.goto(base + `${projectRoute}/extensions/fixture-foreign-surfaces/tg-fixture-foreign-project`);
  await page.getByRole('alert').filter({ hasText: 'принадлежность' }).waitFor(); assert.equal(await page.locator('tg-fixture-foreign-project').count(), 0);
  await page.goto(base + '/extensions/fixture-global-surface'); await editor(page.locator('tg-fixture-global-page')).waitFor();
  assert.equal((await readContext(page.locator('tg-fixture-global-page'))).application, true);
  await page.goto(base + '/extensions/fixture-foreign-surfaces'); await page.getByRole('heading', { name: 'Плагин недоступен', exact: true }).waitFor(); assert.equal(await page.locator('tg-fixture-foreign-page').count(), 0);
  holdSlow = true; slowGate = new Promise(resolve => releaseSlow = resolve);
  const requested = page.waitForRequest('**/fixture-surfaces/assets/ui/panel-slow.js*');
  await page.goto(base + worktreeRoute(), { waitUntil: 'domcontentloaded' }); await requested; await editor(fast).fill('Независимый черновик панели');
  assert.equal(await page.locator('app-worktree-review').count(), 0, 'Host still mounts the retired review composition');
  assert.equal(await page.locator('app-plugin-slot[slot="worktree.remarks"]').count(), 0, 'Host still integrates a concrete source composition');
  await panel('Независимая медленная панель с длинным русским названием').getByRole('status', { name: 'Загрузка интерфейса плагина', exact: true }).waitFor();
  await panel('Панель с повторной загрузкой').getByRole('alert').filter({ hasText: 'не загрузился' }).waitFor();
  await geometry('extension-panels-independent-loading', 'side');
  // A query-only worktree transition while an import is pending must reject the old context.
  await navigateInApp(worktreeRoute(repository));
  await page.waitForFunction(path => document.querySelector('tg-fixture-panel-fast')?.context.directory === path, repository);
  assert.equal(await editor(fast).inputValue(), '', 'Fixture must not carry drafts into another worktree');
  await navigateInApp(projectTab('tg-fixture-project-second')); await editor(second).waitFor();
  holdSlow = false; releaseSlow();
  await page.waitForFunction(() => !!customElements.get('tg-fixture-panel-slow'));
  assert.equal(await slow.count(), 0, 'Late import mounted a panel after route unmount');
  assert.equal(await page.evaluate(() => fixtureSurfaceEvents.some(item => item.kind === 'mount' && item.element === 'tg-fixture-panel-slow')), false);
  await navigateInApp(worktreeRoute(repository)); await editor(slow).waitFor();
  scope = await readContext(slow); assert.equal(scope.directory, repository); assert.equal(scope.active, true);
  assert.equal(await page.evaluate(directory => fixtureSurfaceEvents.some(item => item.kind === 'context' && item.element === 'tg-fixture-panel-slow' && item.directory === directory), directory), false, 'Late import received an obsolete directory');
  await editor(fast).fill('Не терять при retry соседа');
  failImport = false; await panel('Панель с повторной загрузкой').getByRole('button', { name: 'Повторить загрузку интерфейса', exact: true }).click(); await editor(failed).waitFor();
  assert.equal(await editor(fast).inputValue(), 'Не терять при retry соседа');
  await preserveDuringBackgroundAvailability(fast, panel('Быстрая панель рабочей копии').locator('app-plugin-slot'), 'extension-panels-stale');
  // No built-in mapping: an arbitrary UI-only package declares this URL alias.
  // Delay both availability and its entry; neither delay may drop the requested alias or reorder tabs.
  const aliasRoute = worktreeRoute(repository, 'compat-view') + '&fixtureSelection=unchanged#fixture-anchor';
  holdTab = true; tabGate = new Promise(resolve => releaseTab = resolve);
  availabilityMode = 'hold'; availabilityGate = new Promise(resolve => releaseAvailability = resolve);
  const aliasRead = page.waitForRequest(availabilityUrl);
  await page.goto(base + aliasRoute, { waitUntil: 'domcontentloaded' }); await aliasRead;
  await page.getByRole('status', { name: 'Загрузка вкладок плагинов', exact: true }).waitFor();
  assert.equal(new URL(page.url()).searchParams.get('tab'), 'compat-view');
  assert.equal(await page.getByRole('button', { name: 'Работа и процессы — Чат разработки', exact: false }).getAttribute('aria-pressed'), 'false');
  availabilityMode = 'pass'; releaseAvailability();
  await page.locator('app-plugin-slot[slot="worktree.tab"]').getByRole('status', { name: 'Загрузка интерфейса плагина', exact: true }).waitFor();
  await stableContributionOrder('extension-order-before-delayed-tab-import');
  holdTab = false; releaseTab();
  await editor(page.locator('tg-fixture-surface-tab')).waitFor();
  assert.equal(await page.getByRole('button', { name: 'Вкладка рядом с панелями', exact: true }).getAttribute('aria-pressed'), 'true');
  assert((await page.locator('tg-fixture-surface-tab .navigation').textContent()).includes('fixtureSelection=unchanged'), 'Generic URL data was not preserved for plugin-owned navigation');
  assert.equal(new URL(page.url()).hash, '#fixture-anchor');
  await stableContributionOrder('extension-order-after-delayed-tab-import');
  await page.reload(); await editor(page.locator('tg-fixture-surface-tab')).waitFor();
  assert.equal(new URL(page.url()).searchParams.get('tab'), 'compat-view', 'Reload rewrote or lost the requested alias');
  await page.getByRole('link', { name: 'Worktree репозитория', exact: true }).click();
  await page.waitForURL(base + projectRoute);
  await page.goBack(); await editor(page.locator('tg-fixture-surface-tab')).waitFor();
  assert.equal(new URL(page.url()).searchParams.get('tab'), 'compat-view', 'Back navigation lost alias resolution');
  await page.goForward(); await page.waitForURL(base + projectRoute);
  await page.goBack(); await editor(page.locator('tg-fixture-surface-tab')).waitFor();
  await navigateInApp(worktreeRoute(repository, 'missing-view'));
  await page.getByRole('alert').filter({ hasText: 'Вкладка плагина недоступна.' }).waitFor();
  assert.equal(new URL(page.url()).searchParams.get('tab'), 'missing-view', 'Unknown alias silently fell back');
  await navigateInApp(aliasRoute); await editor(page.locator('tg-fixture-surface-tab')).waitFor();
  await setEnabled(false); await page.getByRole('alert').filter({ hasText: 'Плагин отключён для этого проекта.' }).waitFor();
  assert.equal(await page.locator('tg-fixture-surface-tab').count(), 0);
  assert.equal(new URL(page.url()).searchParams.get('tab'), 'compat-view', 'Disabled alias silently selected another section');
  await setEnabled(true); await editor(page.locator('tg-fixture-surface-tab')).waitFor();
  await stableContributionOrder('extension-order-after-reenable');
  await page.getByRole('button', { name: 'Вкладка рядом с панелями', exact: true }).click();
  assert.equal(new URL(page.url()).hash, '#fixture-anchor', 'Host tab selection discarded plugin-owned URL fragment');
  await editor(page.locator('tg-fixture-surface-tab')).fill('Черновик вкладки worktree');
  assert(await fast.isVisible(), 'Panels must remain visible on a plugin tab');
  for (const name of ['Изменения', 'Вторая вкладка рядом с панелями']) {
    await page.getByRole('button', { name, exact: true }).first().click();
    assert(await fast.isVisible(), 'Panels must remain visible independently of selected host/plugin section');
  }
  await page.getByRole('button', { name: 'Работа и процессы — Чат разработки', exact: false }).click();
  await page.getByRole('button', { name: 'Вкладка рядом с панелями', exact: true }).click();
  assert.equal(await editor(page.locator('tg-fixture-surface-tab')).inputValue(), 'Черновик вкладки worktree', 'Companion layout must retain existing worktree tab drafts');
  await page.getByRole('button', { name: 'Работа и процессы — Чат разработки', exact: false }).click();
  await editor(fast).fill('Черновик источника навигации');
  const historyBeforeNavigation = await page.evaluate(() => history.length);
  await fast.getByRole('button', { name: 'Открыть вкладку расширения', exact: true }).click();
  await page.waitForURL(url => url.searchParams.get('tab') === 'fixture-review');
  assert.equal(await fast.locator('.navigation-result').textContent(), 'accepted');
  assert.equal(new URL(page.url()).searchParams.get('directory'), repository);
  assert.equal(new URL(page.url()).searchParams.get('fixtureSelection'), 'unchanged');
  assert.equal(new URL(page.url()).searchParams.get('fixtureAnchor'), 'from-source');
  assert.equal(new URL(page.url()).hash, '#fixture-target');
  assert.equal(await page.evaluate(() => history.length), historyBeforeNavigation + 1, 'Bubbled navigation must create exactly one router history entry');
  assert.equal(await editor(fast).inputValue(), 'Черновик источника навигации', 'Navigation discarded the independent source input');
  const navigationUrl = page.url();
  assert.equal(await fast.evaluate(node => node.requestNavigation({ slot:'worktree.tab', alias:'fixture-missing', query:{fixtureAnchor:'keep'} })), true, 'Supported but unavailable intent must be handled visibly');
  await page.locator('.navigation-notice').getByRole('link', { name: 'Настроить плагины проекта', exact: true }).waitFor();
  assert.equal(page.url(), navigationUrl); assert.equal(await editor(fast).inputValue(), 'Черновик источника навигации');
  assert.equal(await fast.evaluate(node => node.requestNavigation({ slot:'worktree.tab', alias:'fixture-review', query:{directory:'foreign'} })), false);
  assert.equal(await fast.evaluate(node => !node.dispatchEvent(new CustomEvent('pluginnavigate', { detail:{slot:'worktree.tab',alias:'fixture-review',query:{projectId:'foreign'}},cancelable:true,bubbles:true,composed:true }))), false, 'Host must reject a direct event that bypasses SDK validation');
  assert.equal(page.url(), navigationUrl);
  await navigateInApp(worktreeRoute(repository, 'global-view')); await editor(page.locator('tg-fixture-global-tab')).waitFor();
  assert.equal(await page.locator('tg-fixture-surface-tab').evaluate(node => node.requestNavigation({ slot:'worktree.tab',alias:'fixture-review' })), false, 'Hidden source must not gain a host navigation handler');
  await setEnabled(false); await fast.waitFor({ state: 'detached' }); await editor(page.locator('tg-fixture-global-tab')).waitFor();
  await editor(page.locator('tg-fixture-global-tab')).fill('Сохранить ввод при выключенной цели');
  const disabledNavigationUrl = page.url();
  assert.equal(await page.locator('tg-fixture-global-tab').evaluate(node => node.requestNavigation({slot:'worktree.tab',alias:'fixture-review'})), true);
  await page.locator('.navigation-notice').filter({hasText:'Плагин отключён для этого проекта.'}).waitFor();
  assert.equal(page.url(), disabledNavigationUrl); assert.equal(await editor(page.locator('tg-fixture-global-tab')).inputValue(), 'Сохранить ввод при выключенной цели');
  await setEnabled(true); await editor(fast).waitFor();
  await page.getByRole('button', { name: 'Работа и процессы — Чат разработки', exact: false }).click();
  await geometry('extension-panels-wide', 'side'); await composerReachable('extension-composer-wide');
  const mounts = await page.evaluate(() => fixtureSurfaceEvents.filter(item => item.kind === 'mount' && item.element === 'tg-fixture-panel-fast').length);
  await setEnabled(false); await fast.waitFor({ state: 'detached' }); assert.equal(await page.locator('.worktree-panels').count(), 0, 'No empty companion area after disable');
  assert(await page.evaluate(() => fixtureSurfaceEvents.filter(item => item.kind === 'unmount' && item.element === 'tg-fixture-panel-fast').length > 0));
  await setEnabled(true); await editor(fast).waitFor();
  assert((await page.evaluate(() => fixtureSurfaceEvents.filter(item => item.kind === 'mount' && item.element === 'tg-fixture-panel-fast').length)) > mounts);
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 920 } }); await page.waitForFunction(() => innerWidth < 650);
  await setEnabled(false); await fast.waitFor({ state: 'detached' });
  assert.equal(await page.locator('app-worktree-page').evaluate(element => getComputedStyle(element).overflowY), 'hidden', 'No-panel narrow chat changed its existing scrolling mode');
  await setEnabled(true); await editor(fast).waitFor();
  await geometry('extension-panels-narrow', 'below'); await composerReachable('extension-composer-narrow');
  await page.evaluate(() => document.documentElement.style.fontSize = '125%');
  await geometry('extension-panels-narrow-125', 'below'); await composerReachable('extension-composer-narrow-125');
  const detachedSource = await fast.elementHandle();
  await navigateInApp(projectTab('tg-fixture-project-second')); await editor(second).waitFor();
  assert.equal(await detachedSource.evaluate(node => node.requestNavigation({slot:'worktree.tab',alias:'fixture-review'})), false, 'Detached source must not navigate after unmount');
  await geometry('extension-project-narrow-125');
  await nav.getByRole('link', { name: 'Обзор проектного расширения', exact: true }).click(); await editor(first).waitFor();
  assert.equal(await editor(first).inputValue(), '', 'Project routes do not promise retained DOM drafts');
  assert.equal(await fast.count(), 0); assert(await page.evaluate(() => fixtureSurfaceEvents.some(item => item.kind === 'unmount' && item.element === 'tg-fixture-panel-slow')));
  assert.deepEqual(imports.filter(path => path.includes('fixture-foreign-surfaces')), [], 'Foreign contributions must never import JS');
  assert.deepEqual(writes, [], 'Route/mount/retry/navigation must not issue API writes (explicit fixture setup uses APIRequestContext)');
  assert.deepEqual(errors, []);
  await writeFile(join(output, 'extension-surfaces-result.json'), JSON.stringify({ passed: true, checks, routeTransitions, imports, writes, errors,
    projectRoute: true, resume: true, multipleContributions: true, ownerScope: true, globalPagePreserved: true,
    independentImports: true, failedImportRetry: true, pendingDirectoryTransition: true, disableUnmount: true, cleanup: true,
    genericAlias: true, aliasLateDiscovery: true, aliasBackForwardReload: true, unknownAlias: true, ordinalOrderTies: true,
    genericNavigation: true, nestedEventSingleHistory: true, sourceInputPreserved: true, protectedAddressRejected: true, disabledNavigation: true, hiddenAndUnmountedNavigationRejected: true }, null, 2));
  console.log('PASS extension surfaces visible Chrome. ' + output);
} catch (error) {
  let routeState = null, diagnosticError = null;
  try {
    routeState = await page.evaluate(() => ({
      href: location.href, pathname: location.pathname, query: [...new URL(location.href).searchParams], fragment: location.hash,
      readyState: document.readyState, historyState: history.state, historyLength: history.length,
      heading: document.querySelector('app-worktree-page h1,app-project-extension-page h1')?.textContent,
      tabs: [...document.querySelectorAll('.workspace-tabs button')].map(node => ({ text: node.textContent, label: node.getAttribute('aria-label'), pressed: node.getAttribute('aria-pressed'), disabled: node.disabled })),
      slots: [...document.querySelectorAll('app-plugin-slot')].map(slot => ({ slot: slot.getAttribute('slot'), hidden: slot.hidden,
        busy: slot.querySelector('.plugin-target')?.getAttribute('aria-busy'),
        mounted: [...slot.querySelectorAll('.plugin-target > *')].map(node => ({ element: node.localName, context: node.context,
          shadow: node.shadowRoot?.innerHTML, fixtureDrafts: [...(node.shadowRoot?.querySelectorAll('input[aria-label="Черновик расширения"]') ?? [])].map(input => input.value) })) })),
      events: (globalThis.fixtureSurfaceEvents ?? []).slice(-200),
    }));
  } catch (diagnostic) { diagnosticError = diagnostic.message; }
  const artifactResults = await Promise.allSettled([
    page.screenshot({ path: join(output, 'extension-surfaces-failure.png') }),
    page.content().then(html => writeFile(join(output, 'extension-surfaces-failure.html'), html)),
  ]);
  await writeFile(join(output, 'extension-surfaces-failure.json'), JSON.stringify({ error: error.message, stack: error.stack,
    actualUrl: page.url(), routeTransitions, routeState, diagnosticError,
    artifactErrors: artifactResults.filter(result => result.status === 'rejected').map(result => String(result.reason)), checks, imports, failedRequests, writes, errors }, null, 2));
  throw error;
} finally { releaseSlow?.(); releaseAvailability?.(); releaseTab?.(); await browser.close(); }
