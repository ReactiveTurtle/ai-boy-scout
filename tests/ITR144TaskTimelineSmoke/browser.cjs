const assert = require('node:assert/strict');
const http = require('node:http');
const fs = require('node:fs/promises');
const path = require('node:path');
const { chromium } = require(process.argv[2]);
const webRoot = path.resolve(__dirname, '../../src/TodoGraph.Api/wwwroot');
const started = new Date(Date.now() - 60000).toISOString();
const execution = (id, sequence) => ({ executionId: id, stageId: id, blockId: 'block', stagePosition: `1.${sequence}`,
  stageTitle: `Длинное русское название этапа проверки документов и согласования инженерных решений ${sequence}`,
  sequence, executionNumber: sequence === 3 ? 2 : 1, chatUrl: 'http://localhost:4096/session/' + id,
  timing: { startedAt: started, updatedAt: started, processingMilliseconds: 120000, waitingMilliseconds: 60000, state: 'Finished' } });
const artifact = (id, executionId, name, extra = {}) => ({ id, name, stageExecutionId: executionId, createdAt: started,
  kind: 'Markdown', contentType: 'text/markdown', content: `# ${name}\nСодержимое ${id}`, documentType: 'Supporting', reviewDetails: null,
  sourceSystem: null, sourceId: null, sourceGroupId: null, authorUserId: null, sourceArtifactId: null,
  status: 'Processed', completedAt: started, ...extra });
const base = (run, sequence) => ({ runId: run, runSequence: sequence, processId: 'process-' + run,
  processName: `Процесс ${run} с длинным русским названием`, historical: sequence === 1, previousRunId: null, current: false,
  occurredAt: started, artifacts: [], decisions: [] });
const boundary = (run, sequence, kind) => ({ ...base(run, sequence), id: run + ':start', kind, execution: null,
  previousRunId: sequence > 1 ? sequence === 3 ? 'updated-run' : 'original-run' : null, occurredAt: sequence === 1 ? null : started });
const stage = (run, sequence, ordinal) => {
  const id = `${run}-${ordinal}`;
  return { ...base(run, sequence), id, kind: 'StageExecution', execution: execution(id, ordinal), current: sequence === 3 && ordinal === 3,
    decisions: [{ sequence: ordinal, stageExecutionId: id, stageId: id, executionNumber: 1, kind: 'StageConclusion', text: `Решение ${id}` }],
    artifacts: [{ artifact: artifact('doc-' + id, id, `Документ ${id}`), sourceName: null, sourceKind: null, isReplaced: false }] };
};
let events = [
  ...Array.from({ length: 3 }, (_, i) => stage('current-run', 3, 3 - i)), boundary('current-run', 3, 'ProcessSwitched'),
  ...Array.from({ length: 4 }, (_, i) => stage('updated-run', 2, 4 - i)), boundary('updated-run', 2, 'ProcessUpdated'),
  ...Array.from({ length: 12 }, (_, i) => stage('original-run', 1, 12 - i)), boundary('original-run', 1, 'HistoricalRun'),
];
const old = events.find(item => item.id === 'original-run-1');
old.artifacts[0].isReplaced = true;
old.execution.timing = null;
old.decisions.push({ sequence: 50, stageExecutionId: old.id, stageId: old.id, executionNumber: 1, kind: 'UserComment', text: 'Выбран отдельный подход в первом запуске' });
const current = events[0];
current.artifacts[0].sourceName = old.artifacts[0].artifact.name;
current.artifacts[0].sourceKind = 'Markdown';
current.artifacts[0].artifact.sourceArtifactId = old.artifacts[0].artifact.id;
current.artifacts.push(
  { artifact: artifact('early-result', current.id, 'Ранний результат', { kind: 'GitLabReviewDecision', documentType: null, createdAt: new Date(Date.parse(started) - 1000).toISOString() }), sourceName: null, sourceKind: null, isReplaced: false },
  { artifact: artifact('latest-result', current.id, 'Последний результат', { kind: 'GitLabReviewDecision', documentType: null, createdAt: new Date(Date.parse(started) + 1000).toISOString() }), sourceName: null, sourceKind: null, isReplaced: false },
);
current.decisions.push(
  { sequence: 1, stageExecutionId: current.id, stageId: current.id, executionNumber: 1, kind: 'StageConclusion', text: 'Раннее решение' },
  { sequence: 5, stageExecutionId: current.id, stageId: current.id, executionNumber: 1, kind: 'UserComment', text: 'Последний ответ пользователя' },
);
events.splice(4, 0, { ...base('updated-run', 2), id: 'updated-run:unassigned', kind: 'Unassigned', execution: null,
  artifacts: [{ artifact: artifact('orphan', null, 'Внешний результат', { kind: 'WorkingDirectory', documentType: null }), sourceName: null, sourceKind: null, isReplaced: false }] });
