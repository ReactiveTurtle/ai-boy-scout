import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { readFile, mkdir } from 'node:fs/promises';
import { resolve, extname, sep } from 'node:path';
import { pathToFileURL } from 'node:url';
import { tmpdir } from 'node:os';

assert(process.env.BOY_SCOUT_VERIFY_SESSION, 'Run through scripts/invoke-verify.ps1');
const { chromium } = await import(pathToFileURL(resolve(process.argv[2], 'index.mjs')));
const artifacts = resolve(tmpdir(), 'opencode', 'refresh-restart-ui');
await mkdir(artifacts, { recursive: true });
const root = resolve('src/TodoGraph.Api/wwwroot');
const project = { id: 'refresh-project', name: 'Проект проверки обновления процесса', fullPath: 'C:\projects\refresh' };
const task = { id: 'refresh-task', projectId: project.id, title: 'Продолжить уже выполненную задачу после обновления многоэтапного процесса',
  description: 'Сохранить результаты, документы и ответы пользователя.', initialDescription: 'Исходные требования', images: [], isArchived: false };
const taskPath = `/api/projects/${project.id}/tasks/${task.id}`;
const runPath = taskPath + '/process-run';
const baseline = { id: 'old-run', projectTaskId: task.id, processId: 'process', processName: 'Процесс с сохранением выполненной работы',
  status: 'WaitingForUser', currentBlockId: 'block', currentStageId: 'review', currentStageExecutionId: 'old-execution', currentArtifactId: null,
  currentUserPrompt: 'Согласовать результаты проверки?', pendingUserResponse: null, error: null, hasProcessChanges: true,
  canChangeStageModel: false, canRequestStageResult: false, currentStageWorkflow: null, currentStageCompletionCriteria: null,
  description: task.description, artifacts: [], taskLog: [],
  stages: [{ stageId: 'requirements', position: '1.1', title: 'Согласование требований' }, { stageId: 'review', position: '1.2', title: 'Проверка существующих результатов' }],
  stageExecutions: [{ executionId: 'old-execution', blockId: 'block', stageId: 'review', stagePosition: '1.2', stageTitle: 'Проверка существующих результатов', sequence: 2, executionNumber: 1, chatUrl: null, timing: null }] };
let run = structuredClone(baseline);
let fail = false;
let requests = 0;
let automatic = false;
let noMatch = false;
let continuations = 0;
let restarts = 0;
let holdRestart = false;
let releaseRestart;
const chatUrl = 'http://127.0.0.1:4096/server/aHR0cDovLzEyNy4wLjAuMTo0MDk2/session/ses_refresh_panel';
const refresh = status => ({ id: requests, projectId: project.id, projectTaskId: task.id, runId: 'old-run', status, mode: automatic ? 'MatchingStage' : 'Ai',
  isActive: ['Queued', 'Assessing'].includes(status), sessionId: 'ses_refresh_panel', chatUrl,
  canContinue: status === 'Interrupted',
  error: status === 'Failed' ? 'ИИ вернул некорректную оценку переноса. Новый запуск не создан.' : null, startedAt: new Date().toISOString() });
