import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { readFile, mkdir, writeFile } from 'node:fs/promises';
import { resolve, join, extname, sep } from 'node:path';
import { pathToFileURL } from 'node:url';
import { isDeepStrictEqual } from 'node:util';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const installed = process.argv.includes('--installed');
const output = resolve('artifacts/plugins-page', installed ? 'installed' : 'fixture');
await mkdir(output, { recursive: true });
const root = resolve('src/TodoGraph.Api/wwwroot');
const server = installed ? null : createServer(async (request, response) => {
  try {
    const pathname = decodeURIComponent(new URL(request.url, 'http://localhost').pathname);
    const file = resolve(root, '.' + (extname(pathname) ? pathname : '/index.html'));
    if (!file.startsWith(root + sep)) throw new Error('Outside fixture root');
    const body = await readFile(file);
    response.writeHead(200, { 'Content-Type': ({ '.html': 'text/html', '.js': 'text/javascript', '.css': 'text/css', '.woff2': 'font/woff2' })[extname(file)] ?? 'application/octet-stream' });
    response.end(body);
  } catch { response.writeHead(404); response.end(); }
});
if (server) await new Promise(done => server.listen(0, '127.0.0.1', done));
const base = installed ? (process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207') : `http://127.0.0.1:${server.address().port}`;
const manifests = await Promise.all(['GitChanges', 'GitCommit', 'GitWorktrees'].map(async folder => JSON.parse(await readFile(`src/Plugins/${folder}/plugin.json`, 'utf8'))));
const catalog = installed ? await (await fetch(base + '/api/plugins')).json() : {
  apiVersion: 1, plugins: [...manifests, {
    id: 'project-actions', name: 'Запуск приложений проекта', version: '1.0.0', ownerProjectId: 'owned-project', ownerProjectName: 'ServiceManagement',
    contributions: ['repository.row-actions', 'worktree.toolbar', 'worktree.tab', 'worktree.tab'].map((slot, index) => ({ slot, element: `project-action-${index}`, entry: 'main.js', order: index })),
  }, {
    id: 'backend-only', name: 'Фоновая обработка', version: '1.0.0', contributions: [],
  }, {
    id: 'custom-slot', name: 'Внешняя точка интерфейса', version: '1.0.0', contributions: [{ slot: 'external.custom', element: 'custom-slot', entry: 'main.js', order: 0 }],
  }],
  errors: [{ id: 'disabled-package', state: 'Disabled', message: 'Отключён файлом disabled; данные сохранены.' },
    { id: 'broken-package', state: 'Failed', message: 'Отсутствует UI entry плагина.' }],
};
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const errors = [], writes = [], checks = [];
try {
  const context = await browser.newContext({ viewport: null });
  let catalogMode = 'normal', saveMode = 'ok';
  await context.route('**/*', async route => {
    const request = route.request(), url = new URL(request.url());
    if (url.origin !== base) return route.abort();
    if (!url.pathname.startsWith('/api/')) return route.continue();
    if (!['GET', 'HEAD', 'OPTIONS'].includes(request.method())) {
      writes.push({ path: url.pathname, body: request.postDataJSON() });
      if (installed) return route.abort();
      assert.match(url.pathname, /^\/api\/plugins\/[^/]+\/enabled$/);
      if (saveMode === 'error') return route.fulfill({ status: 503, json: { error: 'Fixture save failed' } });
      const id = decodeURIComponent(url.pathname.split('/')[3]);
      return route.fulfill({ json: { id, enabled: request.postDataJSON().enabled, restartRequired: true } });
    }
    if (installed) return route.continue();
    if (url.pathname === '/api/plugins') {
      if (catalogMode === 'error') return route.fulfill({ status: 503, json: {} });
      return route.fulfill({ json: catalogMode === 'empty' ? { apiVersion: 1, plugins: [], errors: [] } : catalog });
    }
    return route.fulfill({ json: [] });
  });
  const page = await context.newPage();
  page.setDefaultTimeout(15000);
  async function eventually(observe, expected, message) {
    let actual;
    for (let attempt = 0; attempt < 300; attempt++) {
      actual = await observe();
      if (isDeepStrictEqual(actual, expected)) return;
      await page.evaluate(() => new Promise(requestAnimationFrame));
    }
    assert.deepEqual(actual, expected, message);
  }
  page.on('pageerror', error => errors.push(error.message));
  const cards = page.locator('.plugin-card');
  const detail = page.locator('.plugin-detail');
  const search = page.getByRole('searchbox', { name: 'Поиск плагинов' });
  const filter = page.getByRole('combobox', { name: 'Состояние плагинов' });
  await page.goto(base + '/plugins', { waitUntil: 'domcontentloaded', timeout: 60000 });
  await cards.first().waitFor();
  assert.equal(await cards.count(), catalog.plugins.length + catalog.errors.length);
  assert.equal(await page.locator('.catalog-count').textContent(), String(await cards.count()));
  async function geometry(name) {
    const result = await page.locator('app-plugins-page').evaluate(host => {
      const visible = node => node.getClientRects().length > 0;
      const nodes = [...host.querySelectorAll('h1,h2,h3,p,input,select,button,.card-title,.card-description,.card-scope,.interface-locations li,.plugin-status,dt,dd')].filter(visible);
      return {
        width: innerWidth, overflow: document.documentElement.scrollWidth > innerWidth + 1 || host.scrollWidth > host.clientWidth + 1,
        workspaceColumns: getComputedStyle(host.querySelector('.plugins-workspace')).gridTemplateColumns,
        clipped: nodes.filter(node => node.scrollWidth > node.clientWidth + 2).map(node => node.className || node.tagName),
        tooSmall: nodes.filter(node => parseFloat(getComputedStyle(node).fontSize) < 12).map(node => node.className || node.tagName),
        inputSize: getComputedStyle(host.querySelector('input')).fontSize,
        bodySize: getComputedStyle(host.querySelector('.scope-value')).fontSize,
        buttonSizes: [...host.querySelectorAll('.button')].map(node => getComputedStyle(node).fontSize),
      };
    });
    checks.push({ name, ...result });
    await writeFile(join(output, 'geometry.json'), JSON.stringify(checks, null, 2));
    assert.equal(result.overflow, false, JSON.stringify(result));
    assert.deepEqual(result.clipped, [], JSON.stringify(result));
    assert.deepEqual(result.tooSmall, []);
    assert.equal(result.inputSize, '16px'); assert.equal(result.bodySize, '16px');
    assert(result.buttonSizes.every(size => parseFloat(size) >= 14));
    await page.locator('app-plugins-page').evaluate(node => node.scrollIntoView({ block: 'start' }));
    await page.screenshot({ path: join(output, name + '.png'), fullPage: true });
    await detail.screenshot({ path: join(output, name + '-detail.png') });
  }
  await geometry('wide');
  for (const plugin of catalog.plugins) {
    await cards.filter({ has: page.locator('code', { hasText: plugin.id }) }).locator('.plugin-select').click();
    await eventually(() => detail.locator('h2').textContent(), plugin.name);
    await eventually(() => detail.locator('dd').allTextContents().then(values => values.includes(plugin.version)), true);
    assert.equal(await detail.locator('.detail-description').count(), 0, 'No manufactured description from UI metadata');
    assert.equal(await detail.locator('.scope-value').textContent(), plugin.ownerProjectId ? `Проект «${plugin.ownerProjectName ?? plugin.ownerProjectId}»` : 'TodoGraph в целом');
    const locations = await detail.locator('.interface-locations li').allTextContents();
    assert.equal(locations.length, new Set(plugin.contributions.map(item => item.slot)).size, 'Repeated contributions do not repeat locations');
    assert.equal(new Set(locations).size, locations.length);
    assert.equal(await cards.filter({ has: page.locator('code', { hasText: plugin.id }) }).locator('.card-description').count(), 0, 'List does not repeat UI locations');
  }
  const projectPlugin = catalog.plugins.find(plugin => plugin.contributions.some(item => item.slot === 'repository.row-actions') && plugin.ownerProjectId);
  assert(projectPlugin, 'Project-scoped UI fixture / installed package exists');
  await search.fill(projectPlugin.ownerProjectName ?? projectPlugin.ownerProjectId);
  await cards.filter({ has: page.locator('code', { hasText: projectPlugin.id }) }).locator('.plugin-select').click();
  await eventually(() => detail.locator('h2').textContent(), projectPlugin.name);
  await eventually(() => detail.locator('.interface-locations li').allTextContents(), ['Действия в строке worktree', 'Панель действий worktree', 'Вкладка worktree']);
  await geometry('project-locations-wide');
  await search.fill('Панель действий worktree');
  assert(await cards.count() > 0, 'UI location remains searchable');
  await search.fill('GIT-COMMIT'); await eventually(() => cards.count(), 1);
  const commitPlugin = catalog.plugins.find(plugin => plugin.id === 'git-commit');
  await eventually(() => detail.locator('h2').textContent(), commitPlugin.name);
  await search.fill('нет-такого-плагина');
  await page.getByRole('heading', { name: 'Плагины не найдены', exact: true }).waitFor();
  assert.equal(await detail.count(), 0);
  await page.getByRole('button', { name: 'Сбросить фильтры' }).click();
  await eventually(() => cards.count(), catalog.plugins.length + catalog.errors.length);
  await filter.selectOption('loaded'); await eventually(() => cards.count(), catalog.plugins.length);
  if (!installed) {
    await filter.selectOption('disabled'); await eventually(() => cards.count(), 1);
    assert.equal(await detail.locator('h2').textContent(), 'disabled-package');
    assert.equal(await detail.getByText('Версия', { exact: true }).count(), 0, 'No invented version for disabled package');
    await page.getByRole('button', { name: 'Включить после перезапуска', exact: true }).click();
    await detail.locator('.pending-label').filter({ hasText: 'Включится после перезапуска' }).waitFor();
    assert.equal(await detail.locator('.state-badge').textContent(), 'Отключён');
    await filter.selectOption('failed');
    await eventually(() => detail.locator('h2').textContent(), 'broken-package');
    assert.equal(await cards.count(), 1);
    assert.equal(await detail.getByRole('button').count(), 0, 'No invented repair action');
    await detail.getByText('Отсутствует UI entry плагина.', { exact: true }).waitFor();
    await filter.selectOption('loaded');
    await eventually(() => cards.count(), catalog.plugins.length);
    await cards.first().locator('.plugin-select').click();
    await eventually(() => detail.locator('h2').textContent(), catalog.plugins[0].name);
    const firstSwitch = cards.first().getByRole('switch');
    await firstSwitch.click();
    await detail.locator('.pending-label').filter({ hasText: 'Отключится после перезапуска' }).waitFor();
    assert.equal(await firstSwitch.getAttribute('aria-checked'), 'false');
    assert.equal(await detail.locator('.state-badge').textContent(), 'Включён', 'Current process remains active');
    await page.getByRole('button', { name: 'Включить после перезапуска', exact: true }).click();
    await eventually(() => firstSwitch.getAttribute('aria-checked'), 'true');
    assert.equal(await detail.locator('.pending-label').count(), 0);
    saveMode = 'error'; await firstSwitch.click();
    await page.getByRole('alert').getByText('Не удалось сохранить настройку плагина.', { exact: true }).waitFor();
    assert.equal(await firstSwitch.getAttribute('aria-checked'), 'true', 'Failed save cannot change switch');
    saveMode = 'ok';
    assert.deepEqual(writes.map(write => write.body.enabled), [true, false, true, false]);
  }
  await filter.selectOption('all');
  await eventually(() => cards.count(), catalog.plugins.length + catalog.errors.length);
  // Resize the actual visible Chrome window, not an emulated fixed viewport.
  const cdp = await context.newCDPSession(page);
  const { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 920 } });
  await page.waitForFunction(() => innerWidth <= 550);
  await geometry('narrow');
  await cards.filter({ hasText: commitPlugin.name }).locator('.plugin-select').click();
  await eventually(() => detail.locator('h2').textContent(), commitPlugin.name);
  await geometry('narrow-long-russian-name');
  await cards.filter({ has: page.locator('code', { hasText: projectPlugin.id }) }).locator('.plugin-select').click();
  await eventually(() => detail.locator('h2').textContent(), projectPlugin.name);
  await geometry('project-locations-narrow');
  // User text zoom must be retained, not reduced by responsive styles.
  await page.evaluate(() => document.documentElement.style.fontSize = '125%');
  const zoom = await detail.locator('.scope-value').evaluate(node => getComputedStyle(node).fontSize);
  assert.equal(zoom, '20px');
  assert.equal(await page.locator('app-plugins-page').evaluate(node => node.scrollWidth > node.clientWidth + 1), false);
  await page.screenshot({ path: join(output, 'narrow-125-percent.png'), fullPage: true });
  if (!installed) {
    catalogMode = 'empty'; await page.reload();
    await page.getByRole('heading', { name: 'Загруженных пакетов пока нет', exact: true }).waitFor();
    catalogMode = 'error'; await page.reload();
    await page.getByRole('alert').getByText('Каталог плагинов недоступен.', { exact: true }).waitFor();
  } else assert.deepEqual(writes, [], 'Installed check must not write');
  assert.deepEqual(errors, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, installed, checks, writes, errors }, null, 2));
  console.log(`PASS plugins manager ${installed ? 'installed read-only' : 'isolated fixture'}: selection/search/filter, geometry/typography, ${installed ? 'zero API writes' : 'restart semantics, save failure, disabled/failed/empty/unavailable'}. ${output}`);
} catch (error) {
  console.error(error);
  await writeFile(join(output, 'failure.json'), JSON.stringify({ passed: false, error: error.stack, checks, writes, errors }, null, 2));
  for (const context of browser.contexts()) for (const page of context.pages()) await page.screenshot({ path: join(output, 'failure.png'), fullPage: true }).catch(() => {});
  throw error;
} finally {
  await browser.close();
  if (server) await new Promise(done => server.close(done));
}
