import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [base, projectId, directory, evidence] = process.argv.slice(2);
assert(new URL(base).hostname === '127.0.0.1' && new URL(base).port !== '5207', 'Own isolated fixture only.');
const output = resolve(evidence, 'actions-browser'); await mkdir(output, { recursive: true });
const endpoint = `/api/projects/${projectId}/worktree/application`, url = base + endpoint, query = '?' + new URLSearchParams({ directory });
const routeUrl = `${base}/projects/${projectId}/worktree?${new URLSearchParams({ directory, tab: 'plugin:application-launch:tg-application-launch' })}`;
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/sidebar-concept-browser-82d47/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const errors = [], writes = [], checks = [];
const get = async path => { const response = await fetch(base + path); assert(response.ok, `${path}: ${response.status}`); return response.json(); };
const control = async path => { const response = await fetch(base + '/fixture/' + path, { method: 'POST' }); assert(response.ok); };
try {
  const context = await browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  await context.route('**/*', route => {
    const request = route.request(), target = new URL(request.url());
    if (target.origin !== base) return route.abort();
    if (target.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) assert(target.pathname.startsWith(endpoint + '/'), 'Unexpected mutation: ' + target.pathname);
    return route.continue();
  });
  const page = await context.newPage(); page.setDefaultTimeout(35000); page.on('pageerror', error => errors.push(error.message));
  page.on('request', request => { const target = new URL(request.url()); if (target.pathname.startsWith(endpoint + '/') && request.method() === 'POST') writes.push({ path: target.pathname, body: request.postDataJSON() }); });
  const widget = page.locator('tg-application-launch'), key = JSON.stringify(['Web', 'build-assets']);
  const card = name => widget.getByRole('article', { name: `Компонент ${name}`, exact: true });
  const start = name => card(name).getByRole('button', { name: `Запустить ${name}`, exact: true });
  const build = () => card('Web').getByRole('button', { name: 'Пересобрать UI', exact: true });
  const action = () => card('Web').getByRole('region', { name: 'Действие Пересобрать UI', exact: true });
  const refresh = () => widget.getByRole('button', { name: 'Перечитать', exact: true });
  const shot = name => page.screenshot({ path: join(output, name), type: 'png', fullPage: true });
  const operation = async state => page.waitForFunction(state => document.querySelector('tg-application-launch')?.state?.services.find(service => service.name === 'Web')?.actions?.[0]?.operation?.state === state, state);
  async function owned(name) {
    await page.waitForFunction(name => document.querySelector('tg-application-launch')?.state?.services.some(service => service.name === name && service.processIds.length && service.ports.every(port => port.state === 'Owned')), name);
    return (await get(endpoint + query)).services.find(service => service.name === name);
  }
   await page.goto(routeUrl, { waitUntil: 'domcontentloaded' }); await build().waitFor();
   await action().getByRole('heading', { name: 'Инструменты разработчика', exact: true }).waitFor();
   assert.equal(await card('Api').getByRole('button', { name: 'Пересобрать UI', exact: true }).count(), 0);
  assert.equal(await widget.getByRole('checkbox').count(), 0); assert.equal(await widget.locator('.component-card').count(), 5);
   assert(!await build().isDisabled()); assert.equal(writes.length, 0); await shot('actions-ready-wide.png');
   const missingId = '11111111-1111-4111-8111-111111111111';
   await widget.evaluate((node, operationId) => {
     const state = node.state, action = state.services.find(service => service.name === 'Web').actions[0];
     node.intent.componentActions = { [JSON.stringify(['Web', action.id])]: { body: { directory: node.directory, component: 'Web', actionId: action.id, expectedContract: action.contract, operationId, expectedProfileVersion: state.profileVersion, expectedBindingRevision: state.bindingRevision } } };
     node.save(); void node.actionCommands.reconcile(); node.requestUpdate();
   }, missingId);
   const retire = action().getByRole('button', { name: 'Снять ожидание, сохранить UUID', exact: true }); await retire.waitFor();
   assert(await build().isDisabled()); await retire.click(); assert(!await build().isDisabled());
   assert.equal(writes.length, 0);
   assert.equal(await widget.evaluate(node => node.intent.archivedComponentActions.at(-1).body.operationId), missingId);
   await page.reload({ waitUntil: 'domcontentloaded' }); await build().waitFor();
   assert(!await build().isDisabled()); assert.equal(await widget.evaluate(node => node.intent.archivedComponentActions.at(-1).body.operationId), missingId);
   checks.push('404 never auto-clears/replays; explicit local stop-wait preserves exact UUID/body across reload, sends no POST and leaves host admission unchanged');
  for (const name of ['Api', 'Web', 'Tools', 'InternalApi']) { await start(name).click(); await owned(name); }
  const before = (await get(endpoint + query)).services.filter(service => service.processIds.length);
  async function preserve() {
    const after = await get(endpoint + query);
    for (const previous of before) {
      const current = after.services.find(service => service.name === previous.name); assert.deepEqual(current.processIds, previous.processIds);
      assert.equal((await fetch(`http://127.0.0.1:${current.ports[0].port}/`)).status, 204);
    }
  }
  await control('build/wait'); await build().focus();
  await page.keyboard.press('Tab'); await page.keyboard.press('Shift+Tab');
  assert(await build().evaluate(node => node.matches(':focus-visible') && getComputedStyle(node).outlineStyle !== 'none'), 'Build action keyboard focus must be visible');
  await page.keyboard.press('Enter');
  await operation('Running'); await action().getByText('Пересобираем только ресурсы UI; процессы не перезапускаются', { exact: true }).waitFor();
  await widget.locator('.runtime-summary').getByText('Выполняется действие компонента', { exact: true }).waitFor();
  assert(await build().isDisabled()); await start('PublicApi').click(); await owned('PublicApi'); await preserve();
  await page.getByRole('button', { name: 'Изменения', exact: true }).click(); await page.getByRole('button', { name: 'Запуск', exact: true }).click();
  await operation('Running'); await action().getByRole('button', { name: 'Отменить только эту операцию', exact: true }).waitFor();
  await card('Web').locator('.service-heading').scrollIntoViewIfNeeded(); await shot('actions-running-wide.png');
  await control('build/release'); await operation('Succeeded'); await preserve();
  await card('Web').locator('.service-heading').scrollIntoViewIfNeeded(); await shot('actions-succeeded-wide.png');
  assert.equal(writes.filter(write => write.path.endsWith('/actions/run')).length, 1);
  checks.push('five independent cards, keyboard rebuild beside live UI, native progress without journal expansion, sibling Start and navigation during operation, no component PID/HTTP change or rebuild replay');

  await control('build/fail'); await build().click(); await operation('Failed');
  await action().getByText(/Сборка завершилась с ошибкой/).waitFor(); assert(!await build().isDisabled()); await preserve();
  await control('build/wait');
  const lostAck = async route => { const response = await route.fetch(); assert.equal(response.status(), 200); await route.abort('failed'); };
  await page.route(url + '/components/actions/run', lostAck); await build().click();
  await page.waitForFunction(key => document.querySelector('tg-application-launch')?.actionCommands?.errors.has(key), key);
  await page.unroute(url + '/components/actions/run', lostAck); await page.reload({ waitUntil: 'domcontentloaded' }); await operation('Running');
  await page.waitForFunction(key => !document.querySelector('tg-application-launch')?.intent?.componentActions?.[key], key);
  assert.equal(writes.filter(write => write.path.endsWith('/actions/run')).length, 3);
  await action().getByRole('button', { name: 'Отменить только эту операцию', exact: true }).click(); await operation('Cancelled'); await preserve();
  checks.push('nonzero build failure enables only explicit retry; lost acknowledgement/reload reconciles exact original UUID via GET; cancel cleans action only, no target Stop');

  await control('build/normal'); await build().click(); await operation('Succeeded');
  const failRead = route => route.fulfill({ status: 503, json: { detail: 'Owned action refresh failure' } });
  await page.route(`${url}?*`, failRead); await page.waitForFunction(() => !document.querySelector('tg-application-launch')?.reading);
  const lastRead = await widget.locator('.runtime-updated').getAttribute('datetime'); await refresh().click();
  await widget.getByRole('alert').filter({ hasText: 'Owned action refresh failure' }).waitFor();
  assert.equal(await widget.locator('.runtime-updated').getAttribute('datetime'), lastRead); assert(await build().isDisabled());
  await action().getByText('Пересобрать UI: Завершено', { exact: true }).waitFor();
  await page.unroute(`${url}?*`, failRead); await refresh().click();
  await widget.getByRole('alert').filter({ hasText: 'Owned action refresh failure' }).waitFor({ state: 'detached' });

  await control('build/throw'); await build().click(); await operation('Unknown');
  await action().getByText('Пересобрать UI: Состояние не подтверждено', { exact: true }).waitFor(); assert(await build().isDisabled());
  assert.equal(await action().locator('.decision,textarea').count(), 0); await preserve();
  await card('Web').locator('.service-heading').scrollIntoViewIfNeeded(); await shot('actions-unknown-wide.png');
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 950 } }); await page.waitForFunction(() => innerWidth < 700);
  await card('Web').locator('.service-heading').scrollIntoViewIfNeeded(); await shot('actions-narrow.png');
  const geometry = await widget.evaluate(node => ({ overflow: document.documentElement.scrollWidth > innerWidth + 1 || node.scrollWidth > node.clientWidth + 1,
    buttons: [...node.shadowRoot.querySelectorAll('.component-actions button')].map(button => getComputedStyle(button).fontSize),
    fields: [...node.shadowRoot.querySelectorAll('textarea')].map(field => getComputedStyle(field).fontSize) }));
  assert(!geometry.overflow); assert.equal(geometry.buttons.length, 11); assert(geometry.buttons.every(size => parseFloat(size) >= 14)); assert(geometry.fields.every(size => parseFloat(size) >= 16));
  assert.equal(writes.filter(write => write.path.endsWith('/components/stop')).length, 0); assert.deepEqual(errors, []);
  checks.push('failed background read retains build result and timestamp; action Unknown has error but no appeal or replay; wide/narrow semantic fonts');
  const counts = await get('/fixture/state'); assert.equal(counts.tasks, 0); assert.equal(counts.runs, 0); assert.equal(counts.requests, 0); assert.equal(counts.replies, 0);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, installed: false, realServiceManagementStarted: false, liveAInbox: false, checks, counts, errors, writes, geometry }, null, 2));
  console.log('PASS component build-only actions/visible Chrome: ' + output);
} catch (error) { for (const page of browser.contexts().flatMap(context => context.pages())) await page.screenshot({ path: join(output, 'failure.png'), type: 'png', fullPage: true }).catch(() => {}); throw error; }
finally { await browser.close(); }
