const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { chromium } = require(process.argv[2]);

(async () => {
  const [base, projectId, taskId, output, mode] = process.argv.slice(3);
  fs.mkdirSync(output, { recursive: true });
  const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  try {
    const context = await browser.newContext({ viewport: null });
    const page = await context.newPage(); page.setDefaultTimeout(30000);
    const errors = [], writes = [], payloads = [], layouts = [];
    page.on('pageerror', error => errors.push(error.message));
    const endpoint = `/api/projects/${projectId}/tasks/${taskId}/application`;
    const before = await (await page.request.get(base + endpoint)).json();
    assert.ok(before.profile.startComponents?.length, 'Use a task with explicit component selection');
    let fixture = structuredClone(before), failStart = false, releaseStart;
    fixture.canStart = true; fixture.canStop = false;
    // No write, including an unexpected background request, can reach the real API.
    await page.route('**/api/**', async route => {
      const request = route.request(), url = new URL(request.url());
      if (!['GET', 'HEAD', 'OPTIONS'].includes(request.method())) {
        writes.push(request.method() + ' ' + url.pathname);
        if (url.pathname !== endpoint + '/start' || request.method() !== 'POST') {
          return route.fulfill({ status: 409, json: { error: 'Writes blocked by UI smoke' } });
        }
        payloads.push(request.postDataJSON());
        await new Promise(resolve => { releaseStart = resolve; });
        return route.fulfill(failStart ? { status: 400, json: { error: 'Тестовый отказ запуска' } } : { json: fixture });
      }
      if (url.pathname === endpoint) return route.fulfill({ json: fixture });
      return route.continue();
    });
    if (mode === '--built') {
      const root = path.resolve('src/TodoGraph.Api/wwwroot');
      const types = { '.html': 'text/html', '.js': 'text/javascript', '.css': 'text/css', '.svg': 'image/svg+xml', '.wasm': 'application/wasm' };
      await page.route(url => url.origin === new URL(base).origin && !url.pathname.startsWith('/api/'), async route => {
        const pathname = decodeURIComponent(new URL(route.request().url()).pathname);
        const file = path.resolve(root, '.' + pathname);
        if (!file.startsWith(root + path.sep)) return route.abort();
        const target = fs.existsSync(file) && fs.statSync(file).isFile() ? file : path.join(root, 'index.html');
        return route.fulfill({ path: target, contentType: types[path.extname(target)] || 'application/octet-stream' });
      });
    }
    await page.goto(`${base}/projects/${projectId}/tasks/${taskId}`);
    await page.getByRole('button', { name: /^Приложение задачи/ }).click();
    const card = page.getByRole('region', { name: 'Приложение задачи', exact: true });
    const group = card.getByRole('group', { name: 'Компоненты для запуска' });
    const start = card.getByRole('button', { name: 'Запустить приложение', exact: true });
    const api = group.getByRole('checkbox', { name: 'ExtranetApi', exact: true });
    const web = group.getByRole('checkbox', { name: /^ExtranetWeb/ });
    const internal = group.getByRole('checkbox', { name: 'InternalApi', exact: true });
    const refresh = card.getByRole('button', { name: 'Обновить статус', exact: true });
    async function enabled(locator, value) {
      await locator.and(page.locator(value ? ':enabled' : ':disabled')).waitFor();
      assert.equal(await locator.isEnabled(), value);
    }
    await group.waitFor();
    assert.equal(await group.getByRole('checkbox', { checked: true }).count(), 0);
    await enabled(start, false);
    await web.check();
    await group.getByText('Дополнительно выберите: ExtranetApi.', { exact: true }).waitFor();
    assert.equal(await api.isChecked(), false, 'Dependencies are never silently selected');
    await enabled(start, false);
    await api.check(); await enabled(start, true);
    await refresh.click();
    assert.equal(await api.isChecked(), true, 'Same-version refresh preserves selection');
    async function submit(expected, failure = false) {
      failStart = failure; releaseStart = undefined;
      const posted = page.waitForRequest(request => request.method() === 'POST' && new URL(request.url()).pathname === endpoint + '/start');
      await start.click(); await posted;
      assert.deepEqual(payloads.at(-1), expected);
      await enabled(start, false);
      await enabled(api, false);
      const response = page.waitForResponse(response => response.request().method() === 'POST' && new URL(response.url()).pathname === endpoint + '/start');
      assert.ok(releaseStart); releaseStart(); await response;
      if (failure) await card.getByRole('alert').filter({ hasText: 'Тестовый отказ запуска' }).waitFor();
      await enabled(api, true);
    }
    await submit({ components: ['ExtranetApi', 'ExtranetWeb'] }, true);
    assert.equal(await web.isChecked(), true, 'Failure preserves explicit selection');
    await submit({ components: ['ExtranetApi', 'ExtranetWeb'] });
    await api.uncheck(); await enabled(start, false);
    await web.uncheck(); await internal.check();
    await submit({ components: ['InternalApi'] });
    await api.check(); await web.check();
    await group.getByRole('checkbox', { name: 'PublicApi', exact: true }).check();
    await submit({ components: ['ExtranetApi', 'ExtranetWeb', 'InternalApi', 'PublicApi'] });
    fixture.profile.startComponents.find(component => component.name === 'ExtranetWeb').requires = ['extranetapi'];
    fixture.profile.version += '-changed';
    await refresh.click();
    await group.getByText('Выберите хотя бы один компонент для запуска.', { exact: true }).waitFor();
    assert.equal(await group.getByRole('checkbox', { checked: true }).count(), 0);
    await web.check(); await api.check();
    await enabled(start, true);
    await web.uncheck(); await api.uncheck();
    await internal.check(); await page.reload();
    await page.getByRole('button', { name: /^Приложение задачи/ }).click();
    assert.equal(await group.getByRole('checkbox', { checked: true }).count(), 0, 'Reload does not imply consent');
    const cdp = await context.newCDPSession(page); const { windowId } = await cdp.send('Browser.getWindowForTarget');
    const long = 'Компонент_с_очень_длинным_русским_названием_для_проверки_переносов';
    fixture.profile.startComponents.push({ name: long, requires: ['ExtranetApi', 'InternalApi', 'PublicApi'] });
    fixture.profile.version += '-layout'; await refresh.click();
    await group.getByRole('checkbox', { name: new RegExp(long) }).waitFor();
    for (const size of ['wide', 'narrow']) {
      await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: size === 'wide' ? 'maximized' : 'normal' } });
      if (size === 'narrow') await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 600, height: 1000 } });
      await page.waitForFunction(narrow => narrow ? innerWidth <= 640 : innerWidth > 640, size === 'narrow');
      await group.scrollIntoViewIfNeeded();
      const layout = await group.evaluate(node => ({ overflow: node.scrollWidth > node.clientWidth + 1,
        outside: node.getBoundingClientRect().right > innerWidth + 1 || node.getBoundingClientRect().left < 0,
        fields: [...node.querySelectorAll('input')].map(item => getComputedStyle(item).fontSize),
        labels: [...node.querySelectorAll('label')].map(item => getComputedStyle(item).fontSize),
        small: [...node.querySelectorAll('small')].map(item => getComputedStyle(item).fontSize) }));
      assert.equal(layout.overflow, false); assert.equal(layout.outside, false);
      assert.ok(layout.fields.every(size => size === '16px')); assert.ok(layout.labels.every(size => size === '16px'));
      assert.ok(layout.small.every(size => size === '14px')); layouts.push({ size, ...layout });
      await page.screenshot({ path: path.join(output, `${size}.png`), fullPage: true });
    }
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
    fixture.profile.startComponents = null; fixture.profile.version += '-legacy'; await refresh.click();
    await group.waitFor({ state: 'hidden' }); await enabled(start, true);
    const legacyResponse = page.waitForResponse(response => response.request().method() === 'POST' && new URL(response.url()).pathname === endpoint + '/start');
    const legacyPost = page.waitForRequest(request => request.method() === 'POST' && new URL(request.url()).pathname === endpoint + '/start');
    await start.click(); await legacyPost; assert.deepEqual(payloads.at(-1), {}); releaseStart(); await legacyResponse;
    fixture = structuredClone(before); await refresh.click(); await group.waitFor();
    assert.equal(await group.getByRole('checkbox', { checked: true }).count(), 0);
    await enabled(start, false);
    await group.scrollIntoViewIfNeeded(); await page.screenshot({ path: path.join(output, 'actual-profile.png'), fullPage: true });
    const after = await (await page.request.get(base + endpoint)).json();
    assert.deepEqual(after.profile, before.profile, 'No saved project changes');
    assert.ok(writes.every(item => item === 'POST ' + endpoint + '/start'));
    assert.deepEqual(errors, []);
    fs.writeFileSync(path.join(output, 'result.json'), JSON.stringify({ status: 'PASS', mode: mode || 'installed', payloads, writes,
      layouts, errors, note: 'Actual task page and actual profile read. All start writes fulfilled in-browser; no real applications started. Long Russian name is a layout-only fixture.' }, null, 2));
    console.log('PASS: explicit selection, dependency validation, exact payloads, busy/error/reload/version guards, legacy, Chrome wide/narrow; no real writes.');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
