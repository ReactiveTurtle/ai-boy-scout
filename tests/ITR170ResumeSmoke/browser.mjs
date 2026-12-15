import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { readFile } from 'node:fs/promises';
import { resolve, extname, sep } from 'node:path';
import { pathToFileURL } from 'node:url';

const { chromium } = await import(pathToFileURL(resolve(process.argv[2], 'index.mjs')));
const root = resolve('src/TodoGraph.Api/wwwroot');
const project = { id: 'resume-project', name: 'Проект проверки возобновления', fullPath: 'C:\\projects\\resume' };
const task = { id: 'resume-task', projectId: project.id, title: 'Длинное русское название задачи для проверки остановки и возобновления процесса',
  description: 'Сохранить уже выполненную работу и продолжить текущий этап.', initialDescription: 'Начальные требования',
  taskNumber: null, parentBranch: null, worktreePath: null, worktreeBranch: null, gitLabMergeRequestUrl: null, isArchived: false, images: [] };
const taskPath = `/api/projects/${project.id}/tasks/${task.id}`;
const runPath = taskPath + '/process-run';
const pagePath = `/projects/${project.id}/tasks/${task.id}`;
const baseline = { id: 'original-run', projectTaskId: task.id, processId: 'profile', processName: 'Проверка возобновления процесса',
  status: 'Running', currentBlockId: 'block', currentStageId: 'stage', currentStageExecutionId: 'execution', currentArtifactId: null,
  currentUserPrompt: null, pendingUserResponse: null, error: null, currentStageWorkflow: null, currentStageCompletionCriteria: null,
  currentStageResumeLogSequence: null, canChangeStageModel: false, canRequestStageResult: false, hasProcessChanges: false,
  gitLabMergeRequestUrl: null, workingDirectory: null, description: task.description, artifacts: [],
  stageExecutions: [{ executionId: 'execution', blockId: 'block', stageId: 'stage', stagePosition: '1.1',
    stageTitle: 'Согласование недостающих данных и границ реализации', sequence: 1, executionNumber: 1, chatUrl: null, timing: null }],
  stages: [{ stageId: 'stage', position: '1.1', title: 'Согласование недостающих данных и границ реализации' }], taskLog: [] };
