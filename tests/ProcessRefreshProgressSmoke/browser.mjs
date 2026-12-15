import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { mkdir, readFile } from 'node:fs/promises';
import { extname, resolve, sep } from 'node:path';
import { pathToFileURL } from 'node:url';

assert(process.env.BOY_SCOUT_VERIFY_SESSION, 'Run through scripts/invoke-verify.ps1');
const { chromium } = await import(pathToFileURL(resolve(process.argv[2], 'index.mjs')));
const output = resolve('artifacts/process-refresh-progress');
await mkdir(output, { recursive: true });
const root = resolve('src/TodoGraph.Api/wwwroot');
const project = { id: 'progress-project', name: 'Проверка сохранения прогресса', fullPath: 'C:/projects/progress' };
const task = { id: 'progress-task', projectId: project.id, title: 'Обновление процесса с длинной историей и дополнительным объединением результатов',
  description: 'Сохранить готовые части анализа после перезагрузки и продолжения.', images: [], isArchived: false };
const taskPath = `/api/projects/${project.id}/tasks/${task.id}`;
const runPath = taskPath + '/process-run';
const baseline = { id: 'old-run', projectTaskId: task.id, processId: 'process', processName: 'Проверка актуальной версии процесса',
  status: 'Stopped', currentBlockId: 'block', currentStageId: 'review', currentStageExecutionId: 'execution',
  currentUserPrompt: null, pendingUserResponse: null, error: null, hasProcessChanges: true,
  description: task.description, artifacts: [], taskLog: [],
  stages: [{ stageId: 'review', position: '1.1', title: 'Проверка сохранённых результатов' }],
  stageExecutions: [{ executionId: 'execution', blockId: 'block', stageId: 'review', stagePosition: '1.1', stageTitle: 'Проверка сохранённых результатов',
    sequence: 1, executionNumber: 1, chatUrl: null, timing: null }] };
const source = { phase: 'Source', round: 0, totalsFinal: false, plannedSubagents: 12, completedSubagents: 4,
  activeSubagents: 3, plannedSessions: 13, createdSessions: 8, phaseTotal: 12, phaseCompleted: 4 };
const operation = { id: 42, projectId: project.id, projectTaskId: task.id, runId: 'old-run', status: 'Assessing', isActive: true,
  canContinue: false, sessionId: 'ses_progress', chatUrl: 'http://127.0.0.1:4096/session/ses_progress', error: null,
  startedAt: '2026-11-12T09:00:00Z', progress: source };
