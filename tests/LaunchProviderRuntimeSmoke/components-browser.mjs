import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [base, projectId, directory, evidence] = process.argv.slice(2);
assert(new URL(base).hostname === '127.0.0.1' && new URL(base).port !== '5207', 'Own isolated fixture only.');
const output = resolve(evidence, 'browser'); await mkdir(output, { recursive: true });
const endpoint = `/api/projects/${projectId}/worktree/application`, url = base + endpoint;
const routeUrl = `${base}/projects/${projectId}/worktree?${new URLSearchParams({ directory, tab: 'plugin:application-launch:tg-application-launch' })}`;
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/sidebar-concept-browser-82d47/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const errors = [], writes = [], checks = [];
const allowedLaunchOrigins = new Set();
const get = async path => { const response = await fetch(base + path); assert(response.ok, `${path}: ${response.status}`); return response.json(); };
const control = async path => { const response = await fetch(base + '/fixture/' + path, { method: 'POST' }); assert(response.ok); };
const query = '?' + new URLSearchParams({ directory });
try {
  const context = await browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  await context.route('**/*', route => {
    const request = route.request(), target = new URL(request.url());
    if (target.origin !== base) return allowedLaunchOrigins.has(target.origin) && request.method() === 'GET' ? route.continue() : route.abort();
    if (target.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) {
      assert(target.pathname.startsWith(endpoint + '/'), 'Unexpected mutation: ' + target.pathname);
    }
    return route.continue();
  });
  const page = await context.newPage(); page.setDefaultTimeout(30000); page.on('pageerror', error => errors.push(error.message));
  // Request events include page-level lost-ack interception; context routes do not.
  page.on('request', request => {
    const target = new URL(request.url());
    if (target.pathname.startsWith(endpoint + '/') && request.method() === 'POST')
      writes.push({ path: target.pathname, body: request.postDataJSON() });
  });
  const widget = page.locator('tg-application-launch');
  const card = name => widget.getByRole('article', { name: `Компонент ${name}`, exact: true });
  const start = name => card(name).getByRole('button', { name: `Запустить ${name}`, exact: true });
  const stop = name => card(name).getByRole('button', { name: `Остановить ${name}`, exact: true });
  const refresh = widget.getByRole('button', { name: 'Перечитать', exact: true });
  const shot = name => page.screenshot({ path: join(output, name), type: 'png', fullPage: true });
  async function owned(name) {
    await page.waitForFunction(name => document.querySelector('tg-application-launch')?.state?.services.some(service => service.name === name && service.processIds.length && service.ports.every(port => port.state === 'Owned')), name);
    const service = (await get(endpoint + query)).services.find(service => service.name === name);
    assert.equal((await fetch(`http://127.0.0.1:${service.ports[0].port}/`)).status, 204); return service;
  }
  await page.goto(routeUrl, { waitUntil: 'domcontentloaded' }); await start('Api').waitFor();
  assert.equal(await widget.getByRole('checkbox').count(), 0);
  assert(!await start('Api').isDisabled()); assert(await start('Web').isDisabled()); assert(!await start('Tools').isDisabled());
  assert.equal(writes.length, 0); await shot('components-ready-wide.png');

  await control('component/Api/wait'); await start('Api').focus(); await page.keyboard.press('Enter');
  await card('Api').getByRole('status', { name: 'Команда Api', exact: true }).waitFor();
  assert(await start('Api').isDisabled());
  await start('Tools').click(); await owned('Tools');
  assert((await get(endpoint + query)).services.find(service => service.name === 'Api').state === 'Starting');
  await page.getByRole('button', { name: 'Изменения', exact: true }).click();
  await page.getByRole('button', { name: 'Запуск', exact: true }).click(); await card('Api').waitFor();
  await control('component/Api/release'); const api = await owned('Api');
  await start('Web').click(); await owned('Web');
  await card('Web').getByRole('status', { name: 'Ход запуска Web', exact: true }).getByText('Web: HTTP доступен', { exact: true }).waitFor();
  assert(await stop('Api').isDisabled()); await shot('components-running-wide.png');
  const apiSwagger = card('Api').getByRole('link', { name: /Swagger/ });
  await apiSwagger.waitFor(); assert.equal(await apiSwagger.getAttribute('href'), `http://localhost:${api.ports[0].port}/extranet/swagger/index.html`);
  assert.equal(await apiSwagger.getAttribute('rel'), 'noopener noreferrer');
  assert.equal(await card('Web').getByRole('link', { name: /Swagger/ }).count(), 0);
  const tools = (await get(endpoint + query)).services.find(service => service.name === 'Tools');
  assert.equal(await card('Tools').getByRole('link', { name: /Открыть ServiceManagement/ }).getAttribute('href'), `http://travelline:${tools.ports[0].port}/secure/servicemanagement/`);
  allowedLaunchOrigins.add(`http://localhost:${api.ports[0].port}`);
  const popupEvent = context.waitForEvent('page'); await apiSwagger.click(); const popup = await popupEvent;
  await popup.waitForLoadState('domcontentloaded'); assert.equal(await popup.locator('body').textContent(), 'owned-fixture-swagger'); await popup.close();
  await shot('component-links-wide.png');
  checks.push('generic component cards show explicit actual-port localhost/Swagger and local alias URLs without service-name inference; real own Swagger opens in a new tab only after click');
  checks.push('actual plugin slot/native HTTP; no checkbox/mutation on mount; immediate keyboard Start; another component usable during suspended callback; navigation; script step without expanding output; explicit dependency stop fence');

  const failRead = route => route.fulfill({ status: 503, json: { detail: 'Owned component refresh failure' } });
  await page.route(`${url}?*`, failRead);
  // Drain the already-issued successful read before pinning its last-success time.
  await page.waitForFunction(() => !document.querySelector('tg-application-launch')?.reading);
  const time = await widget.locator('.runtime-updated').getAttribute('datetime');
  await refresh.click();
  await widget.getByRole('alert').filter({ hasText: 'Owned component refresh failure' }).waitFor();
  assert.equal(await widget.locator('.runtime-updated').getAttribute('datetime'), time);
  assert(await stop('Web').isDisabled()); await card('Web').getByText('Web: HTTP доступен', { exact: true }).waitFor();
  await page.unroute(`${url}?*`, failRead); await refresh.click();
  await widget.getByRole('alert').filter({ hasText: 'Owned component refresh failure' }).waitFor({ state: 'detached' });

  const lostStop = async route => { const response = await route.fetch(); assert.equal(response.status(), 200); await route.abort('failed'); };
  await page.route(url + '/components/stop', lostStop); await stop('Web').click();
  await page.waitForFunction(() => document.querySelector('tg-application-launch')?.componentCommands?.errors.has('Web'));
  await page.unroute(url + '/components/stop', lostStop); await page.reload({ waitUntil: 'domcontentloaded' });
  await page.waitForFunction(() => document.querySelector('tg-application-launch')?.state?.services.find(service => service.name === 'Web')?.canStart);
  assert.equal(await card('Web').locator('.launch-links a').count(), 0);
  assert.deepEqual((await owned('Api')).processIds, api.processIds);
  assert.equal(writes.filter(write => write.path === endpoint + '/components/stop' && write.body.component === 'Web').length, 1);
  await start('Web').click(); await owned('Web'); assert.deepEqual((await owned('Api')).processIds, api.processIds);
  checks.push('failed refresh preserves content and last-success time; lost Stop response/reload uses original receipt GET, never second Stop; fresh Web restart preserves API PID/HTTP');

  await stop('Tools').click(); await page.waitForFunction(() => document.querySelector('tg-application-launch')?.state?.services.find(service => service.name === 'Tools')?.canStart);
  await control('component/Tools/throw');
  await start('Tools').click();
  await card('Tools').getByRole('button', { name: 'Проверить состояние', exact: true }).waitFor();
  assert.equal(await card('Tools').locator('.decision,textarea').count(), 0);
  assert(await start('Tools').isDisabled()); assert(!await stop('Web').isDisabled());
  assert(await start('Tools').isDisabled()); assert.deepEqual((await owned('Api')).processIds, api.processIds);
  await shot('components-decision-wide.png');
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 950 } });
  await page.waitForFunction(() => innerWidth < 700);
  // The host has a nested scroller: a taller-than-viewport element screenshot is clipped.
  // Capture the real visible top and addressed actions separately, without altering layout.
  await card('Tools').locator('.service-heading').scrollIntoViewIfNeeded(); await shot('components-decision-narrow.png');
  await card('Tools').getByRole('button', { name: 'Проверить состояние', exact: true }).scrollIntoViewIfNeeded(); await shot('components-status-check-narrow.png');
  await card('Api').screenshot({ path: join(output, 'components-running-narrow.png'), type: 'png' });
  const geometry = await widget.evaluate(node => ({ overflow: document.documentElement.scrollWidth > innerWidth + 1 || node.scrollWidth > node.clientWidth + 1,
    buttons: [...node.shadowRoot.querySelectorAll('.component-actions button')].map(button => getComputedStyle(button).fontSize) }));
  const actionButtons = (await get(endpoint + query)).services.reduce((count, service) => count + (service.actions?.length ?? 0), 0);
  assert(!geometry.overflow); assert(geometry.buttons.length === 7 + actionButtons && geometry.buttons.every(size => parseFloat(size) >= 14));
  const counts = await get('/fixture/state'); assert.equal(counts.tasks, 0); assert.equal(counts.runs, 0); assert.equal(counts.callbacks, 5); assert.equal(counts.requests, 0); assert.equal(counts.replies, 0);
  assert.deepEqual(errors, []);
  checks.push('component-local Unknown without appeals; status check does not authorize retry or touch sibling; wide/narrow layout and zero requests/replies');
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, installed: false, realServiceManagementStarted: false, liveAInbox: false, checks, counts, errors, writes, geometry }, null, 2));
  console.log('PASS independent component buttons/native HTTP/visible Chrome: ' + output);
} catch (error) {
  for (const page of browser.contexts().flatMap(context => context.pages())) await page.screenshot({ path: join(output, 'failure.png'), type: 'png', fullPage: true }).catch(() => {});
  throw error;
} finally { await browser.close(); }
