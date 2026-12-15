import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchChrome } from './chrome.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const [base, first, second, empty, output] = process.argv.slice(2);
assert(base?.startsWith('http://127.0.0.1:') && first && second && empty && output, 'Pass the owned host fixture, project IDs and output.');
await mkdir(output, { recursive: true });
assert(process.env.PLAYWRIGHT_MODULE, 'Set PLAYWRIGHT_MODULE to an existing local Playwright index.mjs.');
const { chromium } = await import(pathToFileURL(resolve(process.env.PLAYWRIGHT_MODULE)));
const chrome = await launchChrome(chromium, output), browser = chrome.browser;
const errors = [], writes = [], checks = [], imports = [], responses = [];
const readPath = id => `/api/plugins/projects/${id}`;
const contentPath = id => `/projects/${id}/content`;
let initialRelease, refreshRelease, importRelease;
try {
  const context = await browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  await context.route('**/*', route => {
    const request = route.request(), url = new URL(request.url());
    if (url.origin !== base) return route.abort();
    if (!['GET', 'HEAD', 'OPTIONS'].includes(request.method())) { writes.push(request.url()); return route.abort(); }
    if (url.pathname.includes('/assets/')) imports.push(url.pathname);
    return route.continue();
  });
  const page = await context.newPage(); page.setDefaultTimeout(15000);
  page.on('pageerror', error => errors.push(error.message));
  page.on('response', response => responses.push({ url: response.url(), status: response.status(), contentType: response.headers()['content-type'] }));
  await page.bringToFront();
  await maximize();
  const initialGate = new Promise(resolve => initialRelease = resolve);
  const initialDelay = async route => { await initialGate; await route.continue(); };
  await page.route(base + readPath(first), initialDelay);
  // The initial availability request is deliberately held. Readiness is asserted below,
  // not inferred from a lifecycle event that can wait on this controlled loading state.
  await page.goto(base + contentPath(first), { waitUntil: 'commit' });
  const slot = page.locator('app-project-content-page app-plugin-slot');
  await slot.getByRole('status', { name: 'Загрузка плагинов проекта', exact: true }).waitFor();
  assert.equal(await page.locator('tg-screen-proof').count(), 0);
  assert.equal(await page.getByRole('status', { name: 'Представление проекта недоступно', exact: true }).count(), 0, 'Initial loading is not empty');
  assert(await page.getByRole('link', { name: 'Мастерская', exact: true }).isEnabled(), 'Independent host navigation must stay available');
  initialRelease(); await page.unrouteAll({ behavior: 'wait' });
  const heading = page.getByRole('heading', { name: 'Проверка плагинного экрана проекта', exact: true });
  await heading.waitFor();
  assert.equal(await page.evaluate(() => localStorage.getItem('todograph.project-navigation.v1')), contentPath(first), 'The host must remember the new project route');
  const draft = page.getByRole('textbox', { name: 'Черновик тестового плагина', exact: true });
  assert.deepEqual(await page.locator('tg-screen-proof').evaluate(node => node.context), { projectId: first, epoch: 1, active: true });
  assert.equal(await page.locator('app-project-navigation, app-repository-page').count(), 0, 'Host must not inject the legacy project heading/navigation/content');
  assert.equal(imports.some(path => path.includes('/foreign-screen/')), false, 'Foreign project UI was imported');
  await page.getByRole('button', { name: 'Плагины', exact: true }).click();
  await page.getByText('Плагины — тестовая область', { exact: true }).waitFor();
  await draft.fill('Сохранить этот черновик при обновлении');
  await page.evaluate(() => { window.originalScreen = document.querySelector('tg-screen-proof'); });
  const time = slot.locator('time'); const initialTime = await time.getAttribute('data-availability-updated-at');
  assert(Number(initialTime) > 0);
  await page.screenshot({ path: join(output, 'fixture-wide.png') });
  await narrow(); await geometry(); await page.screenshot({ path: join(output, 'fixture-narrow.png') }); await maximize();
  checks.push('Actual host catalogue, owned same-origin assets and Angular project.content route; no fake directory or legacy wrapper; visible fixture navigation; wide/narrow.');

  const refreshGate = new Promise(resolve => refreshRelease = resolve);
  const delayedRead = async route => { await refreshGate; await route.continue(); };
  await page.route(base + readPath(first), delayedRead);
  const refreshing = page.waitForRequest(base + readPath(first)); await broadcast(first); await refreshing;
  assert.equal(await slot.getByRole('status', { name: 'Загрузка плагинов проекта', exact: true }).count(), 0, 'A background read must not flash an initial loader');
  assert.equal(await draft.inputValue(), 'Сохранить этот черновик при обновлении');
  assert.equal(await time.getAttribute('data-availability-updated-at'), initialTime, 'Starting a read advanced the successful timestamp');
  await page.getByRole('button', { name: 'Worktree', exact: true }).click();
  refreshRelease(); await page.unrouteAll({ behavior: 'wait' });
  await page.waitForFunction(old => document.querySelector('app-project-content-page time')?.dataset.availabilityUpdatedAt !== old, initialTime);
  const goodTime = await time.getAttribute('data-availability-updated-at');
  const failRead = route => route.fulfill({ status: 503, json: { error: 'Owned read failure' } });
  await page.route(base + readPath(first), failRead); await broadcast(first);
  await slot.getByRole('alert').filter({ hasText: 'Не удалось загрузить плагины проекта.' }).waitFor();
  assert.equal(await draft.inputValue(), 'Сохранить этот черновик при обновлении');
  assert(await page.evaluate(() => document.querySelector('tg-screen-proof') === originalScreen), 'Failed refresh replaced the mounted screen');
  assert.equal(await time.getAttribute('data-availability-updated-at'), goodTime, 'Failed read advanced the successful timestamp');
  await page.screenshot({ path: join(output, 'fixture-refresh-error.png') });
  await page.unrouteAll({ behavior: 'wait' });
  await slot.getByRole('button', { name: 'Повторить загрузку плагинов', exact: true }).click();
  await page.waitForFunction(() => !document.querySelector('app-project-content-page [role="alert"]'));
  assert.equal(await draft.inputValue(), 'Сохранить этот черновик при обновлении');
  checks.push('Delayed/failed background availability preserves DOM, draft and last-success time; independent actions work; local retry recovers.');

  await setEnabled(first, 'screen-proof', false); await broadcast(first);
  await page.waitForFunction(() => !document.querySelector('tg-screen-proof'));
  await slot.getByText('Плагин отключён для этого проекта.', { exact: false }).waitFor();
  assert.equal(await page.locator('app-project-navigation, app-repository-page').count(), 0);
  assert.equal(await slot.getByRole('link', { name: 'Настроить плагины проекта', exact: true }).getAttribute('href'), `/projects/${first}/settings#plugins`);
  await page.screenshot({ path: join(output, 'fixture-disabled.png') });
  await setEnabled(first, 'screen-proof', true); await broadcast(first); await heading.waitFor();
  checks.push('Actual host setting disable removes its content without legacy fallback; visible existing settings link; re-enable mounts the owner.');

  // Reload clears the native module registry. Its delayed response must not mount the old project after SPA navigation.
  const importGate = new Promise(resolve => importRelease = resolve);
  const importStarted = page.waitForRequest(request => new URL(request.url()).pathname === '/api/plugins/screen-proof/assets/main.js');
  const delayImport = async route => { await importGate; await route.continue(); };
  await page.route('**/api/plugins/screen-proof/assets/main.js*', delayImport);
  await page.reload({ waitUntil: 'domcontentloaded' }); await importStarted;
  await navigate(second);
  await page.locator('tg-foreign-screen').waitFor();
  importRelease(); await page.unrouteAll({ behavior: 'wait' });
  await page.waitForFunction(() => !!customElements.get('tg-screen-proof'));
  assert.equal(await page.locator('tg-screen-proof').count(), 0, 'Late module import crossed project scope');
  assert.equal(await page.locator('tg-foreign-screen').evaluate(node => node.context.projectId), second);
  await navigate(first); await page.locator('tg-screen-proof').waitFor();
  assert.equal(await page.locator('tg-foreign-screen').count(), 0, 'Route reuse retained a foreign node');
  checks.push('Real delayed ESM import fences late mount after project navigation; reused Angular route updates scope and releases previous nodes.');

  await navigate(empty);
  const unavailable = page.getByRole('status', { name: 'Представление проекта недоступно', exact: true }); await unavailable.waitFor();
  assert.equal(await page.locator('tg-screen-proof, tg-foreign-screen').count(), 0);
  assert.equal(await unavailable.getByRole('link', { name: 'Плагины проекта', exact: true }).getAttribute('href'), `/projects/${empty}/settings#plugins`);
  assert.equal(await unavailable.getByRole('link', { name: 'Общий каталог плагинов', exact: true }).getAttribute('href'), '/plugins');
  await geometry(); await page.screenshot({ path: join(output, 'missing-owner-wide.png') });
  await narrow(); await geometry(); await page.screenshot({ path: join(output, 'missing-owner-narrow.png') }); await maximize();
  await unavailable.getByRole('link', { name: 'Плагины проекта', exact: true }).focus();
  await page.keyboard.press('Tab');
  assert(await unavailable.getByRole('link', { name: 'Общий каталог плагинов', exact: true }).evaluate(node => node.matches(':focus-visible')));
  checks.push('Missing owner is an explicit state with project/global recovery links and no automatic install/write; wide/narrow and keyboard focus.');
  await navigate(first); await page.locator('tg-screen-proof').waitFor();
  await page.evaluate(() => { window.finalScreen = document.querySelector('tg-screen-proof'); });
  await page.getByRole('link', { name: 'Плагины', exact: true }).click();
  await page.waitForURL(base + '/plugins', { waitUntil: 'commit' });
  await page.locator('app-project-content-page').waitFor({ state: 'detached' });
  assert.equal(await page.locator('app-project-content-page').count(), 0);
  assert.equal(await page.evaluate(() => finalScreen.isConnected), false, 'Leaving the route must release its mounted owner');
  checks.push('Final route unmount releases the plugin-owned node; the independent host plugin catalogue remains reachable.');
  async function broadcast(id) {
    await page.evaluate(value => { const channel = new BroadcastChannel('todograph-project-plugins'); channel.postMessage(value); channel.close(); }, id);
  }
  async function navigate(id) {
    await page.evaluate(path => { history.pushState(null, '', path); dispatchEvent(new PopStateEvent('popstate', { state: null })); }, contentPath(id));
    await page.waitForURL(base + contentPath(id), { waitUntil: 'commit' });
  }
  async function setEnabled(id, pluginId, enabled) {
    assert([first, second].includes(id) && ['screen-proof', 'foreign-screen'].includes(pluginId));
    const response = await fetch(base + readPath(id) + '/' + pluginId + '/enabled', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ enabled }) });
    assert.equal(response.status, 200); const receipt = await response.json();
    assert.equal(receipt.plugins.find(plugin => plugin.id === pluginId).enabled, enabled);
  }
  async function geometry() {
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth > innerWidth + 1), false, 'Horizontal overflow');
    const sizes = await page.locator('app-project-content-page .unavailable').evaluateAll(nodes => nodes.map(node => ({
      body: getComputedStyle(node.querySelector('p')).fontSize, title: getComputedStyle(node.querySelector('h1')).fontSize,
      links: [...node.querySelectorAll('a')].map(link => getComputedStyle(link).fontSize),
    })));
    for (const size of sizes) { assert.equal(size.body, '16px'); assert.equal(size.title, '24px'); assert(size.links.every(value => value === '14px')); }
  }
  async function bounds(bounds) {
    const cdp = await context.newCDPSession(page); const { windowId } = await cdp.send('Browser.getWindowForTarget');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds }); await cdp.detach();
  }
  async function narrow() { await bounds({ windowState: 'normal' }); await bounds({ width: 520, height: 900 }); await page.waitForFunction(() => innerWidth < 600); }
  async function maximize() { await bounds({ windowState: 'maximized' }); await page.waitForFunction(() => innerWidth >= 760); }
} catch (error) {
  const documents = await Promise.all(browser.contexts().flatMap(context => context.pages()).map(page =>
    page.evaluate(() => ({ url: location.href, readyState: document.readyState, navigation: performance.getEntriesByType('navigation').map(entry => entry.toJSON()) })).catch(() => null)));
  await writeFile(join(output, 'browser-diagnostics.json'), JSON.stringify({ error: String(error), errors, writes, imports, responses, documents }, null, 2));
  for (const page of browser.contexts().flatMap(context => context.pages())) await page.screenshot({ path: join(output, 'browser-failure.png') }).catch(() => {});
  throw error;
} finally {
  initialRelease?.(); refreshRelease?.(); importRelease?.();
  // Release held requests and drain their handlers before closing their browser.
  // Otherwise a late route.continue() can mask the actual assertion failure.
  try {
    for (const context of browser.contexts()) {
      for (const page of context.pages()) if (!page.isClosed()) await page.unrouteAll({ behavior: 'wait' });
      await context.unrouteAll({ behavior: 'wait' });
    }
  } finally { await chrome.close(); }
}
assert.deepEqual(errors, []); assert.deepEqual(writes, []);
await writeFile(join(output, 'browser-result.json'), JSON.stringify({ passed: true, syntheticPackages: true, actualHost: true, installed: false,
  chromeMode: process.env.PROJECT_CONTENT_CHROME_MODE ?? 'automation', errors, writes, imports, checks }, null, 2));
console.log('PASS visible Chrome project.content: initial/background/error, draft/DOM/time retention, actual disable/re-enable, late ESM/scope, missing-owner recovery and owned browser close. ' + output);
