import assert from 'node:assert/strict';
import { writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchChrome } from '../ProjectContentSmoke/chrome.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const [base, first, second, output] = process.argv.slice(2);
assert(base?.startsWith('http://127.0.0.1:') && first && second && output);
const steps = [];
async function step(label) { steps.push({ label, at: new Date().toISOString() }); await writeFile(join(output, 'browser-progress.json'), JSON.stringify(steps, null, 2)); console.log('project-screen: ' + label); }
async function bounded(operation, timeout, label) {
  let timer;
  try { return await Promise.race([operation, new Promise((_, reject) => { timer = setTimeout(() => reject(new Error(`${label}: deadline ${timeout}ms`)), timeout); })]); }
  finally { clearTimeout(timer); }
}
const chromeMode = process.env.PROJECT_CONTENT_CHROME_MODE ?? 'automation';
await step('visible Chrome startup: ' + chromeMode);
const { chromium } = await import(pathToFileURL(resolve(process.env.PLAYWRIGHT_MODULE)));
async function automationChrome() {
  const profile = resolve(output, 'automation-chrome-profile');
  await writeFile(join(output, 'chrome-runtime.json'), JSON.stringify({ mode: 'automation', ownedProfile: profile }, null, 2));
  const context = await chromium.launchPersistentContext(profile, { channel: 'chrome', headless: false, viewport: null, args: ['--start-maximized'] });
  return { browser: context.browser(), close: () => context.close() };
}
const chrome = chromeMode === 'automation' ? await automationChrome() : await launchChrome(chromium, output, { startupTimeout: 60000 }), browser = chrome.browser;
await step('visible Chrome connected: ' + chromeMode);
const errors = [], writes = [], imports = [], checks = [], network = []; let metadataRelease, readRelease, saveRelease, readiness;
try {
  const context = await browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  await step('owned context created');
  // Preserve the user's OS clipboard: this narrow browser capability is controlled.
  await context.addInitScript(() => { Object.defineProperty(navigator, 'clipboard', { value: { writeText: async text => { window.copiedProjectPath = text; } } }); });
  await context.route('**/*', route => {
    const request = route.request(), url = new URL(request.url());
    if (url.origin !== base) return route.abort();
    if (!['GET', 'HEAD', 'OPTIONS'].includes(request.method())) {
      if (request.method() !== 'POST' || !new RegExp(`^/api/plugins/projects/${first}/(long-name|project-screen|worktree-proof)/enabled$`).test(url.pathname)) return route.abort();
    }
    if (url.pathname.includes('/assets/')) imports.push(url.pathname);
    return route.continue();
  });
  const page = await context.newPage(); page.setDefaultTimeout(15000); page.on('pageerror', error => errors.push(error.message));
  page.on('response', response => network.push({ url: response.url(), status: response.status(), contentType: response.headers()['content-type'] }));
  page.on('requestfailed', request => network.push({ url: request.url(), failure: request.failure()?.errorText }));
  await step('owned page created');
  page.on('request', request => { if (!['GET', 'HEAD', 'OPTIONS'].includes(request.method())) writes.push({ path: new URL(request.url()).pathname, method: request.method(), body: request.postDataJSON() }); });
  await page.bringToFront(); await bounds({ windowState: 'maximized' });
  await step('same-browser plain HTTP readiness');
  const readyStarted = Date.now();
  await page.goto(base + '/_fixture/chrome-ready', { waitUntil: 'domcontentloaded', timeout: 60000 });
  assert.equal(await page.title(), 'Project screen browser readiness');
  await page.getByRole('button', { name: 'Подтвердить готовность', exact: true }).click();
  await page.getByRole('status').filter({ hasText: 'Готовность подтверждена' }).waitFor();
  await capture('browser-readiness.png');
  readiness = { passed: true, milliseconds: Date.now() - readyStarted, bootstrapBudget: 60000, functionalBudget: 15000, sameBrowserContext: true };
  await step('same-browser readiness passed');
  const metadataGate = new Promise(resolve => metadataRelease = resolve);
  await page.route(base + '/api/projects', async route => { await metadataGate; await route.continue(); });
  await page.goto(`${base}/projects/${first}/content`, { waitUntil: 'commit', timeout: 60000 });
  await step('document committed');
  const screen = page.locator('tg-project-screen'), nav = screen.getByRole('navigation', { name: 'Разделы проекта', exact: true });
  await screen.waitFor({ timeout: 60000 }); await step('project owner mounted');
  await screen.getByRole('status', { name: 'Загрузка сведений о проекте', exact: true }).waitFor();
  await screen.getByRole('heading', { name: 'Проверяемый каталог worktree', exact: true }).waitFor();
  await nav.getByRole('button', { name: 'Плагины', exact: true }).click();
  const panel = screen.locator('.plugins'); await panel.getByRole('heading', { name: 'Плагины проекта', exact: true }).waitFor();
  await panel.locator('[data-plugin="project-screen"]').waitFor();
  assert.equal(await panel.locator('.plugin-row').count(), 4, 'Foreign project package leaked into settings');
  assert.equal(await screen.getByRole('heading', { name: 'Проверка проекта и его плагинов', exact: true }).count(), 0);
  checks.push('Plugin settings and repository are usable while independent project metadata is delayed.');
  await step('independent loading assertions passed');
  metadataRelease(); await page.unrouteAll({ behavior: 'wait' });
  await screen.getByRole('heading', { name: 'Проверка проекта и его плагинов', exact: true }).waitFor();
  await screen.getByRole('button', { name: 'Скопировать путь к репозиторию', exact: true }).click();
  await screen.getByRole('status').filter({ hasText: 'Путь к проекту скопирован.' }).waitFor();
  assert.equal(await page.evaluate(() => copiedProjectPath), 'C:/projects/путь-с-длинным-названием/' + first);
  await nav.getByRole('link', { name: 'Дополнительный раздел с длинным русским названием', exact: true }).waitFor();
  assert.equal(await nav.getByRole('link', { name: 'Чужой раздел', exact: true }).count(), 0);
  assert(!imports.some(path => path.includes('foreign-extra')));
  assert(!imports.some(path => path.includes('project-extra')), 'Navigation discovery unnecessarily executed a project tab');
  assert.equal(await nav.getByRole('link', { name: 'Настройки проекта', exact: true }).getAttribute('href'), `/projects/${first}/settings`);
  assert.equal(await nav.getByRole('link', { name: 'Правила ревью', exact: true }).getAttribute('href'), `/projects/${first}/rules`);
  assert.equal(await page.locator('app-project-navigation, app-repository-page').count(), 0, 'Legacy wrapper remained the screen owner');
  const long = panel.locator('[data-plugin="long-name"]'), toggle = long.getByRole('switch');
  await step('badge, hover and keyboard assertions');
  await badgeContrast(long.locator('.status-badge'));
  assert.equal(await long.locator('.plugin-setting').evaluate(node => getComputedStyle(node).borderInlineStartWidth), '1px');
  const plainRow = await long.evaluate(node => getComputedStyle(node).backgroundColor);
  await long.hover(); assert.notEqual(await long.evaluate(node => getComputedStyle(node).backgroundColor), plainRow, 'Row hover has no visual feedback');
  await page.mouse.move(0, 0);
  await panel.getByRole('button', { name: /^Неактивные/ }).focus(); await page.keyboard.press('Tab');
  assert(await toggle.evaluate(node => node.matches(':focus-visible')), 'The next switch is not keyboard reachable with a visible focus');
  assert(await long.evaluate(node => node.matches(':focus-within')));
  assert.notEqual(await long.evaluate(node => getComputedStyle(node).backgroundColor), plainRow, 'Keyboard row focus has no visual feedback');
  await capture('plugins-keyboard-focus.png');
  await panel.getByRole('searchbox').focus();
  assert.equal(await long.evaluate(node => getComputedStyle(node).backgroundColor), plainRow, 'Row highlight remained as a false persistent selection');
  checks.push('Concept refinements: semantic badge contrast, separate setting column, mouse hover and real Tab/focus-visible feedback without persistent selection.');
  await geometry(); await capture('plugins-wide.png');
  await bounds({ windowState: 'normal' }); await bounds({ width: 520, height: 900 }); await page.waitForFunction(() => innerWidth < 600);
  await geometry(); await capture('plugins-narrow.png');
  await panel.locator('[data-plugin="long-name"]').scrollIntoViewIfNeeded();
  await geometry(); await capture('plugins-narrow-list.png'); await bounds({ windowState: 'maximized' });
  const search = panel.getByRole('searchbox', { name: 'Поиск плагинов по названию, ID или версии', exact: true });
  await search.fill('неизвестный-поиск'); await panel.getByText('Плагины по этому запросу не найдены.', { exact: true }).waitFor();
  await panel.getByRole('button', { name: 'Сбросить поиск и фильтр', exact: true }).click();
  assert.equal(await search.inputValue(), '');
  const initialTime = await panel.locator('time').getAttribute('datetime');
  const saveGate = new Promise(resolve => saveRelease = resolve);
  await page.route(`${base}/api/plugins/projects/${first}/long-name/enabled`, async route => { await saveGate; await route.continue(); });
  await toggle.click(); await panel.getByRole('status').filter({ hasText: 'Сохраняем…' }).waitFor();
  assert.equal(await toggle.getAttribute('aria-checked'), 'true', 'Optimistic save changed the switch');
  assert(await toggle.isDisabled());
  await search.fill('long-name'); assert.equal(await search.inputValue(), 'long-name');
  assert(await nav.getByRole('button', { name: 'Worktree', exact: true }).isEnabled());
  saveRelease(); await page.unrouteAll({ behavior: 'wait' });
  await panel.getByRole('status').filter({ hasText: 'Настройка применена к проекту и всем его worktree. Данные сохранены.' }).waitFor();
  assert.equal(await toggle.getAttribute('aria-checked'), 'false');
  await badgeContrast(long.locator('.status-badge'));
  assert.equal(writes.filter(write => write.path.endsWith('/long-name/enabled')).length, 1);
  assert.equal(await panel.locator('time').getAttribute('datetime'), initialTime, 'POST receipt changed successful GET time');
  const other = await get(`/api/plugins/projects/${second}`); assert(other.plugins.find(plugin => plugin.id === 'long-name').configuredEnabled);
  await panel.getByRole('button', { name: /^Неактивные/ }).click(); assert.equal(await panel.locator('.plugin-row').count(), 1);
  checks.push('Real host project toggle uses a receipt, prevents double send, preserves search, does not affect the other project or advance GET time.');

  // A read already in flight cannot replace inputs or erase a confirmed list.
  const readGate = new Promise(resolve => readRelease = resolve);
  await page.route(`${base}/api/plugins/projects/${first}`, async route => { await readGate; await route.continue(); });
  await panel.getByRole('button', { name: 'Перечитать плагины', exact: true }).click();
  assert.equal(await panel.getByRole('status', { name: 'Загрузка списка плагинов', exact: true }).count(), 0);
  assert.equal(await search.inputValue(), 'long-name');
  await nav.getByRole('button', { name: 'Worktree', exact: true }).click();
  const repositoryInput = screen.getByRole('textbox', { name: 'Поиск в каталоге', exact: true });
  await repositoryInput.fill('Не потерять поиск worktree');
  await page.evaluate(() => { window.savedRepository = document.querySelector('tg-project-screen').shadowRoot.querySelector('tg-worktree-proof'); });
  await nav.getByRole('button', { name: 'Плагины', exact: true }).click();
  readRelease(); await page.unrouteAll({ behavior: 'wait' });
  await panel.getByRole('button', { name: 'Перечитать плагины', exact: true }).waitFor({ state: 'visible' });
  await page.waitForFunction(() => !document.querySelector('tg-project-screen').vm.plugins.reading);
  const goodTime = await panel.locator('time').getAttribute('datetime');
  await page.route(`${base}/api/plugins/projects/${first}`, route => route.fulfill({ status: 503, json: { error: 'Ошибка чтения для проверки' } }));
  await panel.getByRole('button', { name: 'Перечитать плагины', exact: true }).click();
  await panel.getByRole('alert').waitFor(); assert.equal(await panel.locator('time').getAttribute('datetime'), goodTime);
  assert.equal(await search.inputValue(), 'long-name'); assert.equal(await toggle.getAttribute('aria-checked'), 'false');
  assert(await toggle.isDisabled()); await capture('plugins-read-error.png');
  await page.unrouteAll({ behavior: 'wait' }); await panel.getByRole('button', { name: 'Повторить чтение', exact: true }).click();
  await panel.getByRole('alert').waitFor({ state: 'hidden' });
  await nav.getByRole('button', { name: 'Worktree', exact: true }).click();
  assert.equal(await repositoryInput.inputValue(), 'Не потерять поиск worktree');
  assert(await page.evaluate(() => document.querySelector('tg-project-screen').shadowRoot.querySelector('tg-worktree-proof') === savedRepository));
  await nav.getByRole('button', { name: 'Плагины', exact: true }).click();
  checks.push('Slow/failed reread preserves data, GET timestamp and filters; independent sections stay usable and repository DOM/input survives local section switches.');

  // The actual server applies the write, but its response is lost. No retry POST.
  await page.route(`${base}/api/plugins/projects/${first}/long-name/enabled`, async route => { await route.fetch(); await route.abort(); });
  await toggle.click(); await panel.getByRole('alert').filter({ hasText: 'Исход не подтверждён' }).waitFor();
  assert(await toggle.isDisabled()); const afterLost = writes.length;
  await page.unrouteAll({ behavior: 'wait' });
  await panel.getByRole('button', { name: 'Повторить чтение', exact: true }).click();
  await panel.getByRole('alert').waitFor({ state: 'hidden' });
  assert.equal(writes.length, afterLost, 'Outcome read retried POST');
  await panel.getByRole('button', { name: 'Сбросить поиск и фильтр', exact: true }).click();
  assert.equal(await panel.locator('[data-plugin="long-name"]').getByRole('switch').getAttribute('aria-checked'), 'true');
  checks.push('Lost real POST response keeps uncertain outcome; only a GET recovers it without replay.');

  // Optional repository owner is disabled by the plugin's own settings screen.
  await panel.locator('[data-plugin="worktree-proof"]').getByRole('switch').click();
  await panel.getByRole('status').filter({ hasText: 'Настройка применена' }).waitFor();
  await nav.getByRole('button', { name: 'Worktree', exact: true }).click();
  await screen.getByRole('alert').filter({ hasText: 'Плагин отключён для этого проекта.' }).waitFor();
  assert.equal(await screen.locator('tg-worktree-proof').count(), 0);
  await nav.getByRole('button', { name: 'Плагины', exact: true }).click();
  assert(await panel.locator('[data-plugin="worktree-proof"]').getByRole('switch').isEnabled());
  await panel.locator('[data-plugin="worktree-proof"]').getByRole('switch').click();
  await nav.getByRole('button', { name: 'Worktree', exact: true }).click();
  await screen.locator('tg-worktree-proof').waitFor();
  checks.push('Optional repository owner disable/re-enable does not disable project settings or replace the owner with legacy content.');

  await nav.getByRole('button', { name: 'Плагины', exact: true }).click();
  page.once('dialog', dialog => dialog.accept());
  await panel.locator('[data-plugin="project-screen"]').getByRole('switch').click();
  await screen.waitFor({ state: 'detached' });
  const hostSlot = page.locator('app-project-content-page app-plugin-slot');
  await hostSlot.getByRole('link', { name: 'Настроить плагины проекта', exact: true }).waitFor();
  assert.equal(await hostSlot.getByRole('link', { name: 'Настроить плагины проекта', exact: true }).getAttribute('href'), `/projects/${first}/settings#plugins`);
  await capture('screen-disabled.png');
  const restored = await fetch(`${base}/api/plugins/projects/${first}/project-screen/enabled`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ enabled: true }) }); assert(restored.ok);
  await broadcast(first); await screen.waitFor();
  checks.push('Explicit self-disable unmounts the screen; independent host recovery link survives; test driver re-enables only its own fixture.');

  await page.evaluate(path => { history.pushState(null, '', path); dispatchEvent(new PopStateEvent('popstate', { state: null })); }, `/projects/${second}/content`);
  await screen.getByRole('heading', { name: 'Второй проект', exact: true }).waitFor();
  await screen.getByRole('heading', { name: 'Представление worktree не подключено', exact: true }).waitFor();
  assert.equal(await screen.locator('tg-worktree-proof').count(), 0, 'Foreign repository owner crossed project scope');
  await screen.getByRole('navigation', { name: 'Разделы проекта' }).getByRole('button', { name: 'Плагины', exact: true }).click();
  assert.equal(await screen.getByRole('searchbox').inputValue(), '');
  await page.getByRole('link', { name: 'Плагины', exact: true }).click();
  await page.waitForURL(base + '/plugins', { waitUntil: 'commit' }); await screen.waitFor({ state: 'detached' });
  checks.push('Project navigation resets scoped state; a genuinely missing repository owner leaves settings reachable without a foreign source; final route unmount closes plugin-owned controllers/listeners.');

  async function get(path) { const response = await fetch(base + path); assert(response.ok); return response.json(); }
  async function broadcast(id) { await page.evaluate(id => { const channel = new BroadcastChannel('todograph-project-plugins'); channel.postMessage(id); channel.close(); }, id); }
  async function bounds(bounds) { const cdp = await context.newCDPSession(page); const { windowId } = await cdp.send('Browser.getWindowForTarget'); await cdp.send('Browser.setWindowBounds', { windowId, bounds }); await cdp.detach(); }
  async function geometry() {
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth > innerWidth + 1), false, 'Page horizontal overflow');
    const sizes = await screen.evaluate(node => ({ input: getComputedStyle(node.shadowRoot.querySelector('input')).fontSize, title: getComputedStyle(node.shadowRoot.querySelector('h1')).fontSize }));
    assert.deepEqual(sizes, { input: '16px', title: '32px' });
    for (const control of await nav.locator('button').all()) assert(await control.isVisible());
  }
  async function badgeContrast(badge) {
    const [foreground, background] = await badge.evaluate(node => { const style = getComputedStyle(node); return [style.color, style.backgroundColor]; });
    const luminance = value => {
      const channels = value.match(/[\d.]+/g).slice(0, 3).map(Number).map(value => value / 255).map(value => value <= .04045 ? value / 12.92 : ((value + .055) / 1.055) ** 2.4);
      return channels[0] * .2126 + channels[1] * .7152 + channels[2] * .0722;
    };
    const first = luminance(foreground), second = luminance(background);
    assert((Math.max(first, second) + .05) / (Math.min(first, second) + .05) >= 4.5, 'Status badge text contrast is below 4.5:1');
  }
  async function capture(name) {
    await step('capture ' + name);
    // Explicit standard Playwright viewport capture, not raw fromSurface:false.
    // The browser is still visible/maximized; no viewport emulation or fallback.
    await page.screenshot({ path: join(output, name), timeout: 15000 });
    await step('captured ' + name);
  }
} catch (error) {
  // Persist the original error before potentially unresponsive diagnostic DOM.
  await writeFile(join(output, 'browser-failure.json'), JSON.stringify({ error: String(error), errors, writes, imports, checks, steps, readiness, network: network.slice(-100) }, null, 2));
  const states = await bounded(Promise.all(browser.contexts().flatMap(context => context.pages()).map(page => page.evaluate(() => {
    const node = document.querySelector('tg-project-screen');
    return node ? { url: location.href, projectId: node.context.projectId, plugins: node.vm?.plugins, notice: node.vm?.notice, busy: node.vm?.busy,
      uncertain: node.vm?.uncertain, statuses: [...node.shadowRoot.querySelectorAll('[role="status"]')].map(node => node.textContent) } : { url: location.href, screenMounted: false };
  }).catch(() => null))), 5000, 'Diagnostic DOM read').catch(error => [{ diagnosticError: error.message }]);
  await writeFile(join(output, 'browser-failure.json'), JSON.stringify({ error: String(error), errors, writes, imports, checks, steps, readiness, network: network.slice(-100), states }, null, 2));
  throw error;
} finally {
  metadataRelease?.(); readRelease?.(); saveRelease?.();
  await step('drain owned request handlers');
  try { await bounded((async () => { for (const context of browser.contexts()) { for (const page of context.pages()) await page.unrouteAll({ behavior: 'wait' }); await context.unrouteAll({ behavior: 'wait' }); } })(), 15000, 'Drain owned request handlers'); }
  finally { await step('close owned Chrome'); await bounded(chrome.close(), 15000, 'Owned Chrome close'); await step('owned Chrome close completed'); }
}
assert.deepEqual(errors, []);
assert(writes.every(write => write.method === 'POST' && write.path.startsWith(`/api/plugins/projects/${first}/`)));
await writeFile(join(output, 'browser-result.json'), JSON.stringify({ passed: true, realCandidate: true, actualHost: true, installed: false, chromeMode, readiness, errors, writes, checks }, null, 2));
console.log('PASS project-screen actual candidate in visible Google Chrome (' + chromeMode + '); independent reads, settings/recovery, wide/narrow and unmount. ' + output);
