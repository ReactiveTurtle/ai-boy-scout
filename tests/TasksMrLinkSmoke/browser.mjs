import assert from 'node:assert/strict';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.PLAYWRIGHT_MODULE) throw new Error('Use invoke-verify + PLAYWRIGHT_MODULE.');
const [packageDir, outputArg] = process.argv.slice(2), output = resolve(outputArg);
await mkdir(output, { recursive: false });
const bundle = await readFile(join(resolve(packageDir), 'ui/main.js'));
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const base = 'http://127.0.0.1:5207', project = '11111111-1111-1111-1111-111111111111';
const mrUrl = 'https://git.example/group/repo/-/merge_requests/12', otherUrl = 'https://git.example/group/repo/-/merge_requests/13';
const prefix = `/api/plugins/tasks/projects/${project}/jira/issues/42`;
const errors = [], writes = [], checks = []; let failLinks = false, failCandidate = false, expectedRevision = 0, releaseSecond;
let recovery = null, holdRecovery = false, releaseRecovery, loseReply = false;
const recoveryGate = new Promise(resolve => releaseRecovery = resolve), recoveryWrites = [], recoveryReceipts = new Map();
const holdSecond = new Promise(resolve => releaseSecond = resolve);
const stamp = '2026-12-16T08:00:00Z';
let page; const network = [];
try {
  const context = await browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  await context.route('**/*', async route => {
    const request = route.request(), url = new URL(request.url());
    if (url.origin !== base) return route.abort();
    if (url.pathname === '/api/plugins/tasks/assets/ui/main.js') return route.fulfill({ contentType: 'text/javascript', body: bundle });
    if (url.pathname.startsWith(prefix)) {
      if (url.pathname.endsWith('/mr-recovery') && request.method() === 'GET') return route.fulfill({ json: { recovery } });
      if (request.method() === 'POST' && url.pathname.includes('/mr-recovery')) {
        const body = request.postDataJSON(); recoveryWrites.push({ path: url.pathname, body });
        if (url.pathname.endsWith('/mr-recovery')) {
          recovery = { requestId: body.requestId, projectId: project, issueId: '42', expectedRevision: body.expectedRevision, target: body.target, state: 'WaitingDecision',
            message: 'Источник MR не подключён. Включите совместимый плагин в выбранном проекте.',
            problem: { message: 'Источник MR не подключён. Включите совместимый плагин в выбранном проекте.', decisionId: null, delivery: 'Undelivered', deliveryError: 'AInbox недоступен. Восстановите HTTP-подключение.' } };
          if (holdRecovery) await recoveryGate;
        } else if (url.pathname.endsWith('/command')) {
          assert.equal(body.action, 'publish'); recovery = { ...recovery, problem: { ...recovery.problem, decisionId: 501, delivery: 'pending', deliveryError: null } };
        } else if (url.pathname.endsWith('/reply')) {
          assert.equal(body.decisionId, 501);
          recovery = { ...recovery, state: body.optionId === 'retry' ? 'Ready' : body.optionId === 'defer' ? 'Deferred' : 'Canceled', problem: null,
            message: body.optionId === 'retry' ? 'Условия перепроверены; связь не менялась.' : 'Чтение отложено или отменено.' };
          if (loseReply) { loseReply = false; return route.abort(); }
        }
        recoveryReceipts.set(body.requestId, { requestId: body.requestId, state: 'Completed' });
        return route.fulfill({ json: { recovery } });
      }
      if (request.method() === 'POST') {
        assert.equal(url.pathname, prefix + '/worktree'); const body = request.postDataJSON(); writes.push(body);
        assert.equal(body.expectedRevision, expectedRevision); assert.equal(body.worktree.directory, 'C:/trees/match');
        return route.fulfill({ json: { requestId: body.requestId, state: 'Completed', jiraWorktree: { issueId: '42', revision: expectedRevision + 1, worktree: body.worktree } } });
      }
      if (url.pathname.endsWith('/mr-links')) return failLinks ? route.fulfill({ status: 503, json: { error: 'Ошибка актуализации ссылок' } }) : route.fulfill({ json: { urls: [mrUrl, otherUrl], observedAt: stamp } });
      if (url.pathname.endsWith('/mr-worktrees')) return failCandidate ? route.fulfill({ status: 409, json: { error: 'Source-репозиторий не подтверждён. Проверьте доступ GitLab.' } }) : route.fulfill({ json: {
        url: mrUrl, iid: 12, state: 'merged', draft: false, sourceBranch: 'feature/exact', sourceProject: 'fork/repo', sourceStatus: 'Available', observedAt: stamp, error: null,
        items: [{ directory: 'C:/trees/match', branch: 'feature/exact' }, { directory: 'C:/trees/wrong', branch: 'feature/exact' }, { directory: 'C:/trees/error', branch: 'feature/exact' }]
      } });
      if (url.pathname.endsWith('/verify')) {
        const directory = url.searchParams.get('directory');
        if (directory === 'C:/trees/wrong') await holdSecond;
        if (directory === 'C:/trees/error') return route.fulfill({ status: 429, json: { error: 'Источник занят. Повторите поиск этого MR.' } });
        const matches = directory === 'C:/trees/match';
        return route.fulfill({ json: { matches, expectedRevision, observedAt: stamp, worktree: matches ? { pluginId: 'fixture-worktrees', directory, branch: 'feature/exact', projectId: project } : null } });
      }
      throw new Error('Unexpected fixture request: ' + url.pathname);
    }
    if (url.pathname.startsWith(`/api/plugins/tasks/projects/${project}/receipts/`)) {
      const receipt = recoveryReceipts.get(url.pathname.split('/').at(-1));
      return route.fulfill({ status: receipt ? 200 : 404, json: receipt ?? { error: 'Квитанция пока не найдена.' } });
    }
    if (request.method() !== 'GET') throw new Error('No live writes allowed: ' + url.pathname);
    return route.continue();
  });
  page = await context.newPage(); page.setDefaultTimeout(45000); page.on('pageerror', error => errors.push(error.message));
  page.on('request', request => network.push({ phase: 'request', url: request.url() }));
  page.on('response', response => network.push({ phase: 'response', url: response.url(), status: response.status() }));
  page.on('requestfailed', request => network.push({ phase: 'failed', url: request.url(), error: request.failure()?.errorText }));
  await page.goto(base + '/extensions/tasks', { waitUntil: 'domcontentloaded' });
  await page.waitForFunction(() => customElements.get('tg-jira-mr-worktree'));
  await page.evaluate(project => {
    const widget = document.createElement('tg-jira-worktree'); widget.project = project;
    widget.projectChoices = [{ id: project, name: 'Тестовый проект' }];
    widget.row = { issue: { id: '42', key: 'TASK-42', title: 'Проверка явной связи Jira через MR' }, worktree: null, worktreeRevision: 0 };
    const independent = document.createElement('button'); independent.textContent = 'Соседнее действие'; independent.onclick = () => independent.dataset.clicked = 'yes';
    const container = document.createElement('main'); container.style.padding = '24px'; container.append(independent, widget); document.body.replaceChildren(container);
    widget.addEventListener('jira-worktree-changed', () => {
      if (widget.notice === 'Связь сохранена.') widget.row = { ...widget.row, worktree: { pluginId: 'fixture-worktrees', projectId: project, directory: 'C:/trees/match', branch: 'feature/exact' }, worktreeRevision: 1 };
    });
  }, project);
  const widget = page.locator('tg-jira-worktree');
  await widget.getByRole('button', { name: 'Найти по MR', exact: true }).click();
  const surface = widget.locator('tg-jira-mr-worktree');
  await surface.getByRole('button', { name: 'Найти worktree', exact: true }).first().click();
  await surface.getByRole('button', { name: 'Привязать', exact: true }).waitFor();
  await surface.getByRole('status', { name: 'Проверка репозитория worktree' }).waitFor();
  await page.getByRole('button', { name: 'Соседнее действие' }).click();
  assert.equal(await page.getByRole('button', { name: 'Соседнее действие' }).getAttribute('data-clicked'), 'yes');
  assert.equal(await surface.getByRole('link').filter({ hasText: otherUrl }).count(), 1);
  checks.push('First match visible before delayed next worktree; other MR and independent actions remain visible');
  releaseSecond(); await surface.getByText('Другой репозиторий — не подходит', { exact: true }).waitFor();
  await surface.getByText(/Источник занят/).waitFor();
  assert.equal(await surface.getByRole('button', { name: 'Привязать', exact: true }).count(), 1);
  checks.push('Wrong repo cannot bind; per-worktree error does not erase ready match');
  failLinks = true; await surface.getByRole('button', { name: 'Перечитать ссылки MR', exact: true }).click();
  await surface.locator('tg-alert').getByText('Ошибка актуализации ссылок', { exact: true }).waitFor();
  assert.equal(await surface.getByRole('button', { name: 'Привязать', exact: true }).count(), 1);
  assert.equal(await surface.evaluate(node => node.links.observedAt), stamp); checks.push('Refresh failure retains content and last success time');
  assert.equal(await surface.getByRole('button', { name: 'Привязать', exact: true }).isEnabled(), false);
  failLinks = false; await surface.getByRole('button', { name: 'Перечитать ссылки MR', exact: true }).click();
  await surface.getByRole('button', { name: 'Привязать', exact: true }).waitFor({ state: 'visible' });
  await page.waitForFunction(() => !document.querySelector('tg-jira-worktree').shadowRoot.querySelector('tg-jira-mr-worktree').readError);
  await widget.evaluate(node => node.row = { ...node.row, worktreeRevision: 1 });
  await surface.getByText('Связь изменилась. Повторите поиск этого MR.', { exact: true }).waitFor();
  assert.equal(await surface.getByRole('button', { name: 'Привязать', exact: true }).isEnabled(), false);
  checks.push('New link revision disables stale binding');
  await widget.evaluate(node => node.row = { ...node.row, worktreeRevision: 0 });
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  assert.equal((await cdp.send('Browser.getWindowBounds', { windowId })).bounds.windowState, 'maximized');
  const png = await cdp.send('Page.captureScreenshot', { format: 'png', fromSurface: true, captureBeyondViewport: false });
  await writeFile(join(output, 'fixture-partial-errors.png'), Buffer.from(png.data, 'base64'));
  await surface.getByRole('button', { name: 'Привязать', exact: true }).evaluate(button => { button.click(); button.click(); });
  await widget.getByRole('link', { name: /feature\/exact/ }).waitFor(); assert.equal(writes.length, 1);
  assert(writes[0].requestId); checks.push('Explicit double click produces one original RequestId/CAS receipt; UI reflects saved link');
  await widget.getByRole('button', { name: 'Найти по MR', exact: true }).click();
  failLinks = false; await surface.getByRole('button', { name: 'Перечитать ссылки MR', exact: true }).click();
  failCandidate = true; await surface.getByRole('button', { name: 'Найти worktree', exact: true }).first().click();
  await surface.locator('tg-alert').getByText(/Source-репозиторий не подтверждён/).waitFor();
  assert.equal(await surface.getByRole('button', { name: 'Привязать', exact: true }).count(), 0);
  checks.push('Unavailable source is an actionable error, never a successful empty result');
  const recoverySurface = surface.locator('tg-jira-mr-recovery');
  holdRecovery = true;
  await recoverySurface.getByRole('button', { name: 'Создать обращение для этого чтения', exact: true }).click();
  await recoverySurface.getByText(/Он не устанавливает и не включает код/).waitFor();
  await recoverySurface.getByRole('link', { name: 'Плагины и настройки проекта', exact: true }).waitFor();
  assert.equal(await recoverySurface.getByRole('button', { name: 'Подключение исправлено — продолжить', exact: true }).isEnabled(), false);
  const publishingPng = await cdp.send('Page.captureScreenshot', { format: 'png', fromSurface: true, captureBeyondViewport: false });
  await writeFile(join(output, 'fixture-recovery-publishing.png'), Buffer.from(publishingPng.data, 'base64'));
  checks.push('Full scoped decision is visible while request POST is held, no local consent before delivery');
  releaseRecovery(); await recoverySurface.getByText(/AInbox недоступен/).waitFor();
  const undeliveredPng = await cdp.send('Page.captureScreenshot', { format: 'png', fromSurface: true, captureBeyondViewport: false });
  await writeFile(join(output, 'fixture-recovery-undelivered.png'), Buffer.from(undeliveredPng.data, 'base64'));
  assert.equal(await recoverySurface.getByRole('button', { name: 'Отменить поиск по MR', exact: true }).isEnabled(), false);
  await recoverySurface.getByRole('button', { name: 'Повторить доставку обращения', exact: true }).click();
  await recoverySurface.getByRole('button', { name: 'Подключение исправлено — продолжить', exact: true }).waitFor();
  await page.waitForFunction(() => document.querySelector('tg-jira-worktree').shadowRoot.querySelector('tg-jira-mr-worktree').shadowRoot.querySelector('tg-jira-mr-recovery').result?.problem?.decisionId === 501);
  assert.equal(recoveryWrites.filter(item => item.path.endsWith('/mr-recovery')).length, 1);
  checks.push('Undelivered request retains same original ID through addressed delivery retry');
  // Closing/reopening the inline surface restores the server-owned waiting context.
  await widget.getByRole('button', { name: 'Закрыть', exact: true }).first().click();
  await widget.getByRole('button', { name: 'Найти по MR', exact: true }).click();
  await recoverySurface.getByText(/Обращение AInbox №501/).waitFor();
  assert.equal(recoveryWrites.filter(item => item.path.endsWith('/mr-recovery')).length, 1);
  checks.push('Reopened surface restores durable question without another create');
  failCandidate = false; loseReply = true; expectedRevision = 1;
  await recoverySurface.getByRole('button', { name: 'Подключение исправлено — продолжить', exact: true }).click();
  await recoverySurface.getByRole('heading', { name: 'Чтение восстановлено', exact: true }).waitFor();
  await surface.getByText('Уже привязан', { exact: true }).waitFor();
  assert.equal(recoveryWrites.filter(item => item.path.endsWith('/reply')).length, 1);
  assert.equal(writes.length, 1, 'Recovery must never link automatically');
  checks.push('Lost reply ACK reconciles original request and resumes read only, no duplicate reply or auto binding');
  // A different channel can answer an existing request; status polling reflects refusal.
  await widget.getByRole('button', { name: 'Закрыть', exact: true }).first().click();
  recovery = { ...recovery, state: 'Canceled', message: 'Отменено в Telegram. Связь не менялась.' };
  await widget.getByRole('button', { name: 'Найти по MR', exact: true }).click();
  await recoverySurface.getByRole('heading', { name: 'Поиск по MR отменён', exact: true }).waitFor();
  assert.equal(await recoverySurface.getByRole('button', { name: 'Повторить исходное чтение', exact: true }).count(), 0);
  checks.push('Addressed refusal from another channel is reflected without automatic resume');
  const recoveryPng = await cdp.send('Page.captureScreenshot', { format: 'png', fromSurface: true, captureBeyondViewport: false });
  await writeFile(join(output, 'fixture-recovery-canceled.png'), Buffer.from(recoveryPng.data, 'base64'));
  assert.deepEqual(errors, []);
  await writeFile(join(output, 'checks.json'), JSON.stringify({ checks, errors, fixtureWrites: writes.length, recoveryFixtureWrites: recoveryWrites.length, liveWrites: 0 }, null, 2));
  console.log('PASS visible maximized Chrome MR-link UI fixtures: ' + checks.length);
} catch (error) {
  await writeFile(join(output, 'failure.json'), JSON.stringify({ message: error.message, errors, network }, null, 2));
  if (page) await page.screenshot({ path: join(output, 'failure.png') }).catch(() => {});
  throw error;
} finally { await browser.close(); }
