import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchTasksChrome } from '../TasksPluginSmoke/chrome.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.PLAYWRIGHT_MODULE) throw new Error('Use invoke-verify.ps1 + PLAYWRIGHT_MODULE.');
const [relativeOutput] = process.argv.slice(2); assert(relativeOutput);
const output = resolve(relativeOutput); await mkdir(output, { recursive: false });
const base = 'http://127.0.0.1:5207', project = '37db93da-0111-4b8f-ba22-db7b003d91bb', issue = '1205487';
const searchPath = `/api/plugins/tasks/projects/${project}/jira/issues/${issue}/search`, pagePath = '/api/plugins/tasks/board/jira/monitor/page';
const readOriginal = async () => { const response = await fetch(base + searchPath, { signal: AbortSignal.timeout(10000) }); assert.equal(response.status, 200); return response.json(); };
const original = await readOriginal();
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
let chrome, releaseAck, enterPost, fixtureId, input, ackDelivered = false;
let state = 'Queued', postCount = 0, fixtureReplies = 0;
const requests = [], forbidden = [], errors = [], checks = [], resources = [];
let page;
const entered = new Promise(resolve => enterPost = resolve), heldAck = new Promise(resolve => releaseAck = resolve);
const bounded = async (promise, label) => { let timer; try { return await Promise.race([promise, new Promise((_, reject) => timer = setTimeout(() => reject(new Error(label + ' timed out')), 10000))]); } finally { clearTimeout(timer); } };
const problem = () => state === 'WaitingDecision' ? { code: 'OwnedBrowserFixture', message: 'Контрольный сценарий: каталог поиска временно недоступен. Восстановите подключение, отложите или отмените исходный поиск.', decisionId: 987654321, delivery: 'pending', deliveryError: null } : null;
const job = () => ({ requestId: fixtureId, projectId: project, issueId: issue, expectedRevision: input.expectedRevision,
  state, message: state === 'Completed' ? 'Контрольный сценарий: поиск завершён, совпадений нет.' : null,
  model: input.model, variant: input.variant, pluginId: 'owned-browser-fixture', catalogAt: new Date().toISOString(), candidates: [], problem: problem() });
