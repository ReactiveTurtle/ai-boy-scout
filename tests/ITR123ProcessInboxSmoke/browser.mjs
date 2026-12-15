import { spawn } from 'node:child_process';
import { once } from 'node:events';
import { pathToFileURL } from 'node:url';
import { resolve } from 'node:path';
import assert from 'node:assert/strict';

const { chromium } = await import(pathToFileURL(resolve(process.argv[2], 'index.mjs')));
const fixture = spawn('dotnet', ['run', '--project', 'tests/ITR123ProcessInboxSmoke/ITR123ProcessInboxSmoke.csproj', '--', process.argv[3], '--serve'], {
  stdio: ['ignore', 'pipe', 'pipe'],
});
let output = '';
fixture.stderr.on('data', data => process.stderr.write(data));
let browser;
let page;
try {
  const base = await new Promise((resolve, reject) => {
    const timeout = setTimeout(() => reject(new Error('Fixture startup timeout: ' + output)), 90000);
    fixture.on('exit', code => { clearTimeout(timeout); reject(new Error(`Fixture exited: ${code}\n${output}`)); });
    fixture.stdout.on('data', data => {
      output += data;
      const match = output.match(/FIXTURE (http:\/\/127\.0\.0\.1:\d+)/);
      if (match) { clearTimeout(timeout); resolve(match[1]); }
    });
  });
  const get = async path => {
    const response = await fetch(base + path);
    assert(response.ok, `${path}: ${response.status}`);
    return response.json();
  };
  const post = async path => assert((await fetch(base + path, { method: 'POST' })).ok, path);
  const meta = await get('/fixture');
  const runPath = `/api/projects/${meta.projectId}/tasks/${meta.taskId}/process-run`;
  const before = await get(runPath);
  browser = await chromium.launch({ channel: 'msedge', headless: true });
  page = await browser.newPage({ viewport: { width: 1440, height: 1000 } });
  const refreshInbox = async () => {
    await page.getByRole('button', { name: 'Обновить', exact: true }).click();
    await page.getByRole('button', { name: 'Обновить', exact: true }).waitFor();
  };
  const waitForCards = count => page.waitForFunction(expected => [...document.querySelectorAll('.inbox-card')]
    .filter(element => element.getClientRects().length > 0).length === expected, count);
  const errors = [];
  page.on('pageerror', error => errors.push(error.message));
  page.on('response', response => { if (response.status() >= 500 && response.headers()['x-fixture'] !== 'expected') errors.push(`${response.status()} ${response.url()}`); });
  let connectionOffline = false;
  let connectionReads = 0;
  await page.route('**/process-run/agent-activity', route => {
    connectionReads++;
    return connectionOffline
      ? route.fulfill({ status: 503, headers: { 'x-fixture': 'expected' }, json: { detail: 'Expected connection outage' } })
      : route.fulfill({ json: { runId: meta.runId, stageExecutionId: meta.executionId, activity: { reasoning: null, output: null, tool: null, recent: [] } } });
  });
  let failReply = false;
  await page.route('**/api/inbox/processes/*/reply', async route => {
    if (failReply) {
      failReply = false;
      await route.fulfill({ status: 503, headers: { 'x-fixture': 'expected' }, json: { error: 'Тестовая временная ошибка. Повторите отправку.' } });
    } else await route.continue();
  });
  let frozenInbox = null;
  await page.route('**/api/inbox', route => frozenInbox ? route.fulfill({ json: frozenInbox }) : route.continue());
  await page.goto(base + '/inbox');
  const card = page.locator('.inbox-card').filter({ hasText: 'Process awaiting a reply' });
  await card.getByRole('heading', { name: 'Для продолжения нужны ваши данные' }).waitFor();
  assert.match(await card.innerText(), /Уточните родительскую ветку/);
  assert.equal(await page.locator('.inbox-count').innerText(), '2');
  const input = card.getByRole('textbox', { name: 'Ваш ответ' });
  await input.fill('feature/browser-parent');
  await page.getByRole('searchbox', { name: 'Поиск по задачам' }).fill('no matching task');
  await page.getByRole('heading', { name: 'Нет подходящих событий' }).waitFor();
  await page.getByRole('searchbox', { name: 'Поиск по задачам' }).fill('');
  assert.equal(await input.inputValue(), 'feature/browser-parent', 'Search reset the process reply draft');
  await page.getByRole('button', { name: /^Завершённые/ }).click();
  await page.getByRole('button', { name: /^Требуют внимания/ }).click();
  assert.equal(await input.inputValue(), 'feature/browser-parent', 'Switching filters reset the process reply draft');
  await page.waitForTimeout(3400);
  assert.equal(await input.inputValue(), 'feature/browser-parent', 'Polling reset the draft');
  failReply = true;
  await card.getByRole('button', { name: 'Продолжить этап' }).click();
  await card.getByRole('alert').filter({ hasText: 'Не удалось отправить ответ' }).waitFor();
  assert.equal(await input.inputValue(), 'feature/browser-parent', 'Failed reply erased the draft');
  await card.getByRole('button', { name: 'Продолжить этап' }).click();
  await card.waitFor({ state: 'hidden' });
  assert.equal(new URL(page.url()).pathname, '/inbox', 'Inbox reply navigated to task progress');
  const after = await get(runPath);
  assert.equal(after.currentStageExecutionId, before.currentStageExecutionId);
  assert.equal(after.stageExecutions.length, 1);
  assert.equal(after.stageExecutions[0].chatUrl, before.stageExecutions[0].chatUrl);
  assert.equal(after.pendingUserResponse, 'feature/browser-parent');

  await post('/fixture/wait');
  await card.getByRole('heading', { name: 'Для продолжения нужны ваши данные' }).waitFor();
  await card.getByRole('button', { name: 'Запрос непонятен' }).click();
  await card.waitFor({ state: 'hidden' });
  const reformulated = await get(runPath);
  assert.equal(reformulated.currentStageExecutionId, before.currentStageExecutionId);
  assert.equal(reformulated.stageExecutions[0].chatUrl, before.stageExecutions[0].chatUrl);
  assert.equal(reformulated.pendingUserResponse, null);
  assert(reformulated.taskLog.some(entry => entry.kind === 'UserPromptReformulationRequested'));

  await post('/fixture/wait');
  await input.fill('Draft for the old wait');
  frozenInbox = await get('/api/inbox');
  await post('/fixture/wait'); // same text, new server interaction, while the page still displays the previous card
  await card.getByRole('button', { name: 'Продолжить этап' }).click();
  await card.getByRole('alert').filter({ hasText: 'Запрос уже обработан или изменился' }).waitFor();
  assert.equal((await get(runPath)).status, 'WaitingForUser');
  assert.equal((await get(runPath)).pendingUserResponse, null);
  frozenInbox = null;
  await page.waitForFunction(() => document.querySelector('app-process-inbox-response textarea')?.value === '');
  await input.waitFor();
  assert.equal(await input.inputValue(), '', 'New wait inherited an old answer');
  await input.fill('Answer for the new wait');
  await card.getByRole('button', { name: 'Продолжить этап' }).click();
  await card.waitFor({ state: 'hidden' });

  await page.getByRole('button', { name: 'Все', exact: true }).click();
  for (const [status, label, heading] of [
    ['Blocked', 'Ошибка', 'Процесс приостановлен из-за ошибки'],
    ['Completed', 'Завершён', 'Процесс завершён'],
    ['Stopping', 'Останавливается', 'Процесс останавливается'],
    ['Stopped', 'Остановлен', 'Процесс остановлен'],
    ['WaitingForGitLabReview', 'Ожидает GitLab review', 'Процесс ожидает GitLab review'],
    ['WaitingForUser', 'Ожидает ответа', 'Для продолжения нужны ваши данные'],
  ]) {
    await post('/fixture/state/' + status);
    await card.locator('.pending-indicator').filter({ hasText: label }).waitFor();
    if (status !== 'WaitingForUser' && !await card.locator('details').evaluate(element => element.open)) {
      await card.locator('summary').click();
    }
    await card.getByRole('heading', { name: heading, exact: true }).waitFor();
    assert.equal(await card.locator('.pending-indicator').innerText(), label);
    if (status === 'Blocked' || status === 'Stopping') {
      assert.equal(await card.locator('.process-request-prompt').innerText(), `Fixture ${status} error`);
    }
    if (status !== 'WaitingForUser') {
      assert.equal(await card.getByRole('link', { name: 'Ответить в задаче' }).count(), 0);
      assert.equal(await card.getByRole('link', { name: 'Открыть задачу' }).count(), 1);
    }
    assert.equal(await page.locator('.inbox-card').count(), 2, 'A state transition duplicated the process card or removed the native request');
    await page.setViewportSize({ width: 390, height: 844 });
    assert(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), `Mobile overflow for ${status}`);
    await page.setViewportSize({ width: 1440, height: 1000 });
  }
  await post('/fixture/state/Running');
  await card.waitFor({ state: 'hidden' });
  assert.equal(await page.locator('.inbox-card').count(), 1, 'Running process remained in Inbox or native question disappeared');

  const actionResponse = await fetch(base + '/fixture/action', { method: 'POST' });
  assert(actionResponse.ok);
  const actionMeta = await actionResponse.json();
  const actionPath = `/api/projects/${actionMeta.projectId}/tasks/${actionMeta.taskId}/process-run`;
  const actionCard = page.locator('.inbox-card').filter({ hasText: 'Inbox approval form' });
  await actionCard.getByRole('textbox', { name: /Ваше имя/ }).waitFor();
  // Both real consumers of the extracted component still show the configured interaction.
  await actionCard.getByRole('link', { name: 'Открыть задачу' }).click();
  await page.locator('app-stage-interaction').getByRole('textbox', { name: /Ваше имя/ }).waitFor();
  await page.goto(base + '/inbox');
  const name = actionCard.getByRole('textbox', { name: /Ваше имя/ });
  await name.fill('Денис');
  await actionCard.getByRole('textbox', { name: 'Замечания' }).fill('Комментарий из Inbox');
  await actionCard.getByRole('button', { name: 'Принять результат' }).click();
  await actionCard.getByRole('alert').filter({ hasText: 'Документ прочитан' }).waitFor();
  assert.equal((await get(actionPath)).status, 'WaitingForUser', 'Missing required checkbox submitted');
  await actionCard.getByRole('checkbox', { name: /Документ прочитан/ }).check();
  await post(`/fixture/action/${actionMeta.taskId}/document`);
  await actionCard.getByRole('button', { name: 'Принять результат' }).click();
  await actionCard.getByRole('alert').waitFor();
  assert.equal((await get(actionPath)).status, 'WaitingForUser', 'Old document IDs approved a newer edition');
  assert.equal(await name.inputValue(), 'Денис', 'Conflict lost form input');
  await actionCard.getByRole('button', { name: 'Обновить запрос' }).click();
  await actionCard.getByRole('button', { name: 'Принять результат' }).waitFor();
  await page.setViewportSize({ width: 390, height: 844 });
  assert(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), 'Mobile form overflows');
  await actionCard.getByRole('button', { name: 'Принять результат' }).click();
  await actionCard.waitFor({ state: 'hidden' });
  const accepted = await get(actionPath);
  assert.equal(accepted.status, 'Running');
  assert.match(accepted.pendingUserResponse, /Принять результат/);
  const submittedAction = JSON.parse(accepted.pendingUserResponse.slice(accepted.pendingUserResponse.indexOf('\n') + 1));
  assert.equal(submittedAction.Values.notes, 'Комментарий из Inbox');
  assert.equal(submittedAction.Values.name, 'Денис');
  assert.equal(submittedAction.IsApproval, true);
  assert.equal(new URL(page.url()).pathname, '/inbox');

  // Reference Inbox layout: persisted connection waits remain distinct from actual process errors.
  const connectionError = 'Нет связи с OpenCode; состояние чата неизвестно. Это не подтверждённая ошибка чата. Связь и ответ в исходном чате автоматически проверяются повторно.';
  const connectionItem = {
    id: 'connection-first', kind: 'ProcessState', sessionId: 'ses_original', sessionTitle: 'Продолжение текущей задачи',
    projectDirectory: 'C:\\projects\\service-management', projectId: meta.projectId, projectTaskId: meta.taskId,
    processRunId: meta.runId, taskTitle: 'Создание почасовой услуги', taskNumber: 'TRAVELLINE-34759',
    permission: null, question: null, userPrompt: null, processStatus: 'Blocked', processError: connectionError,
  };
  frozenInbox = [connectionItem, { ...connectionItem, id: 'connection-second', sessionTitle: 'Каскад MR и послойная разработка',
    taskTitle: 'Гибкие цены при редактировании услуги', taskNumber: 'TRAVELLINE-34760' }];
  await refreshInbox();
  await page.getByRole('button', { name: /^Требуют внимания/ }).click();
  const banner = page.getByRole('status', { name: 'Связь с OpenCode' });
  await banner.waitFor();
  assert.equal(await page.getByRole('heading', { name: 'Ожидают подключения 2' }).count(), 1);
  assert.equal(await page.locator('.inbox-card:visible').count(), 2);
  assert.equal(await page.locator('.pending-indicator:visible').allTextContents().then(values => values.every(value => value === 'Ожидает связи')), true);
  assert.equal(await page.locator('.state-error:visible').count(), 0, 'Connection wait displayed as a real process error');
  const connectionCard = page.locator('.inbox-card').filter({ hasText: 'Продолжение текущей задачи' });
  assert.equal(await connectionCard.getByRole('link', { name: 'Открыть задачу' }).getAttribute('href'), `/projects/${meta.projectId}/tasks/${meta.taskId}`);
  assert.equal(await connectionCard.getByRole('link', { name: 'Все процессы' }).getAttribute('href'), '/processes');
  await page.setViewportSize({ width: 1672, height: 941 });
  await page.screenshot({ path: 'artifacts/itr153-inbox-desktop.png', fullPage: true });
  await connectionCard.locator('summary').click();
  assert.equal(await connectionCard.locator('.process-request-prompt').innerText(), connectionError);
  await refreshInbox();
  assert.equal(await connectionCard.locator('details').evaluate(element => element.open), true, 'Polling collapsed technical details');

  const writes = [];
  page.on('request', request => { if (request.method() === 'POST') writes.push(request.url()); });
  connectionOffline = true;
  const beforeCheck = connectionReads;
  await banner.getByRole('button', { name: 'Проверить связь' }).click();
  await banner.getByText(/Связь пока не восстановлена/).waitFor();
  assert.equal(connectionReads - beforeCheck, 2, 'Manual connection check did not actually probe both original chats');
  connectionOffline = false;
  await banner.getByRole('button', { name: 'Проверить связь' }).click();
  await banner.getByText(/Проверенные чаты доступны/).waitFor();
  assert.deepEqual(writes, [], 'Connection check submitted work or mutated a process');

  frozenInbox.push({ ...connectionItem, id: 'actual-error', processError: 'Ошибка в чате OpenCode: APIError: Quota exhausted', sessionTitle: 'Настоящая ошибка процесса' },
    { ...connectionItem, id: 'completed', processStatus: 'Completed', processError: null, sessionTitle: 'Завершённая задача' },
    { ...connectionItem, id: 'stopped', processStatus: 'Stopped', processError: null, sessionTitle: 'Остановленная задача' });
  await refreshInbox();
  await waitForCards(3);
  assert.equal(await page.locator('.inbox-count').innerText(), '3', 'Sidebar attention count includes completed/stopped events');
  assert.equal(await page.locator('.inbox-card:visible').count(), 3);
  assert.equal(await page.locator('.state-error:visible').count(), 1, 'Real error lost its distinct presentation');
  await page.getByRole('button', { name: /^Завершённые/ }).click();
  await waitForCards(1);
  assert.equal(await page.locator('.inbox-card:visible').count(), 1);
  assert.match(await page.locator('.inbox-card:visible').innerText(), /Завершённая задача/);
  await page.getByRole('button', { name: 'Все', exact: true }).click();
  await waitForCards(5);
  assert.equal(await page.locator('.inbox-card:visible').count(), 5);
  const search = page.getByRole('searchbox', { name: 'Поиск по задачам' });
  await search.fill('travelline-34760');
  await waitForCards(1);
  assert.equal(await page.locator('.inbox-card:visible').count(), 1);
  await search.fill('несуществующая задача');
  await page.getByRole('heading', { name: 'Нет подходящих событий' }).waitFor();
  await page.getByRole('button', { name: 'Показать все события' }).click();
  await waitForCards(5);
  assert.equal(await search.inputValue(), '');
  assert.equal(await page.locator('.inbox-card:visible').count(), 5);

  frozenInbox = [{ ...connectionItem, sessionTitle: 'Очень длинное русское название процесса с уточнением требований и последовательным разбором замечаний'.repeat(2),
    taskTitle: 'ДлиннаяПодписьБезПробелов'.repeat(8), projectDirectory: 'C:\\projects\\ОченьДлинноеНазваниеРабочейПапки'.repeat(3) }];
  await refreshInbox();
  await page.getByRole('heading', { name: /Очень длинное русское название/ }).waitFor();
  for (const width of [1440, 390]) {
    await page.setViewportSize({ width, height: 941 });
    const layout = await page.evaluate(() => {
      const host = document.querySelector('.page-host');
      const first = document.querySelector('.inbox-card');
      const rect = selector => first.querySelector(selector).getBoundingClientRect();
      const title = rect('h3'); const badge = rect('.pending-indicator');
      return { overflow: host.scrollWidth > host.clientWidth, overlap: title.left < badge.right && title.right > badge.left && title.top < badge.bottom && title.bottom > badge.top,
        searchSize: getComputedStyle(document.querySelector('input[type=search]')).fontSize,
        bodySize: getComputedStyle(first.querySelector('.task-context')).fontSize,
        buttonSize: getComputedStyle(first.querySelector('.task-link')).fontSize };
    });
    assert.equal(layout.overflow, false, `Inbox overflows at ${width}px`);
    assert.equal(layout.overlap, false, `Long title overlaps its status at ${width}px`);
    assert.equal(layout.searchSize, '16px'); assert.equal(layout.bodySize, '16px'); assert.equal(layout.buttonSize, '14px');
    if (width === 390) await page.screenshot({ path: 'artifacts/itr153-inbox-mobile.png', fullPage: true });
  }
  frozenInbox = [];
  await refreshInbox();
  await banner.waitFor({ state: 'hidden' });
  await page.getByRole('heading', { name: 'Входящих пока нет' }).waitFor();
  assert.deepEqual(errors, []);
  console.log('PASS: Edge Inbox direct reply/reformulation, same chat, polling/error/filter draft preservation, stale waits, configured approval/document conflicts; connection banner/groups, real read-only manual checks, distinct terminal errors, filters/search/counts/disclosures and empty states; desktop/mobile long Russian text and 16/14px typography; no unexpected page/HTTP errors.');
} catch (error) {
  if (page) console.error('Fixture page:', await page.locator('body').innerText());
  throw error;
} finally {
  if (browser) await browser.close();
  if (fixture.exitCode === null) {
    const stopped = once(fixture, 'exit');
    spawn('taskkill', ['/PID', String(fixture.pid), '/T', '/F'], { stdio: 'ignore' });
    await stopped;
  }
}
