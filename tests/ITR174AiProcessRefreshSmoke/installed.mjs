import assert from 'node:assert/strict';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
import { randomUUID } from 'node:crypto';

const base = 'http://127.0.0.1:5207';
assert.equal((await (await fetch(base + '/api/health')).json()).status, 'ok');
const projectId = randomUUID();
const taskId = randomUUID();
const response = await fetch(`${base}/api/projects/${projectId}/tasks/${taskId}/process-run/refresh`, {
  method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ expectedRunId: randomUUID() }),
});
assert.equal(response.status, 404, 'Installed refresh endpoint/DI did not reject a nonexistent task cleanly.');
const { chromium } = await import(pathToFileURL(resolve(process.argv[2], 'index.mjs')));
const browser = await chromium.launch({ channel: 'msedge', headless: true });
try {
  const page = await browser.newPage();
  const scripts = [];
  const errors = [];
  page.on('pageerror', error => errors.push(error.message));
  const captureScript = response => { if (response.ok() && response.url().endsWith('.js')) scripts.push(response.text().catch(() => '')); };
  page.on('response', captureScript);
  await page.goto(`${base}/projects/${projectId}/tasks/${taskId}`);
  await page.getByRole('heading', { name: 'Задача не найдена', exact: true }).waitFor();
  const source = (await Promise.all(scripts)).join('\n');
  page.off('response', captureScript);
  assert(source.includes('ИИ определяет этап') && source.includes('ИИ выбрал этап после обновления процесса'),
    'Installed task-page bundle lacks the AI refresh behavior text/log label.');
  assert(source.includes('Открыть чат обновления процесса') && source.includes('Обновление продолжится, даже если закрыть эту страницу'),
    'Installed task-page bundle lacks the durable update-state/chat panel.');
  assert(source.includes('Продолжить обновление'), 'Installed task-page bundle lacks resumable update action.');
  let pending;
  const projects = await (await fetch(base + '/api/projects')).json();
  for (const project of projects) {
    const tasks = await (await fetch(`${base}/api/projects/${project.id}/tasks`)).json();
    for (const task of tasks) {
      const response = await fetch(`${base}/api/projects/${project.id}/tasks/${task.id}/process-run`);
      if (!response.ok) continue;
      const run = await response.json();
      if (run?.refresh?.canContinue && run.refresh.runId === run.id && ['Stopped', 'Completed', 'Stopping'].includes(run.status)) {
        pending = { projectId: project.id, taskId: task.id, run }; break;
      }
    }
    if (pending) break;
  }
  if (pending) {
    await page.goto(`${base}/projects/${pending.projectId}/tasks/${pending.taskId}`);
    const action = page.getByRole('button', { name: 'Продолжить обновление', exact: true });
    await action.waitFor();
    assert(await action.isEnabled(), 'A real interrupted update cannot be continued from the installed panel.');
    assert.equal(await page.getByRole('button', { name: 'Повторить обновление процесса', exact: true }).count(), 0);
    if (pending.run.refresh.chatUrl) assert.equal(await page.getByRole('link', { name: 'Открыть чат обновления процесса', exact: true }).getAttribute('href'), pending.run.refresh.chatUrl);
    assert(!/повторите обновление/i.test(pending.run.refresh.error ?? ''), 'Legacy interruption still instructs the user to repeat the assessment.');
    console.log('PASS installed real interruption panel: Continue is enabled, the saved chat link is retained, and repeat wording/action is absent. Read-only check; continuation was not clicked.');
  }
  assert.deepEqual(errors, []);
  console.log('PASS installed TodoGraph: API healthy, AI refresh route resolves dependencies and returns 404 for a nonexistent task; Edge loads the published AI refresh UI without page errors. No existing task was migrated.');
} finally { await browser.close(); }
