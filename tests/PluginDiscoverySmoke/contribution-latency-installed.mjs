import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const output = resolve(process.argv[2] ?? 'artifacts/wish15/discovery');
const projectName = process.argv[3] ?? 'TodoGraph';
await mkdir(output, { recursive: true });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve('artifacts/wish15/browser-runtime/node_modules/playwright/index.mjs')));
const state = { requests: [], errors: [], blockedWrites: [], samples: [] };
let browser;
try {
  browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  const context = await browser.newContext({ viewport: null });
  state.catalogPriority = process.argv.includes('--catalog-priority');
  if (state.catalogPriority) await context.addInitScript(() => {
    const fetch = globalThis.fetch;
    globalThis.fetch = function(input, init) {
      const url = new URL(typeof input === 'string' ? input : input.url ?? input.href, location.href);
      if (url.origin === location.origin && /^\/api\/plugin-catalog(?:\/|$)/.test(url.pathname) && (init?.method ?? input?.method ?? 'GET') === 'GET')
        return fetch.call(globalThis, input, { ...init, priority: 'high' });
      return fetch.call(globalThis, input, init);
    };
  });
  const page = await context.newPage();
  const installed = await context.request.get('http://127.0.0.1:5207/api/plugin-catalog/git-worktrees?projectId=37db93da-0111-4b8f-ba22-db7b003d91bb');
  state.installed = await installed.json();
  assert.equal(state.installed.available, true, 'Installed worktree owner must be available before measuring');
  await context.route('**/api/**', route => {
    if (['GET', 'HEAD', 'OPTIONS'].includes(route.request().method())) return route.continue();
    state.blockedWrites.push(route.request().url());
    return route.fulfill({ status: 405, contentType: 'application/json', body: '{}' });
  });
  const requests = new Map();
  const track = (page, tab) => {
  page.on('pageerror', error => state.errors.push(error.message));
  page.on('request', request => {
    const item = { tab, url: request.url(), started: Date.now() };
    requests.set(request, item); state.requests.push(item);
  });
  page.on('requestfinished', request => {
    const item = requests.get(request);
    if (item) { item.elapsed = Date.now() - item.started; item.timing = request.timing(); }
  });
  page.on('requestfailed', request => {
    const item = requests.get(request);
    if (item) { item.elapsed = Date.now() - item.started; item.failure = request.failure(); item.timing = request.timing(); }
  });
  };
  const open = async page => {
  await page.goto('http://127.0.0.1:5207', { waitUntil: 'domcontentloaded' });
  await page.getByRole('button', { name: `Открыть проект ${projectName}`, exact: true }).click();
  const catalog = page.locator('tg-worktree-catalog');
  await catalog.locator('.worktree-card').first().waitFor({ timeout: 30000 });
  if (process.argv.includes('--all-rows')) {
    for (let i = 0; i < 10; i++) {
      const more = catalog.getByRole('button', { name: 'Загрузить ещё', exact: true });
      if (!await more.count()) break;
      await more.click();
    }
  }
  return catalog;
  };
  track(page, 1);
  const catalog = await open(page);
  if (process.argv.includes('--two-tabs')) {
    const second = await context.newPage(); track(second, 2);
    await open(second);
    await page.bringToFront();
  }
  for (let i = 0; i < (process.argv.includes('--all-rows') ? 13 : 7); i++) {
    state.samples.push(await catalog.evaluate(owner => ({ at: Date.now(), slots: [...owner.shadowRoot.querySelectorAll('tg-contribution-slot-v2')].map(slot => ({ slot: slot.slotName, directory: slot.context.directory, discovery: slot.discovery, operations: slot.controller?.operations.size, records: slot.records.map(record => ({ pluginId: record.pluginId, state: record.state, error: record.error })) })) })));
    await writeFile(join(output, 'result.json'), JSON.stringify(state, null, 2));
    await page.waitForTimeout(10000);
  }
  await page.screenshot({ path: join(output, 'installed-observed.png'), fullPage: true });
  assert.equal(state.blockedWrites.length, 0);
} finally {
  await writeFile(join(output, 'result.json'), JSON.stringify(state, null, 2));
  await browser?.close();
}
console.log(JSON.stringify({ output, requests: state.requests.length,
  slow: state.requests.filter(item => item.elapsed > 3000).length,
  failed: state.requests.filter(item => item.failure).length,
  maxCatalogMs: Math.max(0, ...state.requests.filter(item => item.url.includes('/api/plugin-catalog')).map(item => item.elapsed ?? 0)),
  errors: state.errors }));
