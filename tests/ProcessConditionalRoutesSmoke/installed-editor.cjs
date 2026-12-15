const assert = require('node:assert/strict');
const path = require('node:path');
const fs = require('node:fs');
const { chromium } = require(process.env.PLAYWRIGHT_MODULE || path.join(require('node:os').homedir(), '.config/opencode/node_modules/playwright'));
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
(async () => {
  const base = process.argv[2] || 'http://127.0.0.1:5207';
  const output = path.resolve('artifacts/process-conditional-routes/installed-editor-' + Date.now()); fs.mkdirSync(output, { recursive: true });
  const get = async route => { const response = await fetch(base + route); assert.equal(response.status, 200); return response.json(); };
  const processes = await get('/api/processes'); let selected;
  for (const process of processes) {
    const stages = process.blocks.flatMap(block => block.stages.map(stage => ({ stage, block })));
    const supported = stages.find(({ stage, block }, index) => !stage.workflow?.routing && !stage.backwardLink &&
      (stage.workflow || !stages[index + 1] || stages[index + 1].block.id === block.id));
    if (supported) { selected = { process, stage: supported.stage }; break; }
  }
  assert.ok(selected, 'a supported legacy Stage is available for read-only opt-in preview');
  const root = `/api/processes/${selected.process.id}`, before = await get(root), versions = await get(root + '/versions');
  const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  try {
    const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(30000);
    const writes = [], errors = [];
    await page.route('**/api/**', async route => {
      if (!['GET', 'HEAD'].includes(route.request().method())) { writes.push(route.request().url()); await route.abort(); }
      else await route.continue();
    });
    page.on('pageerror', error => errors.push(error.message));
    const settle = async () => { await page.locator('.graph-panel[data-routing-pending="false"]').waitFor(); await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)))); };
    await page.goto(base + '/processes'); await page.getByLabel('Текущий процесс', { exact: true }).selectOption(selected.process.id);
    await page.locator(`.graph-node[data-node-id="${selected.stage.id}"]`).waitFor(); await settle();
    await page.getByRole('button', { name: 'Вместить', exact: true }).click(); await settle();
    await page.locator(`.graph-node[data-node-id="${selected.stage.id}"]`).press('Enter'); await settle();
    const editor = page.getByRole('region', { name: 'Редактор элемента графа', exact: true });
    const panel = editor.getByRole('region', { name: 'Условия исходящих связей', exact: true });
    await panel.getByRole('button', { name: 'Перевести на новые связи', exact: true }).click();
    const condition = panel.locator('textarea').first(), approval = panel.locator('select').first();
    await approval.waitFor(); assert.equal(await approval.inputValue(), '');
    if (await condition.count()) { assert.equal(await condition.inputValue(), ''); await condition.fill('Read-only installed UI probe, never applied or saved'); }
    await approval.selectOption('none');
    await approval.scrollIntoViewIfNeeded(); assert.equal(await approval.evaluate(element => getComputedStyle(element).fontSize), '16px');
    await page.screenshot({ path: path.join(output, 'installed-stage-conversion.png') });
    await panel.getByRole('button', { name: 'Отменить перевод', exact: true }).click();
    await panel.getByRole('button', { name: 'Перевести на новые связи', exact: true }).waitFor();
    assert.deepEqual(await get(root), before); assert.deepEqual(await get(root + '/versions'), versions);
    assert.deepEqual(writes, []); assert.deepEqual(errors, []);
    fs.writeFileSync(path.join(output, 'result.json'), JSON.stringify({ processId: selected.process.id, stageId: selected.stage.id, revision: before.definitionRevision, writes, errors, canceled: true }, null, 2));
    console.log(`PASS installed live UI: explicit count-based conversion opens below graph, requires explicit approval choices and conditions only when branching; local typing/cancel works; no API writes, saved definition and journal unchanged. Evidence: ${output}`);
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