let run = structuredClone(baseline);
let stops = 0;
let resumes = 0;
let archives = 0;
let restores = 0;
let failResume = false;
let holdResume;
const errors = [];
const append = kind => run.taskLog.push({ sequence: run.taskLog.length + 1, stageExecutionId: 'execution', stageId: 'stage', executionNumber: 1, kind, text: kind });
const server = createServer(async (request, response) => {
  const path = new URL(request.url, 'http://localhost').pathname;
  const json = (value, status = 200) => { response.writeHead(status, { 'content-type': 'application/json' }); response.end(JSON.stringify(value)); };
  try {
    if (path.startsWith('/api/')) {
      const chunks = []; for await (const chunk of request) chunks.push(chunk);
      const raw = Buffer.concat(chunks).toString();
      if (path === runPath + '/stop') {
        stops++; run.status = 'Stopped'; run.currentUserPrompt = null;
        append('ProcessStopRequested'); append('ProcessStopped'); return json(run);
      }
      if (path === runPath + '/resume') {
        resumes++;
        assert.deepEqual(JSON.parse(raw), { expectedRunId: run.id, expectedStopLogSequence: run.taskLog.at(-1).sequence });
        if (failResume) { failResume = false; return json({ error: 'Состояние изменилось. Обновите задачу.' }, 409); }
        if (holdResume) await holdResume;
        run.status = 'Running'; append('ProcessResumed'); run.currentStageResumeLogSequence = run.taskLog.at(-1).sequence;
        return json(run);
      }
      if (path === taskPath + '/archive') { archives++; task.isArchived = true; return json(task); }
      if (path === taskPath + '/restore') { restores++; task.isArchived = false; return json(task); }
      if (request.method !== 'GET') throw new Error(`Unexpected mutation ${path}`);
      if (path === '/api/inbox') return json([]);
      if (path === '/api/projects') return json([project]);
      if (path === '/api/processes') return json([]);
      if (path === taskPath) return json(task);
      if (path === runPath) return json(run);
      if (path === runPath + '/history' || path.endsWith('/artifact-comments')) return json([]);
      if (path === `/api/projects/${project.id}/tasks`) return json(task.isArchived ? [] : [task]);
      if (path === `/api/projects/${project.id}/tasks/archived`) return json(task.isArchived ? [task] : []);
      return json(null, 404);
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
  browser = await chromium.launch({ channel: 'msedge', headless: true });
  const page = await browser.newPage({ viewport: { width: 1440, height: 1000 }, locale: 'ru-RU' });
  page.on('pageerror', error => errors.push(error.message));
  const stop = () => page.getByRole('button', { name: 'Остановить процесс', exact: true });
  const resume = () => page.getByRole('button', { name: 'Возобновить процесс', exact: true });
  const dialogClick = async (button, accept, expected) => {
    const dialog = page.waitForEvent('dialog');
    const clicked = button.click();
    const popup = await dialog;
    assert.equal(popup.type(), 'confirm'); assert.match(popup.message(), expected);
    await (accept ? popup.accept() : popup.dismiss()); await clicked;
  };
  for (const status of ['Running', 'WaitingForUser', 'WaitingForGitLabReview', 'Blocked', 'Stopping']) {
    run = { ...structuredClone(baseline), status, currentUserPrompt: status === 'WaitingForUser' ? 'Неотвеченный вопрос' : null };
    await page.goto(base + pagePath);
    const action = status === 'Stopping' ? page.getByRole('button', { name: 'Повторить остановку', exact: true }) : stop();
    await dialogClick(action, false, /Остановить процесс\?/);
    assert.equal(stops, 0, `${status}: cancel sent stop`);
    assert.equal(run.status, status);
  }
  run = structuredClone(baseline);
  await page.goto(base + pagePath);
  await dialogClick(stop(), true, /можно будет возобновить/);
  await resume().waitFor(); assert.equal(stops, 1);
  failResume = true;
  await resume().click();
  await page.getByRole('alert').filter({ hasText: 'Состояние изменилось' }).waitFor();
  assert(await resume().isEnabled()); assert.equal(run.status, 'Stopped');
  let release;
  holdResume = new Promise(done => { release = done; });
  await resume().click();
  const busy = page.getByRole('button', { name: 'Возобновляем…', exact: true });
  await busy.waitFor(); assert.equal(await busy.isEnabled(), false);
  release(); holdResume = null;
  await stop().waitFor(); assert.equal(resumes, 2);
  assert.equal(run.id, baseline.id); assert.equal(run.currentStageExecutionId, baseline.currentStageExecutionId);
  assert.equal(run.taskLog.at(-1).kind, 'ProcessResumed');
  for (const width of [1440, 390, 320]) {
    run.status = 'Stopped';
    await page.setViewportSize({ width, height: 1000 });
    await page.goto(base + pagePath); await resume().waitFor(); await resume().scrollIntoViewIfNeeded();
    const layout = await resume().evaluate(button => {
      const box = button.getBoundingClientRect();
      return { font: parseFloat(getComputedStyle(button).fontSize), clipped: button.scrollWidth > button.clientWidth + 1,
        outside: box.right > innerWidth || box.left < 0, overflow: document.documentElement.scrollWidth > innerWidth };
    });
    assert(layout.font >= 14); assert.equal(layout.clipped || layout.outside || layout.overflow, false, JSON.stringify({ width, ...layout }));
  }
  run.status = 'Completed'; await page.goto(base + pagePath);
  await page.getByText('Процесс завершён', { exact: true }).waitFor(); assert.equal(await resume().count(), 0);
  await page.goto(base + '/projects/' + project.id);
  await page.getByRole('button', { name: /^Действия с задачей/ }).click();
  await dialogClick(page.getByRole('button', { name: 'Архивировать задачу', exact: true }), false, /Архивировать задачу\?/);
  assert.equal(archives, 0); assert.equal(task.isArchived, false);
  await dialogClick(page.getByRole('button', { name: 'Архивировать задачу', exact: true }), true, /можно будет вернуть/);
  await page.getByRole('heading', { name: 'Пока нет задач' }).waitFor(); assert.equal(archives, 1);
  await page.getByRole('button', { name: /^Архив/ }).click();
  await page.getByRole('button', { name: /^Действия с задачей/ }).click();
  await page.getByRole('button', { name: 'Вернуть из архива', exact: true }).click();
  await page.getByRole('heading', { name: 'Архив пуст' }).waitFor(); assert.equal(restores, 1);
  assert.deepEqual(errors, []);
  console.log('PASS Edge UI: stop confirm/cancel for all active states, explicit same-run resume, conflict recovery and busy guard; resume fits 1440/390/320px at >=14px; archive cancel/confirm and restore. No live data touched.');
} finally {
  await browser?.close();
  await new Promise(done => server.close(done));
}