const timing = { asOf: started, processingMilliseconds: 360000, waitingMilliseconds: 180000, measuredExecutions: 18, unmeasuredExecutions: 1 };
let run = { id: 'current-run', projectTaskId: 'task', processId: 'process-current-run', processName: 'Текущий процесс',
  status: 'WaitingForUser', currentBlockId: 'block', currentStageId: current.id, currentStageExecutionId: current.id,
  currentArtifactId: null, currentUserPrompt: 'Подтвердите результат', pendingUserResponse: null, error: null,
  title: 'Единая история задачи', description: 'Fixture', gitLabMergeRequestUrl: null,
  currentGitLabDiscussionId: null, currentGitLabDiscussionThroughSequence: null, canRequestStageResult: false,
  canChangeStageModel: false, currentStageResumeLogSequence: null, pendingInteractionId: null,
  currentStageCompletionCriteria: null, currentStageWorkflow: null, workingDirectory: null, hasProcessChanges: false,
  stageExecutions: [current.execution], stages: [{ stageId: current.id, position: '1.3', title: current.execution.stageTitle }],
  taskLog: current.decisions, artifacts: current.artifacts.map(item => item.artifact) };
const ordinal = entry => entry.kind === 'Unassigned' ? 2147483647 : entry.execution?.sequence ?? 0;
const cursorOf = entry => `${entry.runSequence}:${ordinal(entry)}`;
const delay = milliseconds => new Promise(resolve => setTimeout(resolve, milliseconds));