const completeRefresh = () => {
  run = { ...run, id: 'new-run', status: 'Running', hasProcessChanges: false, currentUserPrompt: null,
    refresh: { ...(run.refresh ?? refresh('Completed')), status: 'Completed', isActive: false, canContinue: false, error: null },
    currentStageExecutionId: 'new-execution', stageExecutions: [{ ...run.stageExecutions[0], executionId: 'new-execution', sequence: 1 }],
    taskLog: [{ sequence: 1, stageExecutionId: 'new-execution', stageId: 'review', executionNumber: 1, kind: 'ProcessRefreshed',
      text: 'Выполнено: требования согласованы. Осталось: проверить существующий результат. Почему выбран этот этап: реализация сохранена.' }] };
};
const errors = [];
const server = createServer(async (request, response) => {
  const path = new URL(request.url, 'http://localhost').pathname;
  const json = (value, status = 200) => { response.writeHead(status, { 'content-type': 'application/json' }); response.end(JSON.stringify(value)); };
  try {
    if (path.startsWith('/api/')) {
      if (path === runPath + '/refresh/restart') {
        const chunks = []; for await (const chunk of request) chunks.push(chunk);
        assert.deepEqual(JSON.parse(Buffer.concat(chunks).toString()), { expectedRunId: run.id, expectedRefreshId: run.refresh.id });
        restarts++;
        if (holdRestart) await new Promise(done => { releaseRestart = done; });
        run = { ...run, status: 'Stopped', currentUserPrompt: null, refresh: { ...refresh('Assessing'), id: 1000 + restarts,
          sessionId: 'ses_restart_' + restarts, chatUrl: '/api/opencode/chat/ses_restart_' + restarts, canContinue: false, error: null } };
        return json(run);
      }
      if (path === runPath + '/refresh/continue') {
        const chunks = []; for await (const chunk of request) chunks.push(chunk);
        assert.deepEqual(JSON.parse(Buffer.concat(chunks).toString()), { expectedRunId: run.id, expectedRefreshId: run.refresh.id });
        continuations++;
        run = { ...run, refresh: { ...run.refresh, status: 'Assessing', isActive: true, canContinue: false, error: null } };
        return json(run);
      }
      if (path === runPath + '/refresh') {
        const chunks = []; for await (const chunk of request) chunks.push(chunk);
        assert.deepEqual(JSON.parse(Buffer.concat(chunks).toString()), { expectedRunId: run.id, mode: automatic ? 'MatchingStage' : 'Ai' });
        requests++;
        if (automatic) {
          if (noMatch) return json({ error: 'Совпадений по описанию или названию текущего и предыдущих этапов нет. Выберите «Обновить с ИИ».' }, 409);
          run.refresh = { ...refresh('Completed'), sessionId: null, chatUrl: null };
          completeRefresh();
          run.taskLog[0].text = 'Этап продолжения выбран программно без ИИ: совпал SHA-256 описания текущего этапа. Этап запущен заново.';
          return json(run);
        }
        run = { ...run, status: 'Stopped', currentUserPrompt: null, refresh: refresh(fail ? 'Failed' : 'Assessing') };
        return json(run);
      }
      if (request.method !== 'GET') throw new Error(`Unexpected mutation ${path}`);
      if (path === '/api/inbox' || path === '/api/processes' || path.endsWith('/artifact-comments')) return json([]);
      if (path === '/api/projects') return json([project]);
      if (path === taskPath) return json(task);
      if (path === runPath) return json(run);
      if (path === runPath + '/history') return json([]);
      if (path === taskPath + '/timeline') return json({ items: [{ id: 'new-execution', runSequence: 2, runId: run.id,
        processId: run.processId, processName: run.processName, kind: 'StageExecution', occurredAt: null, previousRunId: 'old-run',
        historical: false, current: true, execution: run.stageExecutions[0], artifacts: [], decisions: run.taskLog }], nextCursor: null,
        timing: { asOf: new Date().toISOString(), processingMilliseconds: 0, waitingMilliseconds: 0, measuredExecutions: 0, unmeasuredExecutions: 1 } });
      return json(null);
    }
    const file = resolve(root, decodeURIComponent(path).replace(/^\/+/, '') || 'index.html');
    assert(file.startsWith(root + sep));
    const data = await readFile(file).catch(() => readFile(resolve(root, 'index.html')));
    response.writeHead(200, { 'content-type': ({ '.js': 'text/javascript', '.css': 'text/css', '.svg': 'image/svg+xml' })[extname(file)] ?? 'text/html' });
    response.end(data);
  } catch (error) { errors.push(String(error)); response.writeHead(500); response.end(String(error)); }
});
await new Promise(done => server.listen(0, '127.0.0.1', done));
const base = `http://127.0.0.1:${server.address().port}`;
let browser;
try {
  browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  const page = await browser.newPage({ viewport: null, locale: 'ru-RU' });
  const cdp = await page.context().newCDPSession(page);
  const { windowId } = await cdp.send('Browser.getWindowForTarget');
  page.on('pageerror', error => errors.push(error.message));
  for (const width of [null, 390, 320]) {
    run = structuredClone(baseline);
    if (width !== null) {
      await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
      await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width, height: 1000 } });
    } // Resize the real Chrome window; retain viewport:null (Chrome may enforce its native minimum width).
    if (width === null) {
      run = { ...run, status: 'Stopped', refresh: { ...refresh('Interrupted'), id: 900, canContinue: true,
        error: 'Наблюдение за оценкой переноса прервано или превысило время ожидания. Сохранены история, документы и ответы пользователя; выберите продолжение либо новую оценку в отдельном чате.' } };
      await page.goto(base + `/projects/${project.id}/tasks/${task.id}`);
      await page.getByRole('button', { name: 'Начать оценку заново', exact: true }).waitFor();
      const wide = await page.getByRole('alert', { name: 'Ошибка обновления процесса', exact: true }).evaluate(card => ({
        fonts: [...card.querySelectorAll('button')].map(b => parseFloat(getComputedStyle(b).fontSize)),
        clipped: [...card.querySelectorAll('button')].some(b => b.scrollWidth > b.clientWidth + 1),
        overflow: document.documentElement.scrollWidth > innerWidth,
      }));
      assert(wide.fonts.every(font => font >= 14) && !wide.clipped && !wide.overflow, JSON.stringify(wide));
      await page.screenshot({ path: resolve(artifacts, 'restart-max.png'), fullPage: true });
      run = structuredClone(baseline);
    }
    await page.goto(base + `/projects/${project.id}/tasks/${task.id}`);
    await page.getByRole('button', { name: 'Обновить процесс', exact: true }).waitFor();
    await page.locator('.process-update').scrollIntoViewIfNeeded();
    const measure = () => page.locator('.process-update').evaluate(banner => {
      const text = banner.querySelector('div'); const buttons = [...banner.querySelectorAll('button')];
      const a = text.getBoundingClientRect();
      return { textFont: parseFloat(getComputedStyle(text.querySelector('span')).fontSize), buttonFont: Math.min(...buttons.map(button => parseFloat(getComputedStyle(button).fontSize))),
        overlap: buttons.some(button => { const b = button.getBoundingClientRect(); return a.left < b.right - 1 && b.left < a.right - 1 && a.top < b.bottom - 1 && b.top < a.bottom - 1; }),
        clipped: buttons.some(button => button.scrollWidth > button.clientWidth + 1), overflow: document.documentElement.scrollWidth > innerWidth };
    });
    let layout = await measure();
    assert(layout.textFont >= 16 && layout.buttonFont >= 14); assert(!layout.overlap && !layout.clipped && !layout.overflow, JSON.stringify({ width, ...layout }));
    await page.getByRole('button', { name: 'Обновить с ИИ', exact: true }).click();
    const state = page.getByRole('status', { name: 'Обновление процесса', exact: true });
    await state.waitFor();
    const chat = page.getByRole('link', { name: 'Открыть чат обновления процесса', exact: true });
    assert.equal(await chat.getAttribute('href'), chatUrl);
    assert.equal(await page.getByRole('button', { name: 'Возобновить процесс', exact: true }).count(), 0);
    const beforeReload = requests;
    await page.reload(); await state.waitFor();
    assert.equal(requests, beforeReload, 'Reload started another refresh');
    assert.equal(await chat.getAttribute('href'), chatUrl);
    const stateLayout = await state.evaluate(card => ({ font: parseFloat(getComputedStyle(card.querySelector('p')).fontSize),
      overflow: document.documentElement.scrollWidth > innerWidth, clipped: card.scrollWidth > card.clientWidth + 1 }));
    assert(stateLayout.font >= 16 && !stateLayout.overflow && !stateLayout.clipped, JSON.stringify({ width, ...stateLayout }));
    completeRefresh();
    await state.waitFor({ state: 'detached' });
    const success = page.getByRole('status', { name: 'Процесс обновлён', exact: true });
    await success.waitFor();
    await page.reload();
    await success.waitFor();
    assert.equal(requests, beforeReload, 'Success reload started another assessment');
    const successLayout = await success.evaluate(card => ({ font: parseFloat(getComputedStyle(card.querySelector('p')).fontSize),
      overflow: document.documentElement.scrollWidth > innerWidth, clipped: card.scrollWidth > card.clientWidth + 1 }));
    assert(successLayout.font >= 16 && !successLayout.overflow && !successLayout.clipped, JSON.stringify(successLayout));
    await page.screenshot({ path: resolve(artifacts, `success-${width ?? 'max'}.png`), fullPage: true });
    assert.equal(await chat.getAttribute('href'), chatUrl, 'Completion hid the update chat');
    await page.locator('.process-update').waitFor({ state: 'detached' });
    await page.getByRole('tab', { name: 'Хронология', exact: true }).click();
    await page.getByText('Выбран этап после обновления процесса', { exact: true }).waitFor();
    assert.equal(run.currentStageId, 'review');
  }
  run = structuredClone(baseline); fail = true;
  await page.goto(base + `/projects/${project.id}/tasks/${task.id}`);
  await page.getByRole('tab', { name: 'Текущий этап', exact: true }).click();
  await page.getByRole('button', { name: 'Обновить с ИИ', exact: true }).click();
  await page.getByRole('alert').filter({ hasText: 'Новый запуск не создан' }).waitFor();
  const retry = page.getByRole('button', { name: 'Начать оценку заново', exact: true });
  assert.equal(await retry.isEnabled(), true);
  assert.equal(await page.getByRole('link', { name: 'Открыть чат обновления процесса', exact: true }).getAttribute('href'), chatUrl);
  assert.equal(run.id, 'old-run'); assert.equal(requests, 4);
  const failureLayout = await page.getByRole('alert', { name: 'Ошибка обновления процесса', exact: true }).evaluate(card => ({
    overflow: document.documentElement.scrollWidth > innerWidth, clipped: card.scrollWidth > card.clientWidth + 1 }));
  assert(!failureLayout.overflow && !failureLayout.clipped, JSON.stringify(failureLayout));
  fail = false;
  page.once('dialog', dialog => dialog.accept());
  await retry.click();
  await page.getByRole('status', { name: 'Обновление процесса', exact: true }).waitFor();
  assert.equal(requests, 4); assert.equal(restarts, 1);
  for (const status of ['Interrupted', 'Failed']) {
    run = { ...structuredClone(baseline), status: 'Stopped', refresh: { ...refresh(status), id: 700 + continuations, canContinue: true,
      error: 'Нет связи с OpenCode. Чат и контекст сохранены; продолжите обновление после восстановления связи.' } };
    const original = structuredClone(run.refresh);
    await page.goto(base + `/projects/${project.id}/tasks/${task.id}`);
    const proceed = page.getByRole('button', { name: 'Продолжить обновление', exact: true });
    await proceed.waitFor();
    assert.equal(await page.getByRole('button', { name: 'Повторить обновление процесса', exact: true }).count(), 0);
    await page.reload(); await proceed.waitFor();
    await proceed.click();
    await page.getByRole('status', { name: 'Обновление процесса', exact: true }).waitFor();
    assert.equal(requests, 4, 'Continuation called the new-assessment endpoint');
    assert.equal(run.refresh.id, original.id); assert.equal(run.refresh.chatUrl, original.chatUrl); assert.equal(run.refresh.startedAt, original.startedAt);
    completeRefresh();
    await page.getByRole('status', { name: 'Обновление процесса', exact: true }).waitFor({ state: 'detached' });
    assert.equal(await page.getByRole('link', { name: 'Открыть чат обновления процесса', exact: true }).getAttribute('href'), original.chatUrl);
  }
  for (const [status, canContinue] of [['Interrupted', true], ['Failed', false]]) {
    run = { ...structuredClone(baseline), status: 'Stopped', refresh: { ...refresh(status), id: 800 + restarts, canContinue,
      error: 'Наблюдение за оценкой переноса прервано или превысило время ожидания. Чат и весь рабочий контекст сохранены; можно продолжить текущую оценку или явно начать её заново.' } };
    const old = structuredClone(run.refresh);
    await page.goto(base + `/projects/${project.id}/tasks/${task.id}`);
    await retry.waitFor();
    const before = restarts;
    page.once('dialog', async dialog => {
      assert(dialog.message().includes('рассчитаны заново') && dialog.message().includes('история задачи сохранятся'));
      await dialog.dismiss();
    });
    await retry.click();
    assert.equal(restarts, before, 'Cancelled confirmation sent a restart request');
    assert.equal(run.refresh.id, old.id);
    const layout = await page.getByRole('alert', { name: 'Ошибка обновления процесса', exact: true }).evaluate(card => ({
      fonts: [...card.querySelectorAll('button')].map(button => parseFloat(getComputedStyle(button).fontSize)),
      clipped: [...card.querySelectorAll('button')].some(button => button.scrollWidth > button.clientWidth + 1),
      overflow: document.documentElement.scrollWidth > innerWidth,
    }));
    assert(layout.fonts.every(font => font >= 14) && !layout.clipped && !layout.overflow, JSON.stringify(layout));
    await page.screenshot({ path: resolve(artifacts, `restart-${status}-320.png`), fullPage: true });
    holdRestart = true;
    releaseRestart = undefined;
    const requested = page.waitForRequest(request => request.url().endsWith('/refresh/restart'));
    page.once('dialog', dialog => dialog.accept());
    await retry.click();
    await requested;
    await page.waitForFunction(() => [...document.querySelectorAll('button')].find(b => b.textContent.trim() === 'Начать оценку заново')?.disabled);
    assert.equal(restarts, before + 1);
    assert(releaseRestart, 'Fixture did not hold the restart response');
    holdRestart = false;
    releaseRestart();
    await page.getByRole('status', { name: 'Обновление процесса', exact: true }).waitFor();
    assert.notEqual(run.refresh.id, old.id);
    assert.notEqual(run.refresh.sessionId, old.sessionId);
    assert.equal(run.id, 'old-run', 'Restart reset the task itself before assessment completion');
    assert.equal(await retry.count(), 0, 'Restart remains available while an assessment is active');
    completeRefresh();
    run = { ...run, status: 'WaitingForUser', currentUserPrompt: 'Подтвердите следующий результат без повторения выполненной работы.' };
    await page.reload();
    await page.getByRole('status', { name: 'Процесс обновлён', exact: true }).waitFor();
    await page.getByText('Для продолжения нужны ваши данные', { exact: true }).waitFor();
    assert.equal(await page.getByRole('link', { name: 'Открыть чат обновления процесса', exact: true }).getAttribute('href'), run.refresh.chatUrl);
    run.hasProcessChanges = true;
    await page.reload();
    await page.getByRole('button', { name: 'Обновить процесс', exact: true }).waitFor();
    assert.equal(await page.getByRole('status', { name: 'Процесс обновлён', exact: true }).count(), 0, 'Old success claims the newly changed process is applied');
  }
  assert.equal(continuations, 2); assert.deepEqual(errors, []);
  automatic = true;
  run = structuredClone(baseline);
  await page.goto(base + `/projects/${project.id}/tasks/${task.id}`);
  await page.getByRole('button', { name: 'Обновить процесс', exact: true }).waitFor();
  assert((await page.locator('.process-update').innerText()).includes('предыдущих — от ближайшего назад'));
  await page.getByRole('button', { name: 'Обновить процесс', exact: true }).click();
  await page.getByRole('status', { name: 'Процесс обновлён', exact: true }).waitFor();
  await page.reload();
  await page.getByRole('status', { name: 'Процесс обновлён', exact: true }).waitFor();
  assert.equal(await page.getByRole('link', { name: 'Открыть чат обновления процесса', exact: true }).count(), 0);
  await page.getByRole('tab', { name: 'Хронология', exact: true }).click();
  await page.getByText('Выбран этап после обновления процесса', { exact: true }).click();
  await page.getByRole('tabpanel', { name: 'Хронология', exact: true }).locator('.decision-text').filter({ hasText: run.taskLog[0].text }).waitFor();
  noMatch = true;
  run = structuredClone(baseline);
  await page.goto(base + `/projects/${project.id}/tasks/${task.id}`);
  await page.getByRole('button', { name: 'Обновить процесс', exact: true }).click();
  await page.getByRole('alert').filter({ hasText: 'Совпадений по описанию' }).waitFor();
  assert.equal(run.id, baseline.id);
  assert.equal(run.currentUserPrompt, baseline.currentUserPrompt);
  assert.equal(run.status, 'WaitingForUser');
  assert.equal(run.refresh, undefined);
  const explicitAi = page.getByRole('button', { name: 'Обновить с ИИ', exact: true });
  assert.equal(await explicitAi.isEnabled(), true);
  automatic = false; noMatch = false;
  await explicitAi.click();
  await page.getByRole('status', { name: 'Обновление процесса', exact: true }).waitFor();
  assert.equal(run.refresh.mode, 'Ai');
  completeRefresh();
  await page.reload();
  await page.getByRole('status', { name: 'Процесс обновлён', exact: true }).waitFor();
  assert.deepEqual(errors, []);
  console.log('PASS Chrome UI: two explicit modes send distinct requests; automatic restart succeeds without AI; no match preserves the run/question and offers explicit AI; durable success and chronology reason after reload.');
  console.log('PASS Chrome UI: visible maximized window + native narrow-window cases, durable update success after reload, retained chat and independent current-Stage waiting; no clipping, body >=16px, buttons >=14px.');
  console.log('PASS Chrome UI: existing Continue preserved; explicit restart confirmation/cancel, fresh operation/chat, disabled active/busy controls and no task reset. Controlled data only. Screenshots: ' + artifacts);
} finally { await browser?.close(); await new Promise(done => server.close(done)); }
