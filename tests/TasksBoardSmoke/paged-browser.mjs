import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchTasksChrome } from '../TasksPluginSmoke/chrome.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.PLAYWRIGHT_MODULE) throw new Error('Use invoke-verify.ps1 + PLAYWRIGHT_MODULE.');
const [relativeOutput] = process.argv.slice(2); assert(relativeOutput);
const output = resolve(relativeOutput); await mkdir(output, { recursive: false });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
let chrome;
const requests = [], errors = [], checks = [];
const bounded = async (promise, label) => { let timer; try { return await Promise.race([promise, new Promise((_, reject) => timer = setTimeout(() => reject(new Error(label + ' timed out')), 10000))]); } finally { clearTimeout(timer); } };
try {
  chrome = await launchTasksChrome(chromium, output, 'paged-board-chrome');
  const context = await chrome.browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  const page = await context.newPage(); page.setDefaultTimeout(20000);
  page.on('pageerror', error => errors.push(error.message));
  page.on('request', request => { const url = new URL(request.url()); if (url.pathname.startsWith('/api/plugins/tasks/')) requests.push({ method: request.method(), path: url.pathname, query: url.search }); });
  await page.goto('http://127.0.0.1:5207/extensions/tasks', { waitUntil: 'domcontentloaded' });
  const monitor = page.locator('tg-jira-monitor');
  await monitor.locator('.monitor-pagination').waitFor();
  const state = () => monitor.evaluate(node => ({ key: node.filterKey, snapshotKey: node.snapshotKey, query: node.query, page: node.page, selectedStatuses: node.selectedStatuses, snapshot: structuredClone(node.snapshot) }));
  const waitReady = async () => { await monitor.evaluate(node => node.updateComplete.then(() => true)); await monitor.locator('.monitor-pagination').waitFor(); const result = await state(); assert.equal(result.key, result.snapshotKey); return result; };
  const first = await waitReady(); assert(first.snapshot.monitor.items.length <= 25); assert(first.snapshot.page.total > 25);
  assert.equal(first.snapshot.page.size, 25); assert(first.snapshot.page.mine >= first.snapshot.monitor.items.length);
  checks.push('initial API page <=25 and full assignment counts');
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  const window = await cdp.send('Browser.getWindowBounds', { windowId }); assert.equal(window.bounds.windowState, 'maximized');
  // Capture the real current OS-sized Chrome surface. Unlike Playwright screenshot,
  // this supported CDP operation does not wait indefinitely for document.fonts.ready.
  const capture = async name => { const shot = await cdp.send('Page.captureScreenshot', { format: 'png', fromSurface: true, captureBeyondViewport: false }); await writeFile(join(output, name), Buffer.from(shot.data, 'base64')); };
  await capture('jira-board.png');
  await monitor.getByRole('button', { name: 'Следующие', exact: true }).click();
  const second = await waitReady(); assert.equal(second.page, 1);
  const firstIds = new Set(first.snapshot.monitor.items.map(row => row.issue.id));
  assert(second.snapshot.monitor.items.every(row => !firstIds.has(row.issue.id)));
  const needle = second.snapshot.monitor.items[0].issue.key;
  await monitor.getByRole('searchbox', { name: 'Поиск задач Jira' }).fill(needle);
  // Debounce retains input while the new page is local-loading, without blocking controls.
  await monitor.locator('.monitor-page .preloader').waitFor();
  const found = await waitReady(); assert.equal(found.page, 0); assert.equal(found.query, needle);
  assert(found.snapshot.monitor.items.some(row => row.issue.key === needle));
  checks.push('second page fetched on demand; server search finds issue outside initial page');
  await monitor.getByRole('searchbox', { name: 'Поиск задач Jira' }).fill('');
  await monitor.locator('.monitor-page .preloader').waitFor(); await waitReady();
  const status = (await state()).snapshot.page.statuses.find(row => row.count > 0);
  await monitor.getByRole('button', { name: 'Снять всё', exact: true }).click(); await waitReady();
  await monitor.locator(`input[type="checkbox"][value=${JSON.stringify(status.id)}]`).check();
  const filtered = await waitReady(); assert.deepEqual(filtered.selectedStatuses, [status.id]); assert(filtered.snapshot.monitor.items.every(row => row.issue.statusId === status.id));
  checks.push('server status filter before paging'); await capture('jira-status-filter.png');
  let releaseOld, markOld;
  const held = new Promise(resolve => releaseOld = resolve), entered = new Promise(resolve => markOld = resolve);
  const pagesPattern = '**/api/plugins/tasks/board/jira/monitor/page?*';
  await context.route(pagesPattern, async route => {
    if (new URL(route.request().url()).searchParams.get('query') !== 'delayed-probe') return route.continue();
    markOld(); await held; try { await route.continue(); } catch { /* The old read was explicitly aborted. */ }
  });
  await monitor.getByRole('searchbox', { name: 'Поиск задач Jira' }).fill('delayed-probe'); await bounded(entered, 'Delayed read fixture admission');
  assert.equal(await monitor.locator(`input[type="checkbox"][value=${JSON.stringify(status.id)}]`).isEnabled(), true);
  await monitor.getByRole('searchbox', { name: 'Поиск задач Jira' }).fill(''); await waitReady(); releaseOld();
  await context.unroute(pagesPattern);
  const beforeFailure = await state(); let markFailure; const failedRead = new Promise(resolve => markFailure = resolve);
  await context.route(pagesPattern, route => { markFailure(); return route.fulfill({ status: 503, contentType: 'application/json', body: JSON.stringify({ error: 'Owned browser fixture: page read unavailable' }) }); });
  await monitor.evaluate(node => node.load()); await bounded(failedRead, 'Failed read fixture admission');
  assert.equal(await monitor.locator('.monitor-rows article').count(), beforeFailure.snapshot.monitor.items.length);
  assert.equal((await state()).snapshot.monitor.lastReadAt, beforeFailure.snapshot.monitor.lastReadAt);
  assert.equal(await monitor.locator('.monitor-page .preloader').count(), 0);
  await capture('jira-page-read-error.png');
  await context.unroute(pagesPattern); await monitor.evaluate(node => node.load()); await waitReady();
  checks.push('delayed old filter aborted; independent controls usable; background error retains rows/time without spinner; local recovery');
  // Open the agreed search path without submitting AI/Git/link mutations.
  const worktree = process.env.TASKS_SEARCH_ISSUE ? monitor.locator(`article[data-jira-id="${process.env.TASKS_SEARCH_ISSUE}"] tg-jira-worktree`) : monitor.locator('tg-jira-worktree').first();
  await worktree.getByRole('button', { name: 'Найти worktree с ИИ', exact: true }).click();
  await worktree.getByRole('combobox', { name: 'Проект для worktree' }).waitFor();
  const projectPicker = worktree.getByRole('combobox', { name: 'Проект для worktree' });
  const choices = await projectPicker.locator('option').evaluateAll(nodes => nodes.map(node => ({ id: node.value, text: node.textContent })));
  const selected = choices.find(row => /service.?management/i.test(row.text)) ?? choices.find(row => row.id);
  assert(selected); await projectPicker.selectOption(selected.id); await worktree.getByRole('button', { name: 'Продолжить', exact: true }).click();
  const search = worktree.locator('tg-worktree-search'); await search.getByRole('button', { name: /^(Найти кандидатов|Новый поиск)$/ }).waitFor();
  await search.locator('tg-ai-profile').getByRole('combobox', { name: 'Модель ИИ', exact: true }).waitFor();
  await capture('jira-worktree-search.png');
  const savedSearch = await search.evaluate(node => structuredClone(node.result));
  if (savedSearch?.state === 'Completed' && savedSearch.candidates.length) {
    assert.equal(await search.getByRole('button', { name: 'Привязать', exact: true }).count(), savedSearch.candidates.length);
    await capture('jira-worktree-candidates.png'); checks.push('persisted real candidate with explicit Bind action, no automatic link');
  }
  checks.push('search asks project first, exposes profile, does not submit on mount');
  assert.deepEqual(requests.filter(row => row.method !== 'GET'), []);
  assert.deepEqual(requests.filter(row => row.path === '/api/plugins/tasks/board/jira/monitor'), []);
  assert.deepEqual(errors, []);
  await worktree.getByRole('button', { name: 'Закрыть', exact: true }).click();
  await monitor.getByRole('button', { name: 'Все статусы', exact: true }).click(); await waitReady();
  // The initial real capture can precede local icon-font completion. Capture the
  // final healthy board too, after all UI operations; never alter fonts or viewport.
  await capture('jira-board-final.png');
  const dimensions = await monitor.evaluate(node => { const heading = node.renderRoot.querySelector('.monitor-heading').getBoundingClientRect(), filters = node.renderRoot.querySelector('.monitor-filters').getBoundingClientRect(); return { panelHeightBeforeCards: filters.bottom - heading.top, headingHeight: heading.height, filterHeight: filters.height, fontSize: getComputedStyle(node).fontSize }; });
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, installed: true, readOnly: true, controlledReadFixtures: true, screenshotMethod: 'CDP real current surface, no resize/emulation', window, dimensions, checks, requests, errors, unverified: ['live LLM search', 'link mutation'] }, null, 2));
} catch (error) { await writeFile(join(output, 'failure.json'), JSON.stringify({ passed: false, error: error.stack, checks, requests, errors }, null, 2)); throw error; }
finally { await chrome?.close(); }
