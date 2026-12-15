import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { readFile, mkdir } from 'node:fs/promises';
import { resolve, extname, sep } from 'node:path';
import { pathToFileURL, fileURLToPath } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Run through scripts/invoke-verify.ps1 with a unique SessionId.');
const repository = fileURLToPath(new URL('../../', import.meta.url));
const playwright = process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.USERPROFILE, '.config/opencode/node_modules/playwright/index.mjs');
const { chromium } = await import(pathToFileURL(playwright));
const output = resolve(repository, 'artifacts/task-context-tabs');
await mkdir(output, { recursive: true });
const live = process.argv.includes('--live');
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null });
const page = await context.newPage();
const cdp = await context.newCDPSession(page);
const { windowId } = await cdp.send('Browser.getWindowForTarget');
const narrowWindow = async () => {
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 500, height: 900 } });
  await page.waitForFunction(() => innerWidth <= 650);
};
const maximizeWindow = async () => {
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  await page.waitForFunction(() => innerWidth > 700);
};
page.setDefaultTimeout(15000);
const errors = [], writes = [], unknown = [];
page.on('pageerror', error => errors.push(error.message));
const labels = ['Диалог', 'Задача', 'Diff', 'Артефакты', 'История', 'Анализ', 'Приложение'];
const tab = label => page.getByRole('tab', { name: new RegExp('^' + label) });
const select = async label => {
  await tab(label).click();
  const id = await tab(label).getAttribute('aria-controls');
  await page.locator('#' + id).waitFor();
};
const current = page.locator('#task-progress-panel');
const screenshot = name => page.screenshot({ path: resolve(output, name + '.png'), fullPage: true });
const timingScreenshot = async name => {
  const context = current.locator('#task-executor-state');
  if (!await context.evaluate(el => el.open)) await context.locator(':scope > summary').click();
  const disclosure = current.locator('.execution-details');
  const open = await disclosure.evaluate(el => el.open);
  if (!open) await disclosure.locator(':scope > summary').click();
  await current.locator('app-stage-times').screenshot({ path: resolve(output, name + '.png') });
  if (!open) await disclosure.locator(':scope > summary').click();
};
const checkTabs = async () => {
  assert.deepEqual(await page.getByRole('tab').allTextContents().then(items => items.map(text => text.trim())), labels);
  assert.equal(await page.getByRole('tabpanel').count(), 1, 'Only the selected panel is exposed');
  assert.equal(await page.getByRole('tab', { selected: true }).count(), 1);
  assert.equal(await page.locator('[role=tab][tabindex="0"]').count(), 1);
  const associations = await page.getByRole('tab').evaluateAll(tabs => tabs.map(tab => {
    const panel = document.getElementById(tab.getAttribute('aria-controls'));
    return !!panel && panel.getAttribute('aria-labelledby') === tab.id;
  }));
  assert(associations.every(Boolean));
  const duplicatePanels = await page.locator('[role=tabpanel]').evaluateAll(panels => panels.filter(panel => document.querySelectorAll('#' + panel.id).length !== 1).map(panel => panel.id));
  assert.deepEqual(duplicatePanels, [], 'Tab panels have unique IDs, including against internal disclosures');
};
const checkLayout = async name => {
  const result = await page.evaluate(() => {
    const visible = el => !!el.getClientRects().length;
    const tabs = [...document.querySelectorAll('app-task-panels button')].map(el => el.getBoundingClientRect());
    const overlaps = tabs.some((a, index) => tabs.slice(index + 1).some(b => Math.min(a.right, b.right) - Math.max(a.left, b.left) > 1 && Math.min(a.bottom, b.bottom) - Math.max(a.top, b.top) > 1));
    const clipped = [...document.querySelectorAll('app-task-progress-page h1, app-task-progress-page h2, app-task-panels button, .run-card-heading .status-pill, #task-progress-panel app-stage-times td, #task-progress-panel app-stage-times th')]
      .filter(visible).filter(el => el.scrollWidth > el.clientWidth + 2 || el.scrollHeight > el.clientHeight + 2).map(el => el.textContent);
    return { overflow: document.documentElement.scrollWidth > innerWidth + 1, overlaps, clipped };
  });
  assert.deepEqual(result, { overflow: false, overlaps: false, clipped: [] }, name);
  await checkTabs();
};

