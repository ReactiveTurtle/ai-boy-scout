// Installed verification is read-only: no analysis/task/permission/launch POST.
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const { DatabaseSync, backup } = require('node:sqlite');
const { chromium } = require(path.join(process.env.LOCALAPPDATA, 'Temp', 'opencode', 'node_modules', 'playwright'));

(async () => {
  assert.ok(process.env.BOY_SCOUT_VERIFY_SESSION, 'Use scripts/invoke-verify.ps1');
  const output = path.resolve(process.argv[3] ?? process.argv[2]);
  const preparing = process.argv[2] === '--prepare';
  const file = path.join(output, 'fixture.json');
  const origin = 'http://127.0.0.1:5207';
  const projectId = '37db93da-0111-4b8f-ba22-db7b003d91bb', taskId = 'd32863e9-6c0b-4d0e-a73d-8240569cfdaf';
  const processId = '8d537020-40fe-4d74-8911-ac9305003f42';
  const read = async route => { const response = await fetch(origin + route); assert.equal(response.status, 200, route); return response.json(); };
  const taskPath = `/api/projects/${projectId}/tasks/${taskId}`;
  if (preparing) {
    await fs.mkdir(output, { recursive: true });
    const application = await read(`/api/projects/${projectId}/application`);
    for (const task of application.tasks) assert.equal((await read(task.statusUrl)).canStop, false, 'Do not stop active task runtimes to install UI');
    const run = await read(taskPath + '/process-run');
    const databasePath = path.join(process.env.LOCALAPPDATA, 'todo-graph-v2', 'todo-graph.db');
    const db = new DatabaseSync(databasePath, { readOnly: true });
    try { await backup(db, path.join(output, 'before-update.db')); } finally { db.close(); }
    const snapshot = new DatabaseSync(path.join(output, 'before-update.db'), { readOnly: true });
    try { assert.equal(snapshot.prepare('PRAGMA integrity_check').get().integrity_check, 'ok'); } finally { snapshot.close(); }
    await fs.writeFile(file, JSON.stringify({ output, origin, databasePath, taskPath, processId,
      beforeRun: { id: run.id, status: run.status, stageId: run.currentStageId, prompt: run.currentUserPrompt } }, null, 2));
    console.log('PASS preflight: no active runtime; online SQLite backup integrity=ok. ' + file);
    return;
  }
  const fixture = JSON.parse(await fs.readFile(file, 'utf8'));
  assert.equal((await read('/api/health')).status, 'ok');
  const db = new DatabaseSync(fixture.databasePath, { readOnly: true });
  let migrationCount;
  try {
    const migrations = db.prepare('SELECT MigrationId FROM __EFMigrationsHistory').all().map(row => row.MigrationId);
    assert.ok(migrations.includes('20261116160000_AddTaskAnalysisComment'));
    migrationCount = migrations.length;
    assert.ok(db.prepare('PRAGMA table_info(task_analyses)').all().some(row => row.name === 'Comment'));
  } finally { db.close(); }
  const analyses = await read(fixture.taskPath + '/analyses');
  for (const row of analyses.items) assert.ok(Object.hasOwn(row, 'comment'));
  const run = await read(fixture.taskPath + '/process-run');
  assert.equal(run.id, fixture.beforeRun.id); assert.equal(run.currentStageId, fixture.beforeRun.stageId);
  assert.equal(run.currentUserPrompt, fixture.beforeRun.prompt); assert.equal(run.status, fixture.beforeRun.status);
  const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  const writes = [], errors = [];
  try {
    const context = await browser.newContext({ viewport: null });
    const page = await context.newPage(); page.setDefaultTimeout(25000);
    page.on('request', request => { if (request.method() !== 'GET') writes.push({ method: request.method(), url: request.url() }); });
    page.on('pageerror', error => errors.push(error.message));
    await page.goto(origin + fixture.taskPath.replace('/api', ''));
    const panel = page.locator('app-task-analysis');
    const field = panel.getByLabel('На что обратить внимание', { exact: false });
    await field.waitFor();
    assert.equal(await field.getAttribute('maxlength'), '4000');
    await field.fill('Проверка установленного поля: конкретную неполадку можно указать до ручного запуска. Анализ не отправляется.');
    assert.equal(await field.evaluate(element => getComputedStyle(element).fontSize), '16px');
    await field.scrollIntoViewIfNeeded();
    await page.screenshot({ path: path.join(output, 'installed-comment.png') });
    await field.fill('');
    assert.deepEqual(writes, []); assert.deepEqual(errors, []);
    const result = { passed: true, migrationCount, currentRun: run.id, revision: run.definitionRevision,
      status: run.status, writes, errors, note: 'Installed field/migration/API verified without sending a real analysis or answering the task.' };
    await fs.writeFile(path.join(output, 'installed-result.json'), JSON.stringify(result, null, 2));
    console.log(JSON.stringify(result, null, 2));
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