let run = { ...structuredClone(baseline), refresh: structuredClone(operation) };
let continuations = 0;
let chronology = [];
const errors = [];
const server = createServer(async (request, response) => {
  const path = new URL(request.url, 'http://localhost').pathname;
  const json = value => { response.writeHead(200, { 'content-type': 'application/json' }); response.end(JSON.stringify(value)); };
  try {
    if (path.startsWith('/api/')) {
      if (path === runPath + '/refresh/continue' && request.method === 'POST') {
        const chunks = []; for await (const chunk of request) chunks.push(chunk);
        assert.deepEqual(JSON.parse(Buffer.concat(chunks).toString()), { expectedRunId: 'old-run', expectedRefreshId: 42 });
        continuations++;
        run.refresh = { ...run.refresh, status: 'Assessing', isActive: true, canContinue: false, error: null };
        return json(run);
      }
      assert.equal(request.method, 'GET', `Unexpected mutation: ${path}`);
      if (path === '/api/projects') return json([project]);
      if (path === '/api/inbox' || path === '/api/processes' || path.endsWith('/artifact-comments') || path.endsWith('/history')) return json([]);
      if (path === taskPath) return json(task);
      if (path === runPath) return json(run);
      if (path === taskPath + '/timeline') return json({ items: chronology, nextCursor: null,
        timing: { asOf: new Date().toISOString(), processingMilliseconds: chronology.length ? 90000 : 0, waitingMilliseconds: chronology.length ? 5000 : 0,
          measuredExecutions: 0, unmeasuredExecutions: 1, measuredRefreshes: chronology.length ? 2 : 0, unmeasuredRefreshes: chronology.length ? 1 : 0 } });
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
let browser;
try {
  browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  const page = await browser.newPage({ viewport: null, locale: 'ru-RU' });
  page.on('pageerror', error => errors.push(error.message));
  const url = `http://127.0.0.1:${server.address().port}/projects/${project.id}/tasks/${task.id}`;
  const panel = page.getByRole('region', { name: 'Прогресс обновления процесса', exact: true });
  const load = async () => { await page.goto(url); await panel.waitFor(); };
  await load();
  await panel.getByText('Субагенты: готово 4 из 12 запланированных.', { exact: true }).waitFor();
  await panel.getByText('Сессии: создано 8 из 13 запланированных (1 основная + 12 дочерних).', { exact: true }).waitFor();
  assert.equal(await panel.locator('progress').getAttribute('value'), '4');
  run.refresh.progress = { ...source, completedSubagents: 5, phaseCompleted: 5 };
  await panel.getByText('Субагенты: готово 5 из 12 запланированных.', { exact: true }).waitFor();
  await page.reload();
  await panel.getByText('Субагенты: готово 5 из 12 запланированных.', { exact: true }).waitFor();
  assert.equal(continuations, 0, 'Polling/reload mutated the operation');
  const layout = async name => {
    await panel.scrollIntoViewIfNeeded();
    const measured = await panel.evaluate(element => ({ width: innerWidth,
      fonts: [...element.querySelectorAll('p, b')].map(node => parseFloat(getComputedStyle(node).fontSize)),
      clipped: element.scrollWidth > element.clientWidth + 1, overflow: document.documentElement.scrollWidth > innerWidth,
      outside: [...element.querySelectorAll('p, progress')].some(node => {
        const box = node.getBoundingClientRect(), parent = element.getBoundingClientRect();
        return box.left < parent.left - 1 || box.right > parent.right + 1;
      }) }));
    assert(measured.fonts.every(font => font >= 16) && !measured.clipped && !measured.overflow && !measured.outside, JSON.stringify(measured));
    console.log(`PASS: ${name} layout at ${measured.width}px, body text >=16px, no clipping/overflow`);
    await page.screenshot({ path: resolve(output, `${name}.png`), fullPage: true });
  };
  await layout('maximized');
  // Resize the actual Chrome window, keeping viewport:null (no artificial viewport).
  const cdp = await page.context().newCDPSession(page);
  const { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 390, height: 900 } });
  await page.waitForFunction(() => innerWidth < 800);
  await layout('narrow-window');
  run.refresh.progress = { ...source, phase: 'Synthesis', round: 1, plannedSubagents: 15, completedSubagents: 12,
    plannedSessions: 16, createdSessions: 15, phaseTotal: 3, phaseCompleted: 0, activeSubagents: 2 };
  await load();
  await panel.getByText('Объединение результатов · проход 1', { exact: true }).waitFor();
  await panel.getByText('Субагенты: готово 12 из 15 запланированных.', { exact: true }).waitFor();
  assert.equal(await panel.locator('progress').getAttribute('max'), '3');
  await layout('synthesis');
  run.refresh = { ...run.refresh, status: 'Interrupted', isActive: false, canContinue: true, error: 'Нет связи с OpenCode. Чат и готовые части сохранены.' };
  await load();
  await panel.getByText('Субагенты: готово 12 из 15 запланированных.', { exact: true }).waitFor();
  assert(!await panel.getByText('Сейчас обрабатывается:', { exact: false }).count());
  await page.getByRole('button', { name: 'Продолжить обновление', exact: true }).click();
  await panel.getByText('Субагенты: готово 12 из 15 запланированных.', { exact: true }).waitFor();
  assert.equal(continuations, 1);
  assert.equal(run.refresh.id, 42);
  run.refresh.progress = { ...run.refresh.progress, phase: 'Decision', round: 0, totalsFinal: true,
    completedSubagents: 15, createdSessions: 16, activeSubagents: 0, phaseTotal: 0, phaseCompleted: 0 };
  await load();
  await panel.getByText('Выбор этапа продолжения', { exact: true }).waitFor();
  assert.equal(await panel.locator('progress').count(), 0, 'An overall fake percentage appeared');
  run = { ...run, id: 'new-run', hasProcessChanges: false, refresh: { ...run.refresh, status: 'Completed', isActive: false } };
  await load();
  await panel.getByText('Обновление завершено', { exact: true }).waitFor();
  await panel.getByText('Субагенты: готово 15 из 15 запланированных.', { exact: true }).waitFor();
  run = { ...structuredClone(baseline), refresh: { ...structuredClone(operation), progress: { ...source, phase: 'Decision', totalsFinal: true,
    plannedSubagents: 0, completedSubagents: 0, activeSubagents: 0, plannedSessions: 1, createdSessions: 1, phaseTotal: 0, phaseCompleted: 0 } } };
  await load();
  await panel.getByText('Субагенты: готово 0 из 0 запланированных.', { exact: true }).waitFor();
  await panel.getByText('Сессии: создано 1 из 1 запланированных (1 основная + 0 дочерних).', { exact: true }).waitFor();
  const measuredTiming = { startedAt: operation.startedAt, updatedAt: '2026-11-12T09:01:02Z',
    processingMilliseconds: 60000, waitingMilliseconds: 2000, state: 'Finished' };
  const event = (id, status, timing) => ({ id: `refresh:${id}`, runSequence: 1, runId: 'old-run', processId: 'process',
    processName: baseline.processName, kind: 'ProcessRefresh', occurredAt: operation.startedAt, previousRunId: null,
    historical: false, current: false, execution: null, artifacts: [], decisions: [],
    refresh: { ...operation, id, status, isActive: false, timing, progress: { ...source, totalsFinal: true },
      error: status === 'Failed' ? 'Ошибка оценки. История задачи сохранена.' : null } });
  chronology = [event(44, 'Failed', null), event(43, 'Failed', { ...measuredTiming, processingMilliseconds: 30000, waitingMilliseconds: 3000 }),
    event(42, 'Completed', measuredTiming)];
  await page.getByRole('tab', { name: 'Хронология', exact: true }).click();
  const timeline = page.getByRole('region', { name: 'Хронология этапов', exact: true });
  await timeline.getByRole('heading', { name: 'Обновление процесса · попытка №42', exact: true }).waitFor();
  await timeline.getByText('Включено обновлений процесса: 2.', { exact: true }).waitFor();
  await timeline.getByText('Обновлений без измерений: 1. Их время не включено в сумму.', { exact: true }).waitFor();
  const attempt = timeline.locator('[data-execution-id="refresh:42"]');
  assert.equal(await attempt.locator('[data-refresh-timing="processing"]').textContent(), '00:01:00');
  assert.equal(await attempt.locator('[data-refresh-timing="waiting"]').textContent(), '00:00:02');
  assert.equal(await attempt.getByRole('link', { name: 'Открыть чат обновления процесса', exact: true }).getAttribute('href'), operation.chatUrl);
  await timeline.getByText('Время обновления не измерено.', { exact: true }).waitFor();
  const timelineLayout = await timeline.evaluate(element => ({ width: innerWidth, clipped: element.scrollWidth > element.clientWidth + 1,
    overflow: document.documentElement.scrollWidth > innerWidth,
    fonts: [...element.querySelectorAll('.refresh-details p')].map(node => parseFloat(getComputedStyle(node).fontSize)) }));
  assert(!timelineLayout.clipped && !timelineLayout.overflow && timelineLayout.fonts.every(font => font >= 16), JSON.stringify(timelineLayout));
  await page.screenshot({ path: resolve(output, 'chronology-narrow.png'), fullPage: true });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  await page.waitForFunction(() => innerWidth > 800);
  await page.screenshot({ path: resolve(output, 'chronology-maximized.png'), fullPage: true });
  await page.reload();
  await page.getByRole('tab', { name: 'Хронология', exact: true }).click();
  await timeline.getByRole('heading', { name: 'Обновление процесса · попытка №42', exact: true }).waitFor();
  assert.equal(await timeline.locator('[data-execution-id="refresh:42"]').count(), 1);
  console.log('PASS: completed/failed/unmeasured attempts, chat, processing/queue duration and inclusive chronology totals survive reload; narrow typography/layout');
  run.refresh.progress = null;
  await page.reload();
  await page.getByRole('status', { name: 'Обновление процесса', exact: true }).waitFor();
  assert.equal(await panel.count(), 0, 'Legacy state invented progress');
  assert.deepEqual(errors, []);
  console.log('PASS: polling/reload, provisional source plan, synthesis growth, interruption/continuation, final selection/completion, direct and legacy UI');
} finally {
  await browser?.close();
  await new Promise(done => server.close(done));
}
