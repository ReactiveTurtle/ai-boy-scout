import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join, sep } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const installed = process.argv.includes('--installed');
let [base, first, second, firstDirectory, secondDirectory, output] = process.argv.slice(2);
if (installed) {
  base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
  const response = await fetch(base + '/api/projects'); assert(response.ok);
  const projects = await response.json(); assert(projects.length);
  first = projects[0].id; output = resolve(process.argv[3]);
} else assert(resolve(firstDirectory).startsWith(resolve(output) + sep), 'Only an owned isolated fixture can be mutated');
await mkdir(output, { recursive: true });
const projectPath = `/api/plugins/projects/${first}`;
const getCatalog = async () => { const response = await fetch(base + projectPath); assert(response.ok); return response.json(); };
const before = await getCatalog();
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const writes = [], errors = [], checks = [];
try {
  const context = await browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  await context.route('**/*', route => {
    const request = route.request(), url = new URL(request.url());
    if (url.origin !== base) return route.abort();
    if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) {
      writes.push({ method: request.method(), path: url.pathname });
      if (installed || !url.pathname.startsWith(projectPath + '/') || !url.pathname.endsWith('/enabled')) return route.abort();
    }
    return route.continue();
  });
  const page = await context.newPage(); page.setDefaultTimeout(20000); page.on('pageerror', error => errors.push(error.message));
  let release; const pending = new Promise(resolve => release = resolve);
  const delay = async route => { await pending; await route.continue(); };
  await page.route(base + projectPath, delay);
  await page.goto(`${base}/projects/${first}/settings`);
  const panel = page.locator('app-project-plugins'), search = panel.getByRole('searchbox');
  await panel.getByRole('status', { name: 'Загрузка плагинов проекта', exact: true }).waitFor();
  assert.equal(await panel.locator('.plugin-row').count(), 0);
  assert.equal(await panel.locator('.plugin-filters').count(), 0, 'No invented zero counters before response');
  assert.equal(await panel.locator('.empty-plugins').count(), 0, 'Loading is not empty');
  assert.equal(await panel.locator('.spinner').evaluate(node => getComputedStyle(node).animationName), 'none');
  await screenshot('plugins-loading.png');
  release(); await panel.locator('.plugin-filters').waitFor(); await page.unroute(base + projectPath, delay);
  const rows = panel.locator('.plugin-row');
  const row = id => rows.filter({ has: page.getByText(id, { exact: true }) });
  const filter = (name, count) => panel.getByRole('button', { name: `${name} (${count})`, exact: true });
  await countRows(before.plugins.length);
  const active = before.plugins.filter(plugin => plugin.enabled).length;
  await filter('Включённые', active).click(); await countRows(active);
  await filter('Неактивные', before.plugins.length - active).click(); await countRows(before.plugins.length - active);
  await filter('Все', before.plugins.length).click(); await countRows(before.plugins.length);
  const target = before.plugins[0];
  await search.fill(target.id.toUpperCase()); await countRows(before.plugins.filter(plugin => [plugin.name, plugin.id, plugin.version].some(value => value.toLowerCase().includes(target.id.toLowerCase()))).length);
  await search.fill('   точно-нет-такого-плагина   '); await panel.getByText('Плагины по этому запросу не найдены.', { exact: true }).waitFor();
  assert.equal(await rows.count(), 0);
  await screenshot('plugins-empty-search.png');
  await panel.getByRole('button', { name: 'Сбросить поиск и фильтр', exact: true }).click(); await countRows(before.plugins.length); assert.equal(await search.inputValue(), '');
  assert(await search.evaluate(node => node === document.activeElement), 'Reset should return focus to the search');
  await search.focus(); await search.press('Tab');
  assert(await filter('Все', before.plugins.length).evaluate(node => node.matches(':focus-visible')), 'Keyboard focus must be visible');
  assert.equal(writes.length, 0, 'Local search/filter sent mutations');

  if (!installed) {
    const dependency = before.plugins.find(item => item.id === 'dependent-proof'); assert(dependency && !dependency.enabled && dependency.configuredEnabled);
    await row(dependency.id).getByText(dependency.reason, { exact: true }).waitFor();
    assert.equal(await row(dependency.id).getByRole('switch').getAttribute('aria-checked'), 'true', 'Effective state must not overwrite configured switch');
    assert.equal(await row('disabled-proof').getByRole('switch').isDisabled(), true);
    const savePath = `${base}${projectPath}/git-commit/enabled`;
    let finish; const saveGate = new Promise(resolve => finish = resolve);
    await page.route(savePath, async route => { await saveGate; await route.fulfill({ status: 503, json: { error: 'Owned failure fixture' } }); });
    await search.fill('git-commit');
    const toggle = row('git-commit').getByRole('switch'), prior = await toggle.getAttribute('aria-checked');
    await toggle.click(); await panel.getByRole('status', { name: 'Загрузка плагинов проекта', exact: true }).waitFor();
    assert.equal(await toggle.getAttribute('aria-checked'), prior, 'No optimistic state'); assert(await toggle.isDisabled());
    finish(); await panel.getByRole('alert').waitFor(); assert.equal(await rows.count(), 0);
    await screenshot('plugins-error.png');
    await page.unroute(savePath);
    await panel.getByRole('button', { name: 'Повторить загрузку плагинов', exact: true }).click(); await toggle.waitFor();
    assert.equal(await search.inputValue(), 'git-commit', 'Recovery lost the query');
    const saved = page.waitForResponse(response => response.url() === savePath && response.request().method() === 'POST');
    await toggle.click(); assert.equal((await saved).status(), 200);
    await panel.getByText('Настройка применена к этому проекту. Перезапуск не нужен; данные сохранены.', { exact: true }).waitFor();
    assert.equal(await toggle.getAttribute('aria-checked'), prior === 'true' ? 'false' : 'true');
    await search.fill('');
    checks.push({ delayedSave: true, noOptimisticState: true, failedSaveRecovery: true, queryPreserved: true, realToggle: true });

    // Explicit display fixtures only: no fabricated metadata is written to the API/database.
    const current = await getCatalog();
    const long = structuredClone(current);
    long.plugins.find(plugin => plugin.id === 'disabled-proof').name = 'Очень длинное русское название проектного расширения для проверки переноса текста и доступности переключателя без обрезания или уменьшения шрифта';
    const display = async route => route.fulfill({ json: long });
    await page.route(base + projectPath, display); await page.reload(); await rows.first().waitFor();
    await geometry('long-wide'); await screenshot('plugins-long-wide.png', row('disabled-proof'));
    await narrow(); await geometry('long-narrow'); await screenshot('plugins-long-narrow.png', row('disabled-proof'));
    await page.addStyleTag({ content: 'html { font-size: 125% !important; }' });
    await geometry('long-narrow-large-text', 1.25); await screenshot('plugins-long-large-text.png', row('disabled-proof'));
    await page.unroute(base + projectPath, display);
    await page.route(base + projectPath, route => route.fulfill({ json: { projectId: first, plugins: [] } }));
    await page.reload(); await panel.getByText('Установленных плагинов пока нет.', { exact: true }).waitFor();
    await screenshot('plugins-empty-catalog.png');
    await page.unroute(base + projectPath);
    await maximize(); await page.reload(); await rows.first().waitFor();
  }
  await geometry('wide'); await panel.scrollIntoViewIfNeeded();
  await screenshot('plugins-wide.png');
  await page.screenshot({ path: join(output, 'plugins-wide-context.png') });
  await narrow(); await geometry('narrow'); await screenshot('plugins-narrow.png');
  await maximize();
  if (installed) { assert.deepEqual(await getCatalog(), before, 'Read-only installed test changed preferences'); assert.deepEqual(writes, []); }
  assert.deepEqual(errors, []);
  await writeFile(join(output, 'settings-ui-result.json'), JSON.stringify({ passed: true, installedReadOnly: installed, writes, errors, checks,
    searchAndFilters: true, correctCounts: true, delayedLoading: true, reducedMotion: true, keyboardFocus: true,
    failedSaveRecovery: !installed, realToggle: !installed, longLabelFixtures: !installed }, null, 2));
  console.log('PASS visible Chrome plugin settings: search/filter/counts/state/focus, loading, wide/narrow; ' +
    (installed ? 'installed read-only, no API writes. ' : 'isolated error/recovery/real toggle/long labels. ') + output);

  async function geometry(label, scale = 1) {
    const result = await panel.evaluate(root => ({
      overflow: document.documentElement.scrollWidth > innerWidth + 1,
      overlap: [...root.querySelectorAll('.plugin-row')].some(row => row.querySelector('.plugin-description').getBoundingClientRect().right > row.querySelector('.plugin-switch').getBoundingClientRect().left + 1),
      titles: [...root.querySelectorAll('h3')].map(node => parseFloat(getComputedStyle(node).fontSize)),
      states: [...root.querySelectorAll('.plugin-state')].map(node => parseFloat(getComputedStyle(node).fontSize)),
      input: parseFloat(getComputedStyle(root.querySelector('input')).fontSize),
    }));
    assert(!result.overflow && !result.overlap, JSON.stringify({ label, result }));
    assert(result.titles.every(size => size === 18 * scale) && result.states.every(size => size === 16 * scale));
    assert.equal(result.input, 16 * scale); checks.push({ label, ...result });
  }
  async function countRows(expected) {
    await page.waitForFunction(count => document.querySelectorAll('app-project-plugins .plugin-row').length === count, expected);
    assert.equal(await rows.count(), expected);
  }
  async function screenshot(name, target = null) {
    // A tall element screenshot is clipped by the app's scrolling content container.
    // Capture the actual native window instead; long-label evidence scrolls that exact row into view.
    const anchor = target ?? panel.locator('section');
    await anchor.evaluate((node, center) => node.scrollIntoView({ block: center ? 'center' : 'start', behavior: 'instant' }), !!target);
    await page.screenshot({ path: join(output, name) });
  }
  async function narrow() {
    const cdp = await context.newCDPSession(page); const { windowId } = await cdp.send('Browser.getWindowForTarget');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } }); await cdp.detach();
    await page.waitForFunction(() => innerWidth < 600);
  }
  async function maximize() {
    const cdp = await context.newCDPSession(page); const { windowId } = await cdp.send('Browser.getWindowForTarget');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } }); await cdp.detach();
    await page.waitForFunction(() => innerWidth >= 760);
  }
} catch (error) {
  for (const page of browser.contexts().flatMap(context => context.pages())) await page.screenshot({ path: join(output, 'settings-ui-failure.png'), fullPage: true }).catch(() => {});
  throw error;
} finally { await browser.close(); }