try {
  chrome = await launchTasksChrome(chromium, output, 'nonblocking-chrome');
  const context = await chrome.browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  await context.route('**/api/**', async route => {
    const request = route.request(), url = new URL(request.url());
    requests.push({ method: request.method(), path: url.pathname, query: url.search });
    if (request.method() === 'POST' && url.pathname === searchPath) {
      // The sole start is deliberately NOT forwarded: no production AI/session/Git.
      postCount++; input = request.postDataJSON(); fixtureId = input.requestId;
      await writeFile(join(output, 'fixture-intent.json'), JSON.stringify(input, null, 2));
      enterPost(); await heldAck;
      try { await route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify({ search: job() }) }); ackDelivered = true; }
      catch { /* The addressed input remains readable even if this ACK was aborted. */ }
      return;
    }
    if (fixtureId && request.method() === 'POST' && url.pathname === searchPath + '/' + fixtureId + '/reply') {
      const body = request.postDataJSON(); assert.equal(body.decisionId, 987654321); assert.equal(body.optionId, 'defer');
      fixtureReplies++; state = 'Deferred';
      return route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify({ search: job() }) });
    }
    if (request.method() !== 'GET') { forbidden.push({ method: request.method(), path: url.pathname }); return route.abort(); }
    if (fixtureId && (url.pathname === searchPath || url.pathname === searchPath + '/' + fixtureId))
      return route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify({ search: job() }) });
    if (fixtureId && url.pathname === pagePath) {
      const response = await route.fetch(), data = await response.json();
      data.searches = (data.searches ?? []).filter(row => row.issueId !== issue);
      if (data.monitor?.items.some(row => row.issue.id === issue)) data.searches.push({ requestId: fixtureId, projectId: project,
        issueId: issue, state, message: job().message, candidateCount: 0, problem: problem() });
      return route.fulfill({ response, json: data });
    }
    return route.continue();
  });
  page = await context.newPage(); page.setDefaultTimeout(20000); page.on('pageerror', error => errors.push(error.message));
  page.on('response', response => resources.push({ url: response.url(), status: response.status() }));
  page.on('requestfailed', request => resources.push({ url: request.url(), failure: request.failure()?.errorText }));
  await page.goto(base + '/extensions/tasks', { waitUntil: 'domcontentloaded', timeout: 60000 });
  const monitor = page.locator('tg-jira-monitor'), task = monitor.locator(`article[data-jira-id="${issue}"] tg-jira-worktree`);
  await monitor.locator('.monitor-pagination').waitFor(); await task.waitFor();
  const ready = async () => { await monitor.evaluate(node => node.updateComplete.then(() => true)); await monitor.locator('.monitor-pagination').waitFor(); };
  const modalCount = () => page.locator('dialog:modal').count();
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  const window = await cdp.send('Browser.getWindowBounds', { windowId }); assert.equal(window.bounds.windowState, 'maximized');
  const capture = async name => { const png = await cdp.send('Page.captureScreenshot', { format: 'png', fromSurface: true, captureBeyondViewport: false }); await writeFile(join(output, name), Buffer.from(png.data, 'base64')); };
  await task.getByRole('button', { name: 'Найти worktree с ИИ', exact: true }).click();
  const picker = task.getByRole('combobox', { name: 'Проект для worktree' }); await picker.waitFor(); assert.equal(await modalCount(), 0);
  await picker.selectOption(project); await task.getByRole('button', { name: 'Продолжить', exact: true }).click();
  const widget = task.locator('tg-worktree-search');
  await widget.getByRole('button', { name: /^(Найти кандидатов|Новый поиск)$/ }).click(); await bounded(entered, 'Controlled POST arrival');
  assert.equal(await task.locator('dialog').evaluate(node => node.open), false, 'Form waited for the POST acknowledgement');
  assert.equal(await modalCount(), 0); assert.equal(await page.locator('body').evaluate(node => node.inert), false);
  await task.locator('.search-overview').waitFor();
  const query = monitor.getByRole('searchbox', { name: 'Поиск задач Jira' });
  await query.fill('TRAVELLINE'); await ready();
  await monitor.getByRole('button', { name: 'Следующие', exact: true }).click(); await ready();
  assert.equal(await monitor.evaluate(node => node.page), 1);
  await monitor.getByRole('button', { name: 'Предыдущие', exact: true }).click(); await ready();
  await task.locator('.search-overview').getByText('Поиск в очереди', { exact: true }).waitFor();
  assert.equal(await task.locator('.search-overview .preloader').count(), 0, 'Queued task presented as running');
  checks.push('POST ACK held: form hidden, no modal/inert, search and pages usable; queued progress survives row unmount/remount');
  await capture('background-queued.png'); releaseAck();
  state = 'Running'; await task.locator('.search-overview').getByText('ИИ ищет совпадения', { exact: true }).waitFor();
  await task.locator('.search-overview .preloader').waitFor(); await capture('background-running.png');
  state = 'WaitingDecision'; await task.locator('.search-overview').getByRole('heading', { name: 'Как продолжить поиск' }).waitFor();
  await task.locator('.search-overview').getByRole('button', { name: 'Условия исправлены — продолжить', exact: true }).waitFor();
  assert.match(await task.locator('.search-overview').innerText(), /Контрольный сценарий: каталог/); assert.equal(await modalCount(), 0);
  await capture('background-decision.png');
  // This is an addressed command, not navigation. Observe its response and UI
  // state explicitly instead of Playwright's unrelated navigation barrier.
  const deferredResponse = page.waitForResponse(response => response.request().method() === 'POST' && response.url() === base + searchPath + '/' + fixtureId + '/reply');
  await task.locator('.search-overview').getByRole('button', { name: 'Отложить', exact: true }).click({ noWaitAfter: true });
  assert.equal((await deferredResponse).status(), 200);
  await task.locator('.search-overview').getByText('Поиск отложен', { exact: true }).waitFor();
  assert.equal(await modalCount(), 0); assert.equal(await widget.evaluate(node => node.busy), false, 'Inline decision left the newly mounted form busy');
  await task.getByRole('button', { name: 'Закрыть', exact: true }).click();
  checks.push('waiting reason and addressed AInbox choices visible inline without opening a blocking dialog');
  state = 'Completed'; await task.locator('.search-overview').getByText('Результат поиска', { exact: true }).waitFor();
  assert.equal(await task.locator('dialog').evaluate(node => node.open), false, 'Completion opened a dialog automatically');
  await task.locator('.search-overview').getByRole('button', { name: 'Посмотреть результат', exact: true }).click();
  await widget.getByText('Контрольный сценарий: поиск завершён, совпадений нет.', { exact: true }).waitFor();
  assert.equal(await modalCount(), 0); await query.fill('TRAVELLINE-35136'); await ready();
  await capture('nonmodal-result.png'); await task.getByRole('button', { name: 'Закрыть', exact: true }).click();
  checks.push('completion stays on card; explicit result panel is nonmodal and leaves board input usable');
  await page.reload({ waitUntil: 'domcontentloaded' }); await monitor.locator('.monitor-pagination').waitFor();
  await task.locator('.search-overview').getByText('Результат поиска', { exact: true }).waitFor();
  assert.equal(await modalCount(), 0); assert.equal(postCount, 1, 'Restore replayed the search');
  await capture('restored-background-board.png');
  assert.deepEqual(forbidden, []); assert.deepEqual(errors, []); assert.deepEqual(await readOriginal(), original);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, installed: true, controlledUiFixture: true,
    productionAiWrites: 0, productionLinkOrGitWrites: 0, productionOriginalUnchanged: true, originalRequestId: original.search?.requestId,
    interceptedStartPosts: postCount, interceptedFixtureReplies: fixtureReplies, ackDelivered, window, checks, requests, resources, errors,
    unverified: ['No new live AI search was started; existing server worker unchanged.', 'Live AInbox reply and real Bind not performed.'] }, null, 2));
} catch (error) {
  let ui;
  try { ui = await bounded(page.locator('tg-jira-monitor').evaluate(node => {
    const card = node.renderRoot.querySelector('article[data-jira-id="1205487"] tg-jira-worktree'), child = card?.renderRoot.querySelector('tg-worktree-search');
    return { card: card && { mode: card.mode, busy: card.searchBusy, state: card.searchState }, child: child && { busy: child.busy, loaded: child.loaded, pending: child.pending, scope: child.scope, error: child.error, readError: child.readError, result: child.result } };
  }), 'Failure UI diagnostics'); } catch { /* Preserve original failure if Chrome is unavailable. */ }
  await writeFile(join(output, 'failure.json'), JSON.stringify({ passed: false, error: error.stack, pageUrl: page?.url(), ui, checks, postCount, fixtureReplies, forbidden, requests, resources, errors }, null, 2)); throw error;
}
finally { releaseAck?.(); await chrome?.close(); }
