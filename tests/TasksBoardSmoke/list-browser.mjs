import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchTasksChrome } from '../TasksPluginSmoke/chrome.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.PLAYWRIGHT_MODULE) throw new Error('Use invoke-verify.ps1 + PLAYWRIGHT_MODULE.');
const output = resolve(process.argv[2]); await mkdir(output, { recursive: false });
const base = 'http://127.0.0.1:5207', board = '/api/plugins/tasks/board/jira/monitor/page';
const get = async path => { const response = await fetch(base + path, { signal: AbortSignal.timeout(15000) }); assert.equal(response.status, 200); return response.json(); };
const chosen = await get(board + '?query=TRAVELLINE-35326');
const row = chosen.monitor.items.find(row => row.issue.key === 'TRAVELLINE-35326'); assert(row);
const summary = chosen.searches.find(search => search.issueId === row.issue.id); assert(summary?.state === 'Completed' && summary.candidateCount > 0);
const project = summary.projectId, issue = row.issue.id;
const searchPath = `/api/plugins/tasks/projects/${project}/jira/issues/${issue}/search`, original = (await get(searchPath)).search;
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
let chrome, page, fixtureId, input, releaseAck, enteredPost, fixtureState = 'Queued', posts = 0, replies = 0;
const heldAck = new Promise(resolve => releaseAck = resolve), entered = new Promise(resolve => enteredPost = resolve);
const requests = [], resources = [], errors = [], forbidden = [], checks = [];
const bounded = async (promise, label) => { let timer; try { return await Promise.race([promise, new Promise((_, reject) => timer = setTimeout(() => reject(new Error(label + ' timed out')), 15000))]); } finally { clearTimeout(timer); } };
const problem = () => fixtureState === 'WaitingDecision' ? { code: 'OwnedBrowserFixture', message: 'Контрольный сценарий: каталог поиска недоступен. Восстановите подключение, отложите или отмените поиск.', decisionId: 987654321, delivery: 'pending', deliveryError: null } : null;
const job = () => ({ ...original, requestId: fixtureId, expectedRevision: input.expectedRevision, state: fixtureState, message: fixtureState === 'Completed' ? 'Контрольный сценарий: поиск завершён.' : null,
  candidates: fixtureState === 'Completed' ? original.candidates : [], problem: problem() });