let server;
try {
  if (live) {
    const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
    const projects = await (await page.request.get(base + '/api/projects')).json();
    let selected;
    for (const project of projects) {
      const tasks = await (await page.request.get(`${base}/api/projects/${project.id}/tasks`)).json();
      if (tasks.length) { selected = { project, task: tasks[0] }; break; }
    }
    assert(selected, 'No active task available for the read-only deployed check');
    await page.route('**/api/**', route => {
      if (['GET', 'HEAD', 'OPTIONS'].includes(route.request().method())) return route.continue();
      writes.push(route.request().method() + ' ' + route.request().url());
      return route.abort();
    });
    await page.goto(`${base}/projects/${selected.project.id}/tasks/${selected.task.id}`);
    await tab('Диалог').waitFor();
    await current.waitFor();
    assert.equal(await current.locator('.execution-details').evaluate(el => el.open), false);
    assert.equal(await page.locator('app-stage-times').count(), 1, 'Only one timing component is mounted');
    await checkLayout('deployed maximized');
    const measure = await page.evaluate(() => ({
      viewport: { width: innerWidth, height: innerHeight },
      tabsTop: Math.round(document.querySelector('app-task-panels').getBoundingClientRect().top),
      questionTop: document.querySelector('#task-progress-panel app-opencode-question-form h2, #task-progress-panel .waiting-copy')?.getBoundingClientRect().top ?? null,
    }));
    await screenshot('live-now-wide');
    await timingScreenshot('live-timing-wide');
    for (const label of labels.slice(1)) {
      await select(label); await checkLayout('deployed ' + label);
      assert.equal(await page.getByRole('tabpanel').getAttribute('aria-labelledby'), await tab(label).getAttribute('id'));
      assert.equal(await page.getByRole('heading', { name: 'Время выполнения', exact: true }).count(), 0, 'Timing belongs only to Now');
    }
    await select('Диалог');
    await narrowWindow();
    await checkLayout('deployed narrow'); await screenshot('live-now-narrow');
    await timingScreenshot('live-timing-narrow');
    assert.deepEqual(writes, [], 'Live task must not receive mutations');
    assert.deepEqual(errors, []);
    console.log('PASS deployed read-only task:', JSON.stringify({ title: selected.task.title, ...measure }));
  } else {
    const root = resolve(repository, 'src/TodoGraph.Api/wwwroot');
    const project = { id: 'tabs-project', name: 'Проект проверки табов', fullPath: 'C:\\projects\\tabs' };
    const task = { id: 'tabs-task', projectId: project.id, title: 'Согласование длинной русской задачи без смешивания контекстов', description: 'Исходные вводные задачи.\nОтдельный контекст, не ответ исполнителю.', initialDescription: '', images: [], isArchived: false, gitLabMergeRequestUrl: null };
    const basePath = `/api/projects/${project.id}/tasks/${task.id}`;
    const process = { id: 'tabs-process', name: 'Процесс проверки контекстов', openCodeModel: 'fixture/model', openCodePrompt: 'Instructions', blocks: [], sourceText: '', definitionRevision: 2 };
    const stages = ['Подготовка', 'Согласование результата и следующего шага с длинным русским названием', 'Локальный коммит'].map((title, i) => ({ stageId: 'stage-' + i, title, position: '1.' + (i + 1) }));
    const now = new Date().toISOString();
    const timing = { startedAt: now, updatedAt: now, processingMilliseconds: 12000, waitingMilliseconds: 3000, state: 'Waiting' };
    const execution = { executionId: 'execution-2', stageId: stages[1].stageId, blockId: 'block', stagePosition: '1.2', stageTitle: stages[1].title, sequence: 2, executionNumber: 1, chatUrl: '/api/opencode/chats/fixture', timing };
    const artifact = { id: 'document', kind: 'Markdown', name: 'Требования к доработке', content: '# Требования\n\nТекст документа для комментария.', documentType: 'Requirements', status: 'Processed', stageExecutionId: execution.executionId, createdAt: now, sourceArtifactId: null };
    const log = { sequence: 1, stageExecutionId: execution.executionId, stageId: stages[1].stageId, executionNumber: 1, kind: 'StageConclusion', text: 'Сохранённый вывод этапа.' };
    const refresh = { id: 1, runId: 'old-run', status: 'Completed', isActive: false, mode: 'MatchingStage', startedAt: now, chatUrl: '/api/opencode/chats/old-refresh', progress: null };
    let mode = 'waiting';
    const makeRun = () => {
      const status = ({ waiting: 'WaitingForUser', archived: 'WaitingForUser', structured: 'WaitingForUser', running: 'Running', next: 'Running', applied: 'Running', 'supplement-failed': 'Running', question: 'Running', permission: 'Running', blocked: 'Blocked', stopped: 'Stopped', completed: 'Completed', stopping: 'Stopping', repair: 'WaitingForFeedback', refresh: 'Stopped', 'refresh-failed': 'Stopped', supplement: 'Running' })[mode] ?? 'WaitingForUser';
      return { id: 'tabs-run', processId: process.id, projectTaskId: task.id, processName: process.name, definitionRevision: 2,
        status, stages, currentStageId: stages[mode === 'next' ? 2 : 1].stageId, currentStageExecutionId: mode === 'next' ? 'execution-3' : execution.executionId,
        stageExecutions: mode === 'next' ? [execution, { ...execution, executionId: 'execution-3', stageId: stages[2].stageId, stagePosition: '1.3', stageTitle: stages[2].title, sequence: 3 }] : [execution],
        artifacts: [artifact], taskLog: [log], workingDirectory: 'C:\\worktrees\\длинное-название-задачи', currentUserPrompt: '**Подтвердите результат** и укажите следующий шаг. Это вопрос исполнителя, не комментарий анализатору.',
        currentWaitRequestId: 'wait-id', pendingInteractionId: mode === 'structured' ? 'interaction' : null,
        currentStageWorkflow: mode === 'structured' ? { requiresApproval: true, fields: [{ id: 'decision', label: 'Решение по результату', kind: 'Multiline', required: true }], actions: [{ id: 'accept', label: 'Принять результат', isApproval: true }], transitions: [] } : null,
        currentStageCompletionCriteria: 'Результат согласован пользователем.', canChangeStageModel: false, canRequestStageResult: status === 'Blocked', currentStageResumeLogSequence: 1,
        error: status === 'Blocked' ? 'Проверочная ошибка: результат требует уточнения.' : null, gitLabMergeRequestUrl: null, hasProcessChanges: mode === 'refresh-failed',
        refresh: ['refresh', 'refresh-failed'].includes(mode) ? { ...refresh, runId: 'tabs-run', isActive: mode === 'refresh', status: mode === 'refresh' ? 'Assessing' : 'Failed', canContinue: true, mode: 'Ai', error: mode === 'refresh-failed' ? 'Оценка прервана' : null } : refresh };
    };
    const inboxItem = () => ({ id: 'fixture-request', sessionId: 'fixture', sessionTitle: 'Чат этапа', projectDirectory: project.fullPath, projectId: project.id, projectTaskId: task.id, processRunId: 'tabs-run', kind: mode === 'permission' ? 'Permission' : 'Question',
      permission: mode === 'permission' ? { id: 'permission', permission: 'external_directory', patterns: ['C:\\reference'], metadata: {}, always: [], tool: { messageID: 'm', callID: 'c' } } : null,
      question: mode === 'question' ? { id: 'question', questions: [{ header: 'Выберите дальнейший шаг', question: 'Нужен конкретный ответ по текущей работе.', options: [{ label: 'Продолжить', description: 'Только согласованный шаг' }], multiple: false, custom: true }] } : null });
    server = createServer(async (request, response) => {
      const pathname = new URL(request.url, 'http://fixture').pathname;
      const json = (value, status = 200) => { response.writeHead(status, { 'content-type': 'application/json' }); response.end(JSON.stringify(value)); };
      try {
        if (pathname.startsWith('/api/')) {
          if (request.method !== 'GET') {
            const body = []; for await (const part of request) body.push(part);
            writes.push({ path: pathname, body: Buffer.concat(body).toString('utf8') });
            if (pathname === '/api/inbox/processes/wait-id/reply') { mode = 'running'; return json(makeRun()); }
            return json({ detail: 'Unexpected fixture mutation' }, 409);
          }
          if (pathname === '/api/projects') return json([project]);
          if (pathname === '/api/processes') return json([process]);
          if (pathname === '/api/inbox/entries') return json({ items: ['question', 'permission'].includes(mode) ? [inboxItem()] : [], sourceErrors: [], nextNotificationsBefore: null });
          if (pathname === basePath) return json(task);
          if (pathname === basePath + '/git') return json({ state: 'NoDirectory', message: 'Рабочая папка ещё не указана.', observedAt: now });
          if (pathname === basePath + '/git/diff') return json({ state: 'NoDirectory', message: 'Рабочая папка ещё не указана.', files: [], capturedAt: now });
          if (pathname === basePath + '/git/comments') return json({ items: [], nextBefore: null });
          if (pathname === basePath + '/stage-automation') return json([]);
          if (pathname === basePath + '/process-run') return mode === 'no-run' ? json({ detail: 'Not started' }, 404) : json(makeRun());
          if (pathname === basePath + '/process-runs/tabs-run/artifact-comments' || pathname === basePath + '/process-run/history') return json([]);
          if (pathname === basePath + '/process-run/agent-activity') return json({ runId: 'tabs-run', stageExecutionId: execution.executionId, activity: { recent: [{ text: 'Текущая активность исполнителя', isTruncated: false }], tool: null } });
          if (pathname === basePath + '/analyses') return json({ items: [], nextCursor: null });
          if (pathname === basePath + '/observations') return json({ items: [], nextCursor: null });
          if (pathname === basePath + '/supplements') return json({ items: ['supplement', 'applied', 'supplement-failed'].includes(mode) ? [{ id: 4,
            status: mode === 'applied' ? 'Applied' : mode === 'supplement-failed' ? 'Failed' : 'Applying', source: mode === 'applied' ? 'Agent' : 'Unknown', blocksExecution: mode === 'supplement', createdAt: now, images: [], text: 'Новые вводные', chatId: null,
            reason: mode === 'applied' ? 'Принял замечание. Сохранённое решение передано в работу.' : null, error: mode === 'supplement-failed' ? 'Не удалось применить новые вводные.' : null }] : [], nextCursor: null });
          if (pathname === basePath + '/timeline') return json({ items: mode === 'no-run' ? [] : [{ id: 'entry', runSequence: 1, runId: 'tabs-run', processId: process.id, processName: process.name, kind: 'StageExecution', occurredAt: now, previousRunId: null, historical: false, current: true, execution, artifacts: [], decisions: [log] }], nextCursor: null,
            timing: { asOf: now, processingMilliseconds: 12000, waitingMilliseconds: 3000, measuredExecutions: 1, unmeasuredExecutions: 0 } });
          if (pathname === basePath + '/application') return json({ taskId: task.id, taskLabel: task.title, worktreePath: 'C:\\worktrees\\tabs', profile: { services: [], version: 'v1', startComponents: [{ name: 'UI', requires: [] }] }, services: [], canStart: true, canStop: false, observedAt: now });
          unknown.push(pathname); return json({ detail: 'Unknown fixture endpoint' }, 404);
        }
        const file = resolve(root, decodeURIComponent(pathname).replace(/^\/+/, '') || 'index.html');
        assert(file.startsWith(root + sep));
        const data = await readFile(file).catch(() => readFile(resolve(root, 'index.html')));
        response.writeHead(200, { 'content-type': ({ '.js': 'text/javascript', '.css': 'text/css', '.svg': 'image/svg+xml', '.wasm': 'application/wasm' })[extname(file)] ?? 'text/html' }); response.end(data);
      } catch (error) { console.error(error); json({ detail: String(error) }, 500); }
    });
    await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
    const url = `http://127.0.0.1:${server.address().port}/projects/${project.id}/tasks/${task.id}`;
    // Each independent fixture state starts on Now, regardless of the task's saved panel.
    const open = async value => { mode = value; task.isArchived = value === 'archived'; await page.goto(url + '?panel=progress'); await current.waitFor(); await checkTabs(); };
    const file = { name: 'draft.png', mimeType: 'image/png', buffer: Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAusB9Wl6RkAAAAAASUVORK5CYII=', 'base64') };
    const attach = async scope => { await scope.locator('input[type=file]').setInputFiles(file); await scope.getByRole('button', { name: 'Удалить изображение draft.png', exact: true }).waitFor(); };
    const preserved = async (scope, text) => { assert.equal(await scope.locator('textarea').inputValue(), text); assert(await scope.getByRole('button', { name: 'Удалить изображение draft.png', exact: true }).isVisible()); };

    await open('waiting');
    // The real question is not duplicated into the summary.
    assert.equal(await page.locator('app-task-situation .attention').innerText().then(text => text.includes('Ответьте в чате')), true);
    await select('Артефакты');
    await page.locator('app-task-situation .attention').click();
    await current.waitFor();
    await page.waitForFunction(() => document.activeElement?.matches('[chat-question]'));
    assert.equal(await page.locator('[chat-question] .waiting-copy').count(), 1);
    assert.match(await page.locator('.run-card-heading').innerText(), /Текущий этап/);
    assert.match(await page.locator('.run-card-heading').innerText(), /Согласование результата/);
    assert.equal(await page.locator('.run-card-heading').evaluate(el => !!el.closest('.transcript')), false, 'Current stage is pinned outside the scrollable feed');
    await screenshot('reference-chat-wide');
    assert(await tab('Диалог').getByRole('img', { name: 'Требуется ответ' }).isVisible());
    assert((await current.locator('.waiting-copy').boundingBox()).y < (await page.evaluate(() => innerHeight)));
    assert(await current.locator('.waiting-copy').evaluate(el => !!el.closest('.transcript')), 'Plain question belongs in the message feed');
    assert.equal((await current.locator('.run-card-heading').innerText()).split(stages[1].title).length - 1, 1);
    assert.equal(await current.locator('.run-card-heading .status-pill').count(), 1);
    assert(!/Анализ задачи|Дополнения к задаче|Журнал задачи|Процесс обновлён/.test(await current.innerText()));
    assert.equal(await current.locator('.execution-details').evaluate(el => el.open), false);
    await current.locator('#task-executor-state > summary').click();
    await current.locator('.execution-details > summary').click();
    assert(await current.getByRole('heading', { name: 'Время выполнения', exact: true }).isVisible());
    assert(await current.getByRole('rowheader', { name: 'Всего по задаче', exact: true }).isVisible());
    assert.match(await current.locator('[data-history-timing="elapsed"]').innerText(), /15/);
    await checkLayout('fixture maximized'); await screenshot('fixture-now-wide');
    await timingScreenshot('fixture-timing-wide');
    const sizes = await page.evaluate(() => ({ tab: getComputedStyle(document.querySelector('[role=tab]')).fontSize,
      input: getComputedStyle(document.querySelector('#task-progress-panel .stage-response textarea')).fontSize,
      timingValue: getComputedStyle(document.querySelector('[data-history-timing="elapsed"]')).fontSize,
      timingTitle: getComputedStyle(document.querySelector('#execution-time-heading')).fontSize }));
    assert.deepEqual(sizes, { tab: '14px', input: '16px', timingValue: '16px', timingTitle: '24px' });
    const response = current.locator('.stage-response app-agent-context-form');
    await response.locator('textarea').fill('Ответ исполнителю'); await attach(response);
    await response.evaluate(el => el.dataset.preservationMarker = 'mounted');
    const supplement = page.locator('#task-supplement-form');
    await supplement.locator('textarea').fill('Новые вводные координатору'); await attach(supplement);
    await select('Задача');
    assert(await page.getByRole('heading', { name: 'Описание задачи', exact: true }).isVisible());
    await select('Анализ');
    const analysis = page.locator('app-task-analysis');
    await analysis.getByRole('button', { name: 'Новый анализ', exact: true }).click();
    await analysis.locator('textarea').fill('Комментарий только анализатору'); await attach(analysis);
    await select('Артефакты');
    await page.getByRole('button', { name: 'Комментарий к документу', exact: true }).click();
    const artifactForm = page.locator('app-artifact-review app-agent-context-form');
    await artifactForm.locator('textarea').fill('Замечание к документу'); await attach(artifactForm);
    await select('История');
    assert.equal(await page.getByRole('heading', { name: 'Время выполнения', exact: true }).count(), 0, 'Timing is not duplicated in History');
    assert(await page.getByRole('heading', { name: 'Журнал задачи', exact: true }).isVisible());
    assert(await page.getByRole('heading', { name: 'Чаты этапов', exact: true }).isVisible());
    assert(await page.getByText('Процесс обновлён', { exact: true }).isVisible());
    await select('Приложение');
    const component = page.getByRole('checkbox', { name: 'UI', exact: true });
    await component.check();
    for (const label of labels) { await select(label); await checkLayout('fixture ' + label); }
    assert(await component.isChecked());
    await select('Артефакты'); await preserved(artifactForm, 'Замечание к документу');
    await select('Анализ'); await preserved(analysis, 'Комментарий только анализатору');
    await select('Диалог'); await preserved(supplement, 'Новые вводные координатору');
    await preserved(response, 'Ответ исполнителю');
    assert.equal(await response.getAttribute('data-preservation-marker'), 'mounted');
    await tab('Диалог').focus();
    await page.keyboard.press('ArrowLeft'); assert(await tab('Приложение').evaluate(el => el === document.activeElement));
    await page.keyboard.press('Home'); assert(await tab('Диалог').evaluate(el => el === document.activeElement));
    await page.keyboard.press('End'); assert(await tab('Приложение').evaluate(el => el === document.activeElement));
    await page.keyboard.press('ArrowRight'); assert(await tab('Диалог').evaluate(el => el === document.activeElement));
    await page.keyboard.press('ArrowRight'); assert(await tab('Задача').evaluate(el => el === document.activeElement));
    await page.keyboard.press('ArrowLeft');
    await narrowWindow();
    for (const label of labels) { await select(label); await checkLayout('fixture narrow ' + label); }
    await select('Диалог'); await screenshot('fixture-now-narrow');
    await timingScreenshot('fixture-timing-narrow');
    await page.evaluate(() => document.documentElement.style.fontSize = '125%');
    await checkLayout('fixture narrow enlarged font');
    await maximizeWindow();

    await open('applied');
    await current.locator('.decision-event').filter({ hasText: 'Решение координатора применено' }).waitFor();
    assert(await current.locator('.decision-event').evaluate(el => !!el.closest('.transcript')));
    assert.equal(await current.locator('.message-avatar').count(), 2, 'Both roles have distinct avatars');
    await screenshot('reference-applied-event');
    await open('supplement-failed');
    await current.locator('.decision-event.event-error').waitFor();
    assert(await current.getByRole('button', { name: 'Повторить обработку', exact: true }).isEnabled());
    await screenshot('reference-failed-event');
    await open('running');
    mode = 'next';
    await page.waitForFunction(() => document.querySelector('.run-card-heading').innerText.includes('Локальный коммит'));
    assert.match(await current.locator('.run-card-heading').innerText(), /Этап 3 из 3/, 'Pinned stage updates from live process polling, not from a static label');

    await open('question');
    await page.getByRole('heading', { name: 'Выберите дальнейший шаг', exact: true }).waitFor();
    await page.getByText('Введите свой ответ', { exact: true }).click();
    const question = page.locator('app-opencode-question-form');
    assert(await question.evaluate(el => !!el.closest('.transcript')), 'Native choice question belongs in the message feed');
    await question.locator('textarea').fill('Свой ответ OpenCode'); await attach(question);
    await select('Анализ'); await select('Диалог');
    await preserved(question, 'Свой ответ OpenCode');
    assert(await question.getByRole('button', { name: 'Отправить ответы', exact: true }).isEnabled());

    await open('structured');
    const structured = page.locator('app-stage-interaction');
    assert(await structured.evaluate(el => !!el.closest('.transcript')), 'Configured approval belongs in the message feed');
    await structured.getByLabel('Решение по результату').fill('Принять согласованный результат');
    await attach(structured);
    await select('История'); await select('Диалог');
    assert.equal(await structured.getByLabel('Решение по результату').inputValue(), 'Принять согласованный результат');
    assert(await structured.getByRole('button', { name: 'Удалить изображение draft.png', exact: true }).isVisible());

    const states = [
      ['running', 'OpenCode работает'], ['blocked', 'Проверочная ошибка: результат требует уточнения.'],
      ['stopped', 'Возобновить процесс'], ['completed', 'Выполнены все этапы этого процесса.'],
      ['stopping', 'Прерываем текущую работу OpenCode'], ['repair', 'Продолжить этап'], ['no-run', 'Процесс не запущен'],
      ['permission', 'OpenCode запрашивает доступ'], ['refresh', 'Обновление процесса'], ['refresh-failed', 'Продолжить обновление'],
    ];
    for (const [state, text] of states) {
      await open(state); await page.waitForFunction(({ text }) => document.querySelector('#task-progress-panel').innerText.includes(text), { text });
      assert((await current.innerText()).includes(text), state); await checkLayout(state);
      if (state === 'permission') {
        assert(await page.locator('app-opencode-permission-form').evaluate(el => !!el.closest('.transcript')), 'Permission stays addressed, inside the message feed');
        assert(await page.getByRole('button', { name: 'Разрешить один раз', exact: true }).isEnabled());
      }
      if (state === 'completed') assert(!(await current.innerText()).includes('Процесс обновлён'));
      await narrowWindow(); await checkLayout(state + ' narrow');
      await maximizeWindow();
    }
    await open('archived');
    assert(await page.locator('#coordinator-message').isDisabled());
    assert.equal(await current.locator('.question-link').count(), 0);
    assert.match(await page.locator('app-task-situation .attention').innerText(), /Только чтение истории/);
    assert.equal(await current.locator('.stage-response').count(), 0, 'Read-only archive does not mount a busy response form');
    assert.equal(await current.getByRole('button', { name: 'Продолжить этап', exact: true }).count(), 0);
    assert.match(await current.locator('.archived-request').innerText(), /Подтвердите результат/);
    await open('supplement');
    await current.getByRole('button', { name: 'Написать координатору', exact: true }).click();
    await page.waitForFunction(() => document.activeElement?.closest('#task-supplement-form'));
    assert.equal(await tab('Диалог').getAttribute('aria-selected'), 'true');
    await open('no-run'); await select('Задача');
    await page.getByRole('button', { name: 'Изменить описание', exact: true }).click();
    const description = page.locator('.task-description-editor');
    await description.locator('textarea').fill('Черновик описания до запуска'); await attach(description);
    await select('Приложение'); await select('Задача'); await preserved(description, 'Черновик описания до запуска');
    await open('waiting');
    await current.locator('.stage-response textarea').fill('Проверочный ответ после переключения');
    await select('Задача'); await select('Диалог');
    await current.getByRole('button', { name: 'Продолжить этап', exact: true }).click();
    await page.waitForFunction(() => document.querySelector('.run-card-heading').innerText.includes('OpenCode работает'));
    assert.deepEqual(writes, [{ path: '/api/inbox/processes/wait-id/reply', body: JSON.stringify({ response: 'Проверочный ответ после переключения' }) }]);
    assert.deepEqual(unknown, [], 'All fixture API calls must be intentional');
    assert.deepEqual(errors, [], 'No browser exceptions');
    console.log('PASS: seven isolated tabs; one stage/status; primary question on first screen; text/files preserved for all forms and application selection; keyboard wrap/Home/End; wide/narrow/enlarged fonts; all process states and blocking supplement; unchanged reply payload against isolated HTTP fixture.');
  }
} catch (error) {
  console.error('Failure page:', await page.locator('app-task-progress-page').innerText().catch(() => 'Page unavailable'));
  await screenshot(live ? 'failure-live' : 'failure-fixture').catch(() => {});
  throw error;
} finally {
  await browser.close();
  if (server) { server.closeAllConnections(); await new Promise(resolve => server.close(resolve)); }
}
