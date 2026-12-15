import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
import { importSmWeb } from './sm-source.mjs';
const { componentSummary } = await importSmWeb('summary-state.mjs');

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const output = resolve(process.argv[2]); await mkdir(output);
const base = 'http://127.0.0.1:5207', projectId = '37db93da-0111-4b8f-ba22-db7b003d91bb';
const directory = 'C:\\projects\\service-management\\.worktrees\\feature-TRAVELLINE-35154-filter-schedule-time-dropdowns';
const get = async path => { const response = await fetch(base + path); assert(response.ok, `${response.status} ${path}`); return response.json(); };
const catalog = await get('/api/plugins'), plugin = catalog.plugins.find(item => item.id === 'application-launch');
assert.equal(plugin.version, '1.2.9'); assert.equal(plugin.ownerProjectId, projectId);
for (const slot of ['repository.row-actions', 'worktree.toolbar']) assert(plugin.contributions.some(item => item.slot === slot && item.element === 'tg-application-launch-summary'));
const state = await get(`/api/projects/${projectId}/worktree/application?${new URLSearchParams({ directory })}`);
const expected = state.services.map(service => ({ name: service.name, label: componentSummary(service).label }));
assert.deepEqual(expected.map(item => item.name), ['nginx', 'ExtranetApi', 'ExtranetWeb', 'InternalApi', 'PublicApi']);
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const errors = [], writes = [], layouts = [];
try {
  const context = await browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  await context.route('**/api/**', route => {
    if (['GET', 'HEAD', 'OPTIONS'].includes(route.request().method())) return route.continue();
    writes.push(route.request().url()); return route.abort();
  });
  const page = await context.newPage(); page.setDefaultTimeout(45000); page.on('pageerror', error => errors.push(error.message));
  const shot = name => page.screenshot({ path: join(output, name + '.png'), fullPage: true });
  const row = page.locator('tg-worktree-catalog').locator(`article[data-tree=${JSON.stringify(directory)}]`);
  const summary = row.locator('tg-application-launch-summary');
  const check = async widget => {
    for (const item of expected) await widget.getByRole('listitem', { name: `${item.name}: ${item.label}`, exact: true }).waitFor();
    assert(Number.isFinite(Date.parse(await widget.locator('time').getAttribute('datetime'))));
  };
  const geometry = async label => {
    const data = await page.locator('tg-application-launch-summary').evaluateAll(nodes => ({ width: innerWidth, overflow: document.documentElement.scrollWidth > innerWidth + 1,
      widgets: nodes.map(node => ({ overflow: node.scrollWidth > node.clientWidth + 1,
        text: [...node.shadowRoot.querySelectorAll('a,button,li')].map(control => getComputedStyle(control).fontSize) })) }));
    assert(!data.overflow && data.widgets.every(widget => !widget.overflow && widget.text.every(size => parseFloat(size) >= 14))); layouts.push({ label, ...data });
  };
  await page.goto(`${base}/projects/${projectId}`, { waitUntil: 'domcontentloaded' });
  await check(summary);
  await page.locator('tg-worktree-catalog').getByRole('searchbox', { name: 'Поиск worktree' }).fill('3515');
  await geometry('list-wide'); await shot('list-wide');
  const launchLink = `/projects/${projectId}/worktree?${new URLSearchParams({ directory, tab: 'plugin:application-launch:tg-application-launch' })}`;
  assert.equal(await summary.getByRole('link', { name: 'Запуск', exact: true }).getAttribute('href'), launchLink);
  assert.deepEqual(writes, [], 'Mounting the summary must not publish decisions or launch commands.');
  // The old launch tab intentionally publishes addressed decisions for existing unknown attempts.
  // Do not open it in this read-only installed check; real click/host navigation is covered by --summary-browser.
  await page.goto(`${base}/projects/${projectId}/worktree?${new URLSearchParams({ directory, tab: 'changes' })}`, { waitUntil: 'domcontentloaded' });
  const toolbar = page.locator('app-plugin-slot[slot="worktree.toolbar"] tg-application-launch-summary');
  await check(toolbar);
  assert(state.branch, 'Native branch must be available before the settled screenshot.');
  await page.getByRole('heading', { name: state.branch, exact: true }).waitFor();
  await check(toolbar); await geometry('worktree-wide'); await shot('worktree-wide');
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 950 } });
  await page.waitForFunction(() => innerWidth < 700);
  await geometry('worktree-narrow'); await shot('worktree-narrow');
  await page.goto(`${base}/projects/${projectId}`, { waitUntil: 'domcontentloaded' }); await check(summary);
  await summary.scrollIntoViewIfNeeded();
  await geometry('list-narrow'); await shot('list-narrow');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  await page.waitForFunction(() => innerWidth > 1000);
  await summary.scrollIntoViewIfNeeded(); await shot('final-live');
  assert.deepEqual(errors, []); assert.deepEqual(writes, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, installed: true, pluginVersion: plugin.version, expected, layouts, errors, writes,
    realServiceManagementStarted: false, existingDecisionTabOpened: false, launchLinkVerified: true, navigationClickProof: 'separate actual host fixture --summary-browser', source: 'same native worktree/application GET as launch tab' }, null, 2));
  console.log('PASS installed individual application statuses/list/toolbar/wide/narrow/no writes: ' + output);
} catch (error) {
  const page = browser.contexts()[0]?.pages()[0];
  await page?.screenshot({ path: join(output, 'failure.png'), fullPage: true }).catch(() => {});
  await writeFile(join(output, 'failure.json'), JSON.stringify({ message: error.message, errors, writes, layouts }, null, 2));
  throw error;
} finally { await browser.close(); }