async function run() {
  chrome = await launchTasksChrome(chromium, output, 'list-chrome');
  const context = await chrome.browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  await context.route('**/api/**', async route => {
    const request = route.request(), url = new URL(request.url()); requests.push({ method: request.method(), path: url.pathname, query: url.search });
    if (request.method() === 'POST' && url.pathname === searchPath) {
      posts++; input = request.postDataJSON(); fixtureId = input.requestId;
      await writeFile(join(output, 'fixture-intent.json'), JSON.stringify(input, null, 2));
      enteredPost(); await heldAck;
      try { await route.fulfill({ status: 200, json: { search: job() } }); } catch { /* Original fixture ID remains readable after an aborted ACK. */ }
      return;
    }
    if (fixtureId && request.method() === 'POST' && url.pathname === searchPath + '/' + fixtureId + '/reply') {
      const body = request.postDataJSON(); assert.equal(body.decisionId, 987654321); assert.equal(body.optionId, 'defer');
      replies++; fixtureState = 'Deferred'; return route.fulfill({ status: 200, json: { search: job() } });
    }
    if (request.method() !== 'GET') { forbidden.push({ method: request.method(), path: url.pathname }); return route.abort(); }
    if (fixtureId && (url.pathname === searchPath || url.pathname === searchPath + '/' + fixtureId)) return route.fulfill({ status: 200, json: { search: job() } });
    if (fixtureId && url.pathname === board) {
      const response = await route.fetch(), data = await response.json(); data.searches = data.searches.filter(search => search.issueId !== issue);
      if (data.monitor.items.some(row => row.issue.id === issue)) data.searches.push({ requestId: fixtureId, projectId: project, issueId: issue, state: fixtureState, candidateCount: job().candidates.length, message: job().message, problem: problem() });
      return route.fulfill({ response, json: data });
    }
    return route.continue();
  });
  page = await context.newPage(); page.setDefaultTimeout(20000); page.on('pageerror', error => errors.push(error.message));
  page.on('response', response => resources.push({ url: response.url(), status: response.status() }));
  page.on('requestfailed', request => resources.push({ url: request.url(), failure: request.failure()?.errorText }));
  await page.goto(base + '/extensions/tasks', { waitUntil: 'domcontentloaded', timeout: 60000 });
  const monitor = page.locator('tg-jira-monitor'), task = monitor.locator(`article[data-jira-id="${issue}"] tg-jira-worktree`), widget = task.locator('tg-worktree-search');
  const ready = async () => { await monitor.evaluate(node => node.updateComplete); await monitor.locator('.monitor-pagination').waitFor(); assert(await monitor.evaluate(node => node.snapshotKey === node.filterKey)); };
  await ready(); await task.waitFor();
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  const window = await cdp.send('Browser.getWindowBounds', { windowId }); assert.equal(window.bounds.windowState, 'maximized');
  const capture = async name => {
    // Wait for this concrete local icon font, not the unbounded fonts.ready barrier.
    await page.waitForFunction(() => document.fonts.check('24px "Material Symbols Rounded"'), null, { polling: 100, timeout: 10000 });
    const image = await bounded(cdp.send('Page.captureScreenshot', { format: 'png', fromSurface: true, captureBeyondViewport: false }), 'Real Chrome capture'); await writeFile(join(output, name), Buffer.from(image.data, 'base64'));
  };
  const click = locator => locator.click({ noWaitAfter: true });
  const geometry = await monitor.evaluate(node => {
    const list = node.renderRoot.querySelector('.monitor-rows'), rows = [...list.children].slice(0, 3).map(row => { const r = row.getBoundingClientRect(); return { left: r.left, top: r.top, width: r.width, bottom: r.bottom, titleSize: getComputedStyle(row.querySelector('h3')).fontSize }; });
    return { listWidth: list.getBoundingClientRect().width, rows, overflow: document.documentElement.scrollWidth > innerWidth };
  });
  assert.equal(geometry.overflow, false); assert(geometry.rows.every(row => row.width >= geometry.listWidth - 2 && Number.parseFloat(row.titleSize) >= 16));
  assert(geometry.rows[1].top >= geometry.rows[0].bottom && geometry.rows[2].top >= geometry.rows[1].bottom);
  checks.push('real data: full-width list, complete readable titles, no horizontal overflow, existing 25/page');
  await click(task.locator('.search-overview').getByRole('button', { name: 'Посмотреть результат', exact: true }));
  await widget.locator('.search-candidates li').first().waitFor();
  assert.equal(await widget.locator('tg-ai-profile').count(), 0); assert.equal(await page.locator('dialog[open]').count(), 0);
  assert.equal(requests.filter(row => row.path.endsWith('/ai-profiles/find-worktree')).length, 0, 'Result loaded model settings');
  assert.equal(await widget.getByRole('button', { name: 'Привязать', exact: true }).count(), original.candidates.length);
  assert(await task.locator('.search-inline').evaluate(node => !node.closest('dialog') && getComputedStyle(node).position !== 'fixed'));
  assert.equal(await widget.evaluate(node => node.result.requestId), original.requestId);
  await task.locator('.search-inline').scrollIntoViewIfNeeded(); await capture('jira-inline-real-candidate.png');
  checks.push('saved real candidate beneath its own task, explanation/explicit Bind, no dialog/profile/AI writes');
  if (process.argv.includes('--preview-only')) {
    await capture('jira-inline-final.png');
    await click(task.locator('.search-inline').getByRole('button', { name: 'Закрыть', exact: true }));
    await monitor.locator('.monitor-heading').scrollIntoViewIfNeeded(); await capture('jira-list-final.png');
    assert.deepEqual((await get(searchPath)).search, original); assert.deepEqual(forbidden, []); assert.deepEqual(errors, []); assert.equal(posts, 0);
    await writeFile(join(output, 'preview.json'), JSON.stringify({ passed: true, previewOnly: true, readOnly: true, window, geometry, checks, requests, errors }, null, 2));
    return;
  }
  await click(task.locator('.search-inline').getByRole('button', { name: 'Закрыть', exact: true }));
  await click(task.getByRole('button', { name: 'Найти worktree с ИИ', exact: true }));
  const picker = task.getByRole('combobox', { name: 'Проект для worktree' }); await picker.selectOption(project);
  await click(task.getByRole('button', { name: 'Продолжить', exact: true }));
  await widget.locator('tg-ai-profile').getByRole('combobox', { name: 'Модель ИИ', exact: true }).waitFor();
  const start = widget.getByRole('button', { name: 'Найти кандидатов', exact: true }); await start.click({ trial: true });
  assert.equal(await widget.locator('.search-candidates li').count(), 0); assert.equal(await page.locator('dialog[open]').count(), 0);
  await capture('jira-inline-new-search.png');
  checks.push('new-search project/profile inline only on explicit action; previous candidates not mixed with form');
  await click(start); await bounded(entered, 'Controlled POST arrival');
  assert.equal(await task.locator('.search-inline').evaluate(node => node.hidden), true, 'Form waited for ACK');
  assert.equal(await page.locator('dialog[open]').count(), 0);
  const query = monitor.getByRole('searchbox', { name: 'Поиск задач Jira' }); await query.fill('TRAVELLINE'); await ready();
  await click(monitor.getByRole('button', { name: 'Следующие', exact: true })); await ready(); assert.equal(await monitor.evaluate(node => node.page), 1);
  await click(monitor.getByRole('button', { name: 'Предыдущие', exact: true })); await ready();
  await task.locator('.search-overview').getByText('Поиск в очереди', { exact: true }).waitFor();
  assert.equal(await task.locator('.search-overview .preloader').count(), 0); releaseAck();
  fixtureState = 'Running'; await task.locator('.search-overview').getByText('ИИ ищет совпадения', { exact: true }).waitFor();
  await task.scrollIntoViewIfNeeded(); await capture('jira-list-background.png');
  checks.push('held Start ACK: form hidden, list/search/pages available, no duplicate Start after remount; Queued distinct from Running');
  fixtureState = 'WaitingDecision'; await task.getByRole('heading', { name: 'Как продолжить поиск', exact: true }).waitFor();
  const deferred = page.waitForResponse(response => response.request().method() === 'POST' && response.url() === base + searchPath + '/' + fixtureId + '/reply');
  await click(task.getByRole('button', { name: 'Отложить', exact: true })); assert.equal((await deferred).status(), 200);
  await widget.locator('.search-state strong').filter({ hasText: 'Поиск отложен' }).waitFor();
  await widget.getByRole('button', { name: 'Продолжить исходный поиск', exact: true }).click({ trial: true });
  assert.equal(await widget.evaluate(node => node.busy), false); assert.equal(await page.locator('dialog[open]').count(), 0);
  await click(task.locator('.search-inline').getByRole('button', { name: 'Закрыть', exact: true }));
  checks.push('inline addressed defer accepted by local fixture; child mount initialized before command, busy released; no production AInbox reply');
  fixtureState = 'Completed'; await task.locator('.search-overview').getByText(`Кандидатов: ${original.candidates.length}`, { exact: true }).waitFor();
  assert.equal(await task.locator('.search-inline').evaluate(node => node.hidden), true, 'Completion opened details automatically');
  await click(task.locator('.search-overview').getByRole('button', { name: 'Посмотреть результат', exact: true }));
  await widget.locator('.search-candidates li').first().waitFor(); assert.equal(await widget.locator('tg-ai-profile').count(), 0);
  await page.reload({ waitUntil: 'domcontentloaded', timeout: 60000 }); await ready(); await task.waitFor();
  assert.equal(posts, 1); assert.equal(replies, 1); assert.equal(await page.locator('dialog[open]').count(), 0);
  assert.equal(await task.locator('tg-worktree-search').count(), 0, 'Reload eagerly loaded candidate/profile for every row');
  assert.deepEqual((await get(searchPath)).search, original); assert.deepEqual(forbidden, []); assert.deepEqual(errors, []);
  checks.push('completed inline result has no profile; reload restores summary without a second POST/eager result reads; original unchanged');
  // Restore real owner reads before taking the final user-facing screenshots.
  fixtureId = null; await page.reload({ waitUntil: 'domcontentloaded', timeout: 60000 }); await ready();
  await monitor.locator('.monitor-heading').scrollIntoViewIfNeeded(); await capture('jira-list-final.png');
  await click(task.locator('.search-overview').getByRole('button', { name: 'Посмотреть результат', exact: true }));
  await widget.locator('.search-candidates li').first().waitFor(); await task.locator('.search-inline').scrollIntoViewIfNeeded(); await capture('jira-inline-final.png');
  assert.deepEqual((await get(searchPath)).search, original);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, installed: true, realSavedCandidate: true, productionAiOrLinkWrites: 0, controlledFixture: true, interceptedStarts: posts, interceptedReplies: replies,
    originalRequestId: original.requestId, originalUnchanged: true, window, geometry, checks, requests, errors, unverified: ['No new live AI run, real AInbox reply or real Bind was performed.'] }, null, 2));
}
try { await run(); } catch (error) {
  let ui;
  try { ui = await bounded(page.locator('tg-jira-monitor').evaluate((node, id) => { const owner = node.renderRoot.querySelector(`article[data-jira-id="${id}"] tg-jira-worktree`), child = owner?.renderRoot.querySelector('tg-worktree-search'); return { mode: owner?.mode, searchHidden: owner?.searchHidden, searchForm: owner?.searchForm, state: owner?.searchState, child: child && { busy: child.busy, loaded: child.loaded, pending: child.pending, scope: child.scope, error: child.error, result: child.result } }; }, issue), 'Failure UI diagnostics'); } catch { }
  await writeFile(join(output, 'failure.json'), JSON.stringify({ passed: false, error: error.stack, pageUrl: page?.url(), ui, checks, posts, replies, requests, resources, forbidden, errors }, null, 2)); throw error;
} finally { releaseAck?.(); await chrome?.close(); }
