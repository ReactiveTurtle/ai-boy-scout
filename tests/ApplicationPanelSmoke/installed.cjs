const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const arguments_ = process.argv.slice(2);
const candidateSchema = arguments_.includes('--candidate-schema');
const [playwright, projectId, output, base = 'http://127.0.0.1:5207'] = arguments_.filter(argument => argument !== '--candidate-schema');
const { chromium } = require(playwright);
// Installed check is read-only. No save/start/stop/feedback/task action may reach the API.
(async () => {
  fs.mkdirSync(output, { recursive: true });
  const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  try {
    const context = await browser.newContext({ viewport: null }); const page = await context.newPage(); page.setDefaultTimeout(20000);
    const writes = [], errors = [];
    page.on('pageerror', error => errors.push(error.message));
    await page.route('**/api/**', async route => {
      if (['GET', 'HEAD', 'OPTIONS'].includes(route.request().method())) return route.continue();
      writes.push(`${route.request().method()} ${route.request().url()}`); return route.abort();
    });
    const panelUrl = `${base}/api/projects/${projectId}/application-panel`;
    const profileUrl = `${base}/api/projects/${projectId}/application-profile`;
    const beforeResponse = await page.request.get(panelUrl); assert.equal(beforeResponse.status(), 200); const before = await beforeResponse.json();
    const profile = await (await page.request.get(profileUrl)).json();
    await page.goto(`${base}/projects/${projectId}/settings#application-panel`);
    const editor = page.getByRole('region', { name: 'Панель приложения', exact: true });
    await editor.getByText(`Версия ${before.revision}`, { exact: false }).waitFor();
    const add = editor.getByRole('button', { name: 'Добавить сценарий', exact: true });
    let checkedDraft = false;
    if (profile.services.length && before.definition.launches.length < 16) {
      await add.and(page.locator(':enabled')).waitFor(); await add.click();
      const form = editor.locator('.preset-editor').last();
      await form.getByLabel('Название сценария', { exact: true }).fill('Проверка панели — не сохранять');
      assert.equal(await form.getByLabel('Название сценария', { exact: true }).evaluate(node => getComputedStyle(node).fontSize), '16px');
      checkedDraft = true;
    }
    let checkedHttpDraft = false;
    if (profile.services.length && (before.definition.checks ?? []).length < 8) {
      await editor.getByRole('button', { name: 'Добавить HTTP-проверку', exact: true }).click();
      const check = editor.locator('.http-check').last();
      await check.getByLabel('Название проверки', { exact: true }).fill('Проверка HTTP — только несохранённый черновик');
      await check.getByLabel('Сервис', { exact: true }).selectOption(profile.services[0].name);
      await check.getByLabel('Путь проверки', { exact: true }).fill('/health');
      assert.equal(await check.getByLabel('Путь проверки', { exact: true }).evaluate(node => getComputedStyle(node).fontSize), '16px');
      assert.equal(await check.getByLabel('HTTP-порт', { exact: true }).evaluate(node => getComputedStyle(node).fontSize), '16px');
      checkedHttpDraft = true;
    }
    if (checkedHttpDraft) await editor.locator('.http-check').last().scrollIntoViewIfNeeded();
    await page.screenshot({ path: path.join(output, 'installed-panel.png'), fullPage: true });
    assert.deepEqual(await (await page.request.get(panelUrl)).json(), before, 'Unsaved editor draft must not change project metadata');
    assert.deepEqual(await (await page.request.get(profileUrl)).json(), profile, 'Panel editor must not change executable bundle');
    assert.deepEqual(writes, []); assert.deepEqual(errors, []);
    let schema = null;
    if (candidateSchema) {
      const { DatabaseSync } = require('node:sqlite');
      const db = new DatabaseSync(path.join(process.env.LOCALAPPDATA, 'todo-graph-v2', 'todo-graph.db'), { readOnly: true });
      try {
        const migration = db.prepare('SELECT MigrationId FROM __EFMigrationsHistory WHERE MigrationId = ?').get('20261120094924_AddApplicationPanelPreparation');
        assert.ok(migration, 'Installed candidate migration is missing');
        const columns = db.prepare('PRAGMA table_info(application_panel_preparations)').all().map(column => column.name);
        for (const column of ['Id', 'ProjectId', 'ProcessId', 'PanelRevision', 'ProfileVersion', 'Generation', 'SessionId', 'Status', 'BaseSource', 'DraftSource'])
          assert.ok(columns.includes(column), `Installed candidate scope column missing: ${column}`);
        const indexes = db.prepare('PRAGMA index_list(application_panel_preparations)').all().map(index => ({ name: index.name, unique: index.unique, partial: index.partial }));
        assert.ok(indexes.some(index => index.name === 'IX_application_panel_preparations_ProcessId' && index.unique === 1 && index.partial === 1));
        assert.ok(indexes.some(index => index.name === 'IX_application_panel_preparations_ProcessId_DecisionId' && index.unique === 1));
        schema = { migration: migration.MigrationId, columns, indexes, readOnly: true, preparationsSeeded: false };
      } finally { db.close(); }
    }
    fs.writeFileSync(path.join(output, 'installed-result.json'), JSON.stringify({ status: 'PASS', projectId, revision: before.revision,
      checkedUnsavedDraft: checkedDraft, checkedHttpDraft, candidateSchema: schema, writes, errors, actions: 'Opened installed panel editor and inspected unsaved preset/HTTP drafts; optional schema-only read. No save/probe/launch/stop, preparation seeding or task changes.' }, null, 2));
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