(async () => {
  const server = http.createServer(async (request, response) => {
    const pathname = new URL(request.url, 'http://localhost').pathname;
    const relative = !path.extname(pathname) ? 'index.html' : decodeURIComponent(pathname.slice(1));
    const file = path.resolve(webRoot, relative);
    if (!file.startsWith(webRoot + path.sep)) return response.writeHead(403).end();
    try {
      response.writeHead(200, { 'Content-Type': { '.html': 'text/html', '.js': 'text/javascript', '.css': 'text/css', '.svg': 'image/svg+xml' }[path.extname(file)] || 'application/octet-stream' }).end(await fs.readFile(file));
    } catch { response.writeHead(404).end(); }
  });
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  try {
    const page = await browser.newPage({ viewport: { width: 1440, height: 1000 } });
    const errors = [], writes = [], cursors = [], activityRequests = [];
    let historyRequests = 0, failOlder = false;
    page.on('pageerror', error => errors.push(error.message));
    await page.route('**/api/**', async route => {
      const request = route.request();
      if (request.method() !== 'GET') writes.push(request.url());
      const url = new URL(request.url());
      if (request.method() === 'POST' && (url.pathname.endsWith('/process-run/switch') || url.pathname.endsWith('/process-run/refresh'))) {
        const refresh = url.pathname.endsWith('/refresh');
        const sequence = refresh ? 5 : 4;
        const runId = refresh ? 'refreshed-again' : 'replacement-run';
        const next = stage(runId, sequence, 1);
        next.current = true;
        next.execution.timing.state = 'Waiting';
        const change = boundary(runId, sequence, refresh ? 'ProcessUpdated' : 'ProcessSwitched');
        change.previousRunId = run.id;
        events = [next, change, ...events];
        run = { ...run, id: runId, processId: 'replacement-process', processName: 'Выбранный процесс',
          currentStageId: next.id, currentStageExecutionId: next.id, stageExecutions: [next.execution],
          stages: [{ stageId: next.id, position: '1.1', title: next.execution.stageTitle }], taskLog: next.decisions,
          artifacts: next.artifacts.map(item => item.artifact), hasProcessChanges: !refresh };
        return route.fulfill({ json: run });
      }
      if (url.pathname.endsWith('/timeline')) {
        const cursor = url.searchParams.get('cursor');
        cursors.push(cursor);
        if (cursor && failOlder) { failOlder = false; return route.fulfill({ status: 503, json: { error: 'Временная ошибка загрузки страницы' } }); }
        if (cursor) await delay(250);
        const [runSequence, sequence] = cursor ? cursor.split(':').map(Number) : [Infinity, Infinity];
        const remaining = events.filter(item => item.runSequence < runSequence || item.runSequence === runSequence && ordinal(item) < sequence);
        const items = remaining.slice(0, Number(url.searchParams.get('pageSize')));
        return route.fulfill({ json: { items, nextCursor: remaining.length > items.length ? cursorOf(items.at(-1)) : null, timing } });
      }
      if (url.pathname.endsWith('/process-run/history')) historyRequests++;
      if (url.pathname.endsWith('/process-run/agent-activity')) activityRequests.push(run.currentStageExecutionId);
      const data = url.pathname === '/api/projects' ? [{ id: 'project', name: 'Проект', fullPath: 'C:\\fixture' }]
        : url.pathname === '/api/projects/project/tasks/task' ? { id: 'task', title: 'Единая история задачи', description: 'Fixture', isArchived: false, gitLabMergeRequestUrl: null, images: [] }
        : url.pathname === '/api/processes' ? [{ id: 'replacement-process', name: 'Другой процесс', openCodeModel: 'fixture/model', openCodePrompt: 'Instructions' }]
        : url.pathname.endsWith('/process-run') ? run
        : url.pathname.endsWith('/process-run/agent-activity') ? { runId: run.id, stageExecutionId: run.currentStageExecutionId, activity: null } : [];
      await route.fulfill({ json: data });
    });
    await page.goto(`http://127.0.0.1:${server.address().port}/projects/project/tasks/task`);
    await page.getByRole('tab', { name: 'Текущий этап', exact: true }).waitFor();
    assert.equal(cursors.length, 0, 'Timeline eagerly fetched before its tab was opened');
    await page.getByRole('tab', { name: 'Хронология', exact: true }).click();
    const timeline = page.locator('#task-timeline-panel app-stage-timeline');
    const ids = () => timeline.locator('.stage').evaluateAll(items => items.map(item => item.dataset.executionId));
    await page.waitForFunction(() => document.querySelectorAll('#task-timeline-panel .stage').length === 10);
    assert.deepEqual(await ids(), events.slice(0, 10).map(item => item.id));
    assert.equal(await page.locator('.previous-run').count(), 0);
    assert.match(await timeline.innerText(), /Процесс обновлён/);
    assert.match(await timeline.innerText(), /Процесс изменён/);
    assert.match(await timeline.innerText(), /Обработка: 00:06:00/);
    assert.match(await timeline.innerText(), /Ожидание: 00:03:00/);
    assert.match(await timeline.innerText(), /Этапов без измерений: 1/);
    const currentDocument = timeline.locator(`[data-artifact-id="${current.artifacts[0].artifact.id}"]`);
    const currentStage = timeline.locator(`[data-execution-id="${current.id}"]`);
    const eventTime = currentStage.locator('.stage-marker time');
    assert.equal(await eventTime.getAttribute('datetime'), started);
    assert.equal(await eventTime.locator('span').first().innerText(), new Date(started).toLocaleDateString('ru-RU', { day: '2-digit', month: '2-digit', year: 'numeric' }));
    assert.equal(await eventTime.locator('span').last().innerText(), new Date(started).toLocaleTimeString('ru-RU', { hour: '2-digit', minute: '2-digit', second: '2-digit' }));
    assert.deepEqual(await currentStage.locator('.artifact').evaluateAll(items => items.map(item => item.dataset.artifactId)), ['latest-result', current.artifacts[0].artifact.id, 'early-result']);
    assert.deepEqual(await currentStage.locator('.decision').evaluateAll(items => items.map(item => item.dataset.logSequence)), ['5', '3', '1']);
    assert.deepEqual(current.decisions.map(item => item.sequence), [3, 1, 5], 'Presentation sorting mutated the API fixture');
    console.log('PASS: artifacts sorted by publication time descending and decisions/answers by journal sequence descending, even for unordered input.');
    await currentDocument.locator('summary').click();
    assert.match(await currentDocument.innerText(), /Обновляет «Документ original-run-1»/);
    assert.match(await currentDocument.innerText(), /Актуальная редакция/);
    failOlder = true;
    await timeline.getByRole('button', { name: 'Загрузить ещё', exact: true }).click();
    await timeline.getByRole('alert').waitFor();
    assert.equal((await ids()).length, 10);
    assert.equal(await currentDocument.getAttribute('open'), '');
    await timeline.getByRole('button', { name: 'Повторить загрузку', exact: true }).click();
    await page.waitForFunction(() => document.querySelectorAll('#task-timeline-panel .stage').length === 20);
    const requestsBefore = cursors.filter(Boolean).length;
    await timeline.getByRole('button', { name: 'Загрузить ещё', exact: true }).evaluate(button => { button.click(); button.click(); });
    await page.waitForFunction(count => document.querySelectorAll('#task-timeline-panel .stage').length === count, events.length);
    assert.equal(cursors.filter(Boolean).length, requestsBefore + 1, 'Double click issued concurrent older-page requests');
    assert.deepEqual(await ids(), events.map(item => item.id));
    assert.equal(await timeline.getByRole('button', { name: 'Загрузить ещё', exact: true }).count(), 0);
    const oldStage = timeline.locator('[data-execution-id="original-run-1"]');
    const unknownBoundary = timeline.locator('[data-execution-id="original-run:start"]');
    assert.equal(await unknownBoundary.locator('time').count(), 0);
    assert.equal(await unknownBoundary.locator('.stage-time-unknown').innerText(), 'Время не записано');
    assert.match(await oldStage.innerText(), /Время выполнения не измерено/);
    assert.match(await oldStage.innerText(), /Предыдущая редакция/);
    assert.match(await oldStage.innerText(), /Выбран отдельный подход/);
    assert.equal(await oldStage.getByRole('link', { name: 'Открыть чат этапа' }).getAttribute('href'), old.execution.chatUrl);
    assert.equal(historyRequests, 0, 'Old full-run history endpoint was eagerly used');
    console.log('PASS: one newest-first line across all runs and process boundaries; real cursor requests, three pages, retry, double-click guard, old document/answer attribution and separate work/wait totals.');

    // More than one page of new executions between polls must not leave a gap or discard open disclosures.
    events = [...Array.from({ length: 12 }, (_, i) => stage('current-run', 3, 15 - i)), ...events];
    await timeline.locator('[data-execution-id="current-run-15"]').waitFor();
    await page.waitForFunction(count => document.querySelectorAll('#task-timeline-panel .stage').length === count, events.length);
    assert.deepEqual(await ids(), events.map(item => item.id));
    assert.equal(await currentDocument.getAttribute('open'), '');
    await page.getByRole('tab', { name: 'Артефакты', exact: true }).click();
    const review = page.locator('#task-artifacts-panel app-artifact-review');
    await review.getByRole('button', { name: 'Комментарий к документу', exact: true }).click();
    await review.getByRole('textbox', { name: 'Замечание', exact: true }).fill('Черновик сохраняется');
    await page.getByRole('tab', { name: 'Артефакты', exact: true }).focus();
    await page.keyboard.press('ArrowRight');
    await page.waitForFunction(() => document.getElementById('task-timeline-tab').getAttribute('aria-selected') === 'true');
    assert.equal(await currentDocument.getAttribute('open'), '');
    assert.equal((await ids()).length, events.length);
    await page.keyboard.press('ArrowLeft');
    await page.waitForFunction(() => document.getElementById('task-artifacts-tab').getAttribute('aria-selected') === 'true');
    assert.equal(await review.getByRole('textbox', { name: 'Замечание', exact: true }).inputValue(), 'Черновик сохраняется');
    await page.getByRole('tab', { name: 'Хронология', exact: true }).click();
    for (const width of [1440, 390]) {
      await page.setViewportSize({ width, height: 1000 });
      assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true, `Page overflows at ${width}px`);
      assert.equal(await timeline.locator('.preview').first().evaluate(element => getComputedStyle(element).fontSize), '16px');
      assert.equal(await timeline.locator('.history-note').first().evaluate(element => getComputedStyle(element).fontSize), '14px');
      assert.equal(await eventTime.evaluate(element => getComputedStyle(element).fontSize), '12px');
      const marker = await currentStage.evaluate(element => {
        const dot = element.querySelector('.stage-dot').getBoundingClientRect();
        const time = element.querySelector('time').getBoundingClientRect();
        const content = element.querySelector('.stage-content').getBoundingClientRect();
        return { dotBottom: dot.bottom, dotCenter: dot.x + dot.width / 2, timeTop: time.top,
          timeCenter: time.x + time.width / 2, timeRight: time.right, contentLeft: content.left,
          clipped: [...element.querySelectorAll('time span')].some(span => span.scrollWidth > span.clientWidth) };
      });
      assert.ok(marker.timeTop > marker.dotBottom && Math.abs(marker.dotCenter - marker.timeCenter) < 1, `Timestamp is not centered below its dot at ${width}px`);
      assert.ok(marker.timeRight < marker.contentLeft && !marker.clipped, `Timestamp overlaps or is clipped at ${width}px`);
      const overlap = await timeline.locator('.stage-heading').evaluateAll(headings => headings.some(heading =>
        [...heading.children].some(child => child.getBoundingClientRect().right > heading.getBoundingClientRect().right + 1)));
      assert.equal(overlap, false, `Stage heading overlaps at ${width}px`);
    }
    assert.equal(historyRequests, 0);
    console.log('PASS: polling catches up across multiple new pages, preserves open documents and loaded history; keyboard tabs retain drafts; long Russian labels wrap at 1440/390px with 16/14px semantic typography.');
    console.log('PASS: local date/time is centered directly below the event dot at 1440/390px, with 12px metadata, no clipping/overlap, and an honest unknown-time label for historical boundaries.');

    // Refresh/switch must append to the same mounted chronology and keep its clock/activity alive.
    await page.setViewportSize({ width: 1440, height: 1000 });
    await page.getByRole('tab', { name: 'Текущий этап', exact: true }).click();
    await page.getByRole('button', { name: 'Сменить процесс', exact: true }).click();
    await page.getByRole('combobox', { name: 'Другой процесс', exact: true }).selectOption('replacement-process');
    await page.locator('.switch-apply').click();
    await page.waitForFunction(() => document.querySelector('.process-update') !== null);
    await page.getByRole('tab', { name: 'Хронология', exact: true }).click();
    await timeline.locator('[data-execution-id="replacement-run-1"]').waitFor();
    assert.equal(await currentDocument.getAttribute('open'), '');
    const liveTime = timeline.locator('[data-execution-id="replacement-run-1"] app-stage-timing');
    const beforeTick = await liveTime.innerText();
    await page.waitForFunction(before => document.querySelector('[data-execution-id="replacement-run-1"] app-stage-timing')?.innerText !== before, beforeTick);
    await page.getByRole('tab', { name: 'Текущий этап', exact: true }).click();
    await page.getByRole('button', { name: 'Обновить процесс', exact: true }).click();
    await page.waitForFunction(() => document.querySelector('.process-update') === null);
    await page.getByRole('tab', { name: 'Хронология', exact: true }).click();
    await timeline.locator('[data-execution-id="refreshed-again-1"]').waitFor();
    assert.deepEqual(await ids(), events.map(item => item.id));
    assert.equal(await currentDocument.getAttribute('open'), '');
    assert.ok(activityRequests.includes('replacement-run-1') && activityRequests.includes('refreshed-again-1'), 'Replacement disposed live activity polling');
    assert.equal(historyRequests, 0);
    console.log('PASS: explicit process switch and update extend the same line, retain loaded/open history, and preserve live timing and activity requests without reloading the page.');

    events = [];
    run = { ...run, stageExecutions: [], taskLog: [], artifacts: [], currentStageExecutionId: null };
    await page.reload();
    await page.getByRole('tab', { name: 'Хронология', exact: true }).click();
    await timeline.getByText('История появится после запуска первого этапа или публикации артефактов.', { exact: true }).waitFor();
    assert.deepEqual(errors, []);
    assert.deepEqual(writes.map(url => new URL(url).pathname.split('/').at(-1)), ['switch', 'refresh']);
    console.log('PASS: empty history, no browser errors or unexpected backend writes.');
  } finally { await browser.close(); await new Promise(resolve => server.close(resolve)); }
})().catch(error => { console.error(error); process.exitCode = 1; });
