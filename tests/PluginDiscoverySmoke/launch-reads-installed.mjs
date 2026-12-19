import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const output = resolve(process.argv[2]), packageRoot = resolve(process.argv[3]);
await mkdir(output, { recursive: true });
const { chromium } = await import(pathToFileURL(resolve('artifacts/wish15/browser-runtime/node_modules/playwright/index.mjs')));
const result = { checks: [], blockedWrites: [], pageErrors: [] };
let browser, release;
try {
  browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  const context = await browser.newContext({ viewport: null });
  await context.route('**/api/**', route => {
    if (['GET', 'HEAD', 'OPTIONS'].includes(route.request().method())) return route.continue();
    result.blockedWrites.push(route.request().url());
    return route.fulfill({ status: 405, contentType: 'application/json', body: '{}' });
  });
  await context.addInitScript(() => {
    window.wish15Reads = { active: 0, max: 0, full: 0, indicators: 0 };
    const fetch = window.fetch;
    window.fetch = function(input, init) {
      const owner = new Error().stack.includes('/service-management-launch/assets/ui/main.js');
      if (!owner) return fetch.call(window, input, init);
      const url = new URL(typeof input === 'string' ? input : input.url ?? input.href, location.href), state = window.wish15Reads;
      if (url.pathname.endsWith('/worktree/application')) state.full++;
      if (url.pathname.endsWith('/worktree/application/indicators')) state.indicators++;
      state.active++; state.max = Math.max(state.max, state.active);
      return fetch.call(window, input, init).finally(() => state.active--);
    };
  });
  const page = await context.newPage();
  page.on('pageerror', error => result.pageErrors.push(error.message));
  const response = await context.request.get('http://127.0.0.1:5207/api/plugins/service-management-launch/assets/ui/main.js');
  const hash = bytes => createHash('sha256').update(bytes).digest('hex');
  assert.equal(response.status(), 200);
  assert.equal(hash(await response.body()), hash(await readFile(join(packageRoot, 'ui/main.js'))));
  result.checks.push('Installed JS SHA256 matches immutable package');
  await page.goto('http://127.0.0.1:5207', { waitUntil: 'domcontentloaded' });
  await page.getByRole('button', { name: 'Открыть проект ServiceManagement', exact: true }).click();
  const catalog = page.locator('tg-worktree-catalog');
  await catalog.locator('.worktree-card').first().waitFor();
  for (let i = 0; i < 10; i++) {
    const more = catalog.getByRole('button', { name: 'Загрузить ещё', exact: true });
    if (!await more.count()) break;
    await more.click();
  }
  const widgets = catalog.locator('tg-service-management-launch-summary');
  await page.waitForFunction(() => window.wish15Reads.indicators > 0);
  await widgets.filter({ has: page.locator('.indicator-group') }).first().waitFor({ state: 'attached' });
  await page.waitForTimeout(12000);
  result.background = await page.evaluate(() => ({ ...window.wish15Reads }));
  assert.equal(result.background.full, 0, 'Closed panels never read full management models');
  assert(result.background.max <= 2, JSON.stringify(result.background));
  assert(result.background.indicators > 0);
  await catalog.evaluate(owner => {
    let node = owner;
    while (node && !(node.scrollHeight > node.clientHeight && /auto|scroll/.test(getComputedStyle(node).overflowY)))
      node = node.parentElement ?? node.getRootNode()?.host;
    window.wish15Scroller = node ?? document.scrollingElement;
    window.wish15Scroller.scrollTop = 0;
  });
  await page.screenshot({ path: join(output, 'installed-live.png') });
  result.checks.push('All-row background: at most two owner reads, presentation reads only');
  if (!process.argv.includes('--live-only')) {
    const target = widgets.filter({ has: page.locator('.indicator-group') }).first();
    const directory = await target.evaluate(widget => widget.directory);
    const observed = await target.evaluate(widget => widget.indicators);
    assert(observed?.observedAt);
    await target.evaluate(widget => { window.wish15Target = widget; window.wish15Dots = [...widget.shadowRoot.querySelectorAll('.service-dot')]; });
    const search = catalog.getByRole('searchbox', { name: 'Поиск worktree' });
    await search.fill(' ');
    await page.evaluate(() => { window.wish15Scroller.scrollTop = 300; });
    const scroll = await page.evaluate(() => window.wish15Scroller.scrollTop);
    assert(scroll > 0, 'Exercise the actual scroll container, not a non-scrolling window');
    let mode = 'delay';
    const entered = Promise.withResolvers();
    await page.route('**/worktree/application/indicators?*', async route => {
      if (new URL(route.request().url()).searchParams.get('directory') !== directory) return route.continue();
      if (mode === 'delay') { entered.resolve(); await new Promise(resolve => { release = resolve; }); }
      if (mode === 'fail') return route.fulfill({ status: 503, contentType: 'application/json', body: '{"error":"Controlled indicator failure"}' });
      const value = structuredClone(observed); value.observedAt = new Date().toISOString();
      value.services = value.services.map(service => ({ name: service.name, state: service.state,
        actions: service.actions.map(action => ({ id: action.id, state: action.operation?.state ?? null })) }));
      if (mode === 'unknown') { value.services[0].state = 'Unknown'; value.services[0].actions = [{ id: 'legacy-build', state: 'Unknown' }]; }
      return route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(value) });
    });
    const refresh = () => page.evaluate(() => window.wish15Target.loadIndicators());
    const delayed = refresh(); await entered.promise;
    await page.waitForTimeout(3500);
    assert.equal(await target.evaluate(widget => widget.indicators.observedAt), observed.observedAt);
    assert(await page.evaluate(() => window.wish15Dots.every(node => node.isConnected)));
    assert.equal(await search.inputValue(), ' '); assert.equal(await page.evaluate(() => window.wish15Scroller.scrollTop), scroll);
    mode = 'pass'; release(); release = null; await delayed;
    result.checks.push('Delayed presentation read retains ready DOM/input/scroll/time and does not block independent reads');
    mode = 'fail';
    const lastGood = await target.evaluate(widget => widget.indicators.observedAt);
    await refresh();
    assert(await target.evaluate(widget => !!widget.indicatorError));
    assert.equal(await target.evaluate(widget => widget.indicators.observedAt), lastGood);
    assert(await page.evaluate(() => window.wish15Dots.every(node => node.isConnected)));
    await page.screenshot({ path: join(output, 'indicator-failure.png') });
    mode = 'unknown'; await refresh();
    assert.equal(await target.evaluate(widget => widget.indicatorError), '');
    assert.equal(await target.evaluate(widget => widget.indicators.services[0].state), 'Unknown');
    assert.equal(await target.evaluate(widget => widget.indicators.services[0].actions[0].operation.state), 'Unknown');
    result.checks.push('Failure keeps last-good; recovery preserves legacy process/action Unknown without command authority');
    await target.locator('.indicator-group').click();
    await page.waitForFunction(() => window.wish15Target.state && !window.wish15Target.reading, null, { timeout: 45000 });
    assert((await page.evaluate(() => window.wish15Reads.full)) > 0);
    const fullState = await target.evaluate(widget => widget.state);
    assert(fullState?.services);
    await page.screenshot({ path: join(output, 'full-details-open.png') });
    result.checks.push('Opening panel performs read-only full detail load; legacy/native controls use their original full model');
    await target.getByRole('button', { name: 'Закрыть', exact: true }).click();
    mode = 'delay';
    const lateEntered = Promise.withResolvers();
    await page.unroute('**/worktree/application/indicators?*');
    await page.route('**/worktree/application/indicators?*', async route => {
      if (new URL(route.request().url()).searchParams.get('directory') !== directory) return route.continue();
      lateEntered.resolve(); await new Promise(resolve => { release = resolve; });
      return route.fulfill({ status: 503, contentType: 'application/json', body: '{"error":"Late old-scope read"}' }).catch(() => {});
    });
    const late = refresh(); await lateEntered.promise;
    await page.getByRole('link', { name: 'Проекты', exact: true }).first().click();
    release(); release = null; await late;
    assert(await page.evaluate(() => !window.wish15Target.isConnected && !window.wish15Target.indicatorAbort));
    result.checks.push('Navigation cancels queued/active reads; late old-scope reply cannot update the detached widget');
    await page.unroute('**/worktree/application/indicators?*');
    await page.getByRole('button', { name: 'Открыть проект ServiceManagement', exact: true }).click();
    await catalog.locator('.worktree-card').first().waitFor();
    await page.waitForTimeout(3000);
    await page.screenshot({ path: join(output, 'installed-final.png') });
  }
  assert.deepEqual(result.blockedWrites, []); assert.deepEqual(result.pageErrors, []);
  result.passed = true;
} finally {
  release?.();
  await writeFile(join(output, 'result.json'), JSON.stringify(result, null, 2));
  await browser?.close();
}
console.log(JSON.stringify(result));
