import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const installed = process.argv.includes('--installed');
let [base, project, output] = process.argv.slice(2);
if (installed) {
  base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207'; output = resolve(process.argv[3]);
  const response = await fetch(base + '/api/projects'); assert(response.ok); project = (await response.json())[0].id;
} else { output = resolve(output); assert(output.startsWith(resolve('artifacts/launch-provider-selection') + '\\'), 'Own fixture only'); }
await mkdir(output, { recursive: true });
const path = `/api/projects/${project}/application-launch-provider`, url = base + path;
const get = async () => { const response = await fetch(url); assert(response.ok); return response.json(); };
const before = await get();
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const errors = [], writes = [], checks = [];
try {
  const context = await browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  await context.route('**/*', route => {
    const request = route.request(), target = new URL(request.url());
    if (target.origin !== base) return route.abort();
    if (target.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) {
      writes.push({ method: request.method(), path: target.pathname });
      if (installed || !target.pathname.startsWith(path)) return route.abort();
    }
    return route.continue();
  });
  const page = await context.newPage(); page.setDefaultTimeout(20000); page.on('pageerror', error => errors.push(error.message));
  let release; const gate = new Promise(resolve => release = resolve);
  const delay = async route => { await gate; await route.continue(); };
  await page.route(url, delay);
  await page.goto(`${base}/projects/${project}/settings#launch-provider`, { waitUntil: 'domcontentloaded' });
  const panel = page.locator('app-project-launch-provider'), picker = panel.getByRole('combobox'), confirm = panel.getByRole('checkbox');
  const save = panel.getByRole('button', { name: 'Сохранить провайдера', exact: true });
  const refresh = panel.getByRole('button', { name: 'Перечитать привязку', exact: true });
  await panel.getByRole('status', { name: 'Загрузка провайдеров запуска', exact: true }).waitFor();
  await page.locator('app-project-plugins .plugin-filters').waitFor();
  assert.equal(await picker.count(), 0, 'Loading must not show an invented empty/current legacy state');
  assert.equal(await panel.locator('.spinner').evaluate(node => getComputedStyle(node).animationName), 'none');
  await shot('selector-loading.png'); release(); await picker.waitFor(); await page.unroute(url, delay);
  assert.equal(writes.length, 0); assert(await save.isDisabled());
  assert.equal(await save.locator('app-icon[name="save"]').count(), 1);
  assert.equal(await refresh.locator('app-icon[name="refresh"]').count(), 1);
  checks.push('independent area ready before delayed provider response; visual reduced-motion loading, no invented default, no GET mutations');
  const firstReadAt = await panel.locator('.selection-updated').getAttribute('datetime');
  let finishRefresh, refreshStarted;
  const refreshGate = new Promise(resolve => finishRefresh = resolve), refreshSeen = new Promise(resolve => refreshStarted = resolve);
  const refreshFailure = async route => { refreshStarted(); await refreshGate; await route.fulfill({ status: 503, json: { detail: 'Owned refresh failure; last successful data retained' } }); };
  await page.route(url, refreshFailure); await refresh.click(); await refreshSeen;
  assert.equal(await panel.getByRole('status', { name: 'Загрузка провайдеров запуска', exact: true }).count(), 0);
  assert.equal(await picker.count(), 1); assert.equal(await panel.locator('.selection-updated').getAttribute('datetime'), firstReadAt);
  if (!installed) await picker.selectOption('selection-proof');
  finishRefresh(); await panel.getByRole('alert').waitFor();
  assert.equal(await panel.locator('.selection-updated').getAttribute('datetime'), firstReadAt); assert(await save.isDisabled());
  if (!installed) assert.equal(await picker.inputValue(), 'selection-proof');
  await page.unroute(url, refreshFailure); await refresh.click();
  await page.waitForFunction(old => { const time = document.querySelector('app-project-launch-provider .selection-updated'); return time && time.getAttribute('datetime') !== old; }, firstReadAt);
  assert.equal(await panel.locator('.notice-saved').count(), 0, 'A successful read is not a saved-provider success');
  checks.push('delayed/failed background refresh retains DOM, draft and last-success time; no spinner; only a successful GET advances freshness');
  if (!installed) {
    assert.equal(before.pluginId, 'selection-alternate');
    await picker.selectOption('selection-proof'); assert.equal(writes.length, 0); assert(await save.isDisabled());
    await confirm.check();
    await page.waitForFunction(() => !document.querySelector('app-project-launch-provider button.primary').disabled);
    await confirm.focus(); await confirm.press('Tab'); assert(await save.evaluate(node => node.matches(':focus-visible')));
    let response = page.waitForResponse(response => response.url() === url && response.request().method() === 'PUT');
    await save.click(); assert.equal((await response).status(), 200);
    await panel.getByText('Провайдер сохранён для проекта и всех его worktree. Приложение не запускалось.', { exact: true }).waitFor();
    assert.equal(await panel.locator('.notice-saved').count(), 1, 'The actual save receipt must have success presentation');
    assert.equal((await get()).pluginId, 'selection-proof'); assert(await save.isDisabled());
    await shot('selector-saved.png');
    const current = await get();
    const changed = await fetch(url, { method: 'PUT', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ pluginId: 'selection-alternate', expectedRevision: current.revision, confirmed: true }) }); assert(changed.ok);
    await picker.selectOption('selection-alternate'); await confirm.check();
    response = page.waitForResponse(response => response.url() === url && response.request().method() === 'PUT');
    await save.click(); assert.equal((await response).status(), 409); await panel.getByRole('alert').waitFor();
    assert.equal(await picker.inputValue(), 'selection-alternate'); assert(await save.isDisabled()); await refresh.click();
    await panel.getByText('Актуальная привязка прочитана. Проверьте выбор перед новой отправкой.', { exact: true }).waitFor();
    assert.equal(await panel.locator('.notice-saved').count(), 0, 'Reading after CAS refusal must remain neutral');
    checks.push('explicit real binding save; selection alone no write; keyboard focus; stale CAS keeps draft and needs fresh confirmation');
    await picker.selectOption('selection-proof'); await confirm.check();
    let committed;
    const lost = async route => { if (route.request().method() !== 'PUT') return route.continue(); committed = await route.fetch(); assert.equal(committed.status(), 200); await route.abort('failed'); };
    await page.route(url, lost); await save.click(); await panel.getByRole('alert').waitFor(); assert(await save.isDisabled());
    await page.unroute(url, lost);
    const revision = (await get()).revision, count = writes.length;
    await page.reload({ waitUntil: 'domcontentloaded' }); await panel.getByText('Сохранение подтверждено повторным чтением. Приложение не запускалось.', { exact: true }).waitFor();
    assert.equal((await get()).revision, revision); assert.equal(writes.length, count); assert(!await confirm.isChecked());
    checks.push('lost committed PUT acknowledgement survives reload; GET reconciles exact revision; no replay or restored approval');
    // A local save must not freeze neighboring settings or apply a late receipt after navigation.
    await picker.selectOption('selection-alternate'); await confirm.check();
    let sentResolve, finish;
    const sent = new Promise(resolve => sentResolve = resolve), finished = new Promise(resolve => finish = resolve);
    const late = async route => {
      if (route.request().method() !== 'PUT') return route.continue();
      const response = await route.fetch(); assert.equal(response.status(), 200); sentResolve(); await finished;
      await route.fulfill({ response }).catch(() => {}); // A navigated-away browser may already have closed the response.
    };
    await page.route(url, late); await save.click(); await sent;
    await panel.getByRole('status', { name: 'Сохранение провайдера запуска', exact: true }).waitFor();
    await page.locator('app-project-plugins input').fill('nothing-selected');
    const savesBeforeNavigation = writes.length;
    await page.locator('a[href="/"]').first().click();
    await panel.waitFor({ state: 'detached' }); finish();
    await page.unroute(url, late); await page.goto(`${base}/projects/${project}/settings#launch-provider`, { waitUntil: 'domcontentloaded' });
    await panel.getByText('Сохранение подтверждено повторным чтением. Приложение не запускалось.', { exact: true }).waitFor();
    assert.equal(writes.length, savesBeforeNavigation); assert.equal((await get()).pluginId, 'selection-alternate');
    await picker.selectOption('selection-proof'); await confirm.check(); await save.click();
    await panel.getByText('Провайдер сохранён для проекта и всех его worktree. Приложение не запускалось.', { exact: true }).waitFor();
    checks.push('delayed committed save keeps neighboring search/navigation available; disposed view ignores late receipt; original draft GET reconciliation does not replay');
    // Preconditions change between displayed catalog and saving: server must refuse before binding.
    await picker.selectOption('selection-alternate'); await confirm.check();
    await enabled('selection-alternate', false);
    response = page.waitForResponse(response => response.url() === url && response.request().method() === 'PUT');
    await save.click(); assert.equal((await response).status(), 409); await panel.getByRole('alert').waitFor();
    assert.equal((await get()).pluginId, 'selection-proof'); await enabled('selection-alternate', true);
    await enabled('selection-proof', false); await page.reload({ waitUntil: 'domcontentloaded' }); await panel.getByText('Недоступен', { exact: true }).waitFor();
    assert.equal((await get()).pluginId, 'selection-proof'); assert(await save.isDisabled());
    await shot('selector-disabled.png');
    assert.equal(await panel.locator('.question,textarea,.saved-reply').count(), 0);
    assert(!/AInbox|Запросить решение|Отправить ответ/.test(await panel.innerText()));
    assert.equal((await (await fetch(base + '/fixture/inbox')).json()).count, 0);
    await enabled('selection-proof', true);
    checks.push('changed availability retains direct diagnostics/selection without appeals or automatic bind/start');
    await refresh.click(); await picker.waitFor();
    await page.evaluate(() => { window.originalSelectionSetItem = Storage.prototype.setItem; Storage.prototype.setItem = () => { throw new Error('Owned storage refusal'); }; });
    const beforeStorageRefusal = writes.length;
    await picker.selectOption('selection-alternate'); await confirm.check(); await save.click();
    await panel.getByRole('alert').filter({ hasText: 'Новое действие не отправлено.' }).waitFor();
    assert.equal(writes.length, beforeStorageRefusal, 'A side effect ran before durable browser intent was stored');
    await page.evaluate(() => { Storage.prototype.setItem = window.originalSelectionSetItem; });
    await refresh.click(); await picker.waitFor();
    checks.push('denied browser storage prevents the side effect and offers recovery without claiming success');
    // Explicit read-only presentation fixtures exercise long/missing/empty/error states without changing server data.
    const real = await get(), long = structuredClone(real);
    long.providers.find(item => item.pluginId === long.pluginId).name = 'Очень длинное русское название провайдера запуска для всего проекта и всех рабочих копий без уменьшения текста и потери основных действий';
    const display = route => route.fulfill({ json: long });
    await page.route(url, display); await page.reload({ waitUntil: 'domcontentloaded' }); await picker.waitFor(); await shot('selector-long-wide.png'); await geometry('long-wide');
    await narrow(); await geometry('long-narrow'); await shot('selector-long-narrow.png');
    await page.addStyleTag({ content: 'html { font-size: 125% !important; }' }); await geometry('long-large-text', 1.25); await shot('selector-long-large-text.png');
    await maximize(); await page.unroute(url, display);
    const empty = route => route.fulfill({ json: { pluginId: null, revision: 0, providers: [], changeDisabledReason: null } });
    await page.route(url, empty); await page.reload({ waitUntil: 'domcontentloaded' }); await panel.getByText('Прежний запуск', { exact: true }).waitFor(); assert(await save.isDisabled()); await shot('selector-empty.png'); await page.unroute(url, empty);
    const missing = route => route.fulfill({ json: { pluginId: 'missing-saved-provider', revision: 9, providers: [], changeDisabledReason: 'Сохранённая попытка Unknown' } });
    await page.route(url, missing); await page.reload({ waitUntil: 'domcontentloaded' }); await panel.getByRole('heading', { name: 'missing-saved-provider', exact: true }).waitFor(); await shot('selector-missing-unknown.png'); assert(await save.isDisabled()); await page.unroute(url, missing);
    const failure = route => route.fulfill({ status: 503, json: { detail: 'Owned provider catalog unavailable' } });
    await page.route(url, failure); await page.reload({ waitUntil: 'domcontentloaded' }); await panel.getByRole('alert').waitFor(); assert.equal(await picker.count(), 0); await shot('selector-read-error.png'); await page.unroute(url, failure);
    await panel.getByRole('button', { name: 'Повторить загрузку провайдеров', exact: true }).click(); await picker.waitFor();
    checks.push('label/wide/narrow/large-text/missing/Unknown/empty/503 display fixtures; local retry, real data not overwritten');
  }
  await geometry('wide'); await shot('selector-wide.png'); await narrow(); await geometry('narrow'); await shot('selector-narrow.png'); await maximize();
  if (installed) { assert.deepEqual(await get(), before); assert.deepEqual(writes, []); }
  assert(writes.every(item => !/\/start|\/stop|\/enabled|\/install/.test(item.path)), 'Selector started, stopped, installed or enabled something');
  assert.deepEqual(errors, []);
  await writeFile(join(output, 'browser-result.json'), JSON.stringify({ passed: true, installedReadOnly: installed, checks, writes, errors, boundLaunchChecked: false }, null, 2));
  console.log('PASS visible Chrome launch provider selector: ' + output);

  async function enabled(id, enabled) { const response = await fetch(`${base}/api/plugins/projects/${project}/${id}/enabled`, { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ enabled }) }); assert(response.ok); }
  async function shot(name) { await panel.scrollIntoViewIfNeeded(); await panel.locator('section').evaluate(node => node.scrollIntoView({ block: 'start', behavior: 'instant' })); await page.screenshot({ path: join(output, name) }); }
  async function geometry(label, scale = 1) {
    const view = await panel.evaluate(root => ({ overflow: document.documentElement.scrollWidth > innerWidth + 1,
      title: parseFloat(getComputedStyle(root.querySelector('h2')).fontSize), input: parseFloat(getComputedStyle(root.querySelector('select')).fontSize) }));
    assert(!view.overflow, JSON.stringify({ label, view })); assert.equal(view.title, 20 * scale); assert.equal(view.input, 16 * scale); checks.push({ label, ...view });
  }
  async function narrow() { const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget'); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } }); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } }); await cdp.detach(); await page.waitForFunction(() => innerWidth < 600); }
  async function maximize() { const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget'); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } }); await cdp.detach(); await page.waitForFunction(() => innerWidth >= 760); }
} catch (error) {
  for (const page of browser.contexts().flatMap(context => context.pages())) {
    await page.screenshot({ path: join(output, 'browser-failure.png') }).catch(() => {});
    await writeFile(join(output, 'browser-failure-diagnostics.json'), JSON.stringify({ url: page.url(), checks, writes, errors,
      selection: await get().catch(() => null), draft: installed ? null : await page.evaluate(key => localStorage.getItem(key), `todograph:launch-provider:${project}`).catch(() => null) }, null, 2));
  }
  throw error;
} finally { await browser.close(); }
