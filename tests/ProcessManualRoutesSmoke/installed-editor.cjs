const assert = require('node:assert/strict');
const path = require('node:path');
const fs = require('node:fs');
const { chromium } = require(process.env.PLAYWRIGHT_MODULE || path.join(require('node:os').homedir(), '.config/opencode/node_modules/playwright'));
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
(async () => {
  const base = process.argv[2] || 'http://127.0.0.1:5207';
  const output = path.resolve('artifacts/process-manual-routes/installed-editor-' + Date.now()); fs.mkdirSync(output, { recursive: true });
  const get = async route => { const response = await fetch(base + route); assert.equal(response.status, 200); return response.json(); };
  const catalog = await get('/api/processes'); let selected;
  for (const process of catalog) {
    const stages = process.blocks.flatMap(block => [...block.stages].sort((a, b) => a.position - b.position).map(stage => ({ stage, block })));
    const found = stages.find(({ stage, block }, index) => !stage.backwardLink && (stage.workflow?.transitions.length ?? 1) <= 32 &&
      (stage.workflow || !stages[index + 1] || stages[index + 1].block.id === block.id));
    if (found) { selected = { process, stage: found.stage }; break; }
  }
  assert.ok(selected, 'supported stage for a local-only mode preview');
  const root = `/api/processes/${selected.process.id}`, before = await get(root), versions = await get(root + '/versions');
  const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  try {
    const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(30000);
    const writes = [], errors = [];
    await page.route('**/api/**', async route => { if (!['GET', 'HEAD'].includes(route.request().method())) { writes.push(route.request().url()); await route.abort(); } else await route.continue(); });
    page.on('pageerror', error => errors.push(error.message));
    const settle = async () => { await page.locator('.graph-panel[data-routing-pending="false"]').waitFor(); await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)))); };
    await page.goto(base + '/processes'); await page.getByLabel('Текущий процесс', { exact: true }).selectOption(selected.process.id);
    const node = page.locator(`.graph-node[data-node-id="${selected.stage.id}"]`); await node.waitFor(); await settle();
    await page.getByRole('button', { name: 'Вместить', exact: true }).click(); await settle(); await node.press('Enter'); await settle();
    const editor = page.getByRole('region', { name: 'Редактор элемента графа', exact: true });
    const panel = editor.getByRole('region', { name: 'Условия исходящих связей', exact: true });
    if (selected.stage.workflow?.routing !== 'OutgoingCount') {
      await panel.getByRole('button', { name: 'Перевести на новые связи', exact: true }).click(); await panel.locator('select').first().waitFor();
      for (const field of await panel.locator('textarea').all()) await field.fill('Local read-only mode preview; never saved or executed');
      const choices = await panel.locator('select').all();
      for (let i = 0; i < choices.length; i++) await choices[i].selectOption(i === 0 ? 'required' : 'none');
      const confirm = panel.getByRole('checkbox'); if (await confirm.count()) await confirm.check();
      await panel.getByRole('button', { name: 'Перевести этап в черновике', exact: true }).click();
    }
    const mode = panel.getByLabel('Следующую связь выбирает', { exact: true }); await mode.waitFor();
    await mode.selectOption('Manual'); assert.equal(await mode.inputValue(), 'Manual');
    assert.equal(await mode.evaluate(element => getComputedStyle(element).fontSize), '16px');
    await page.screenshot({ path: path.join(output, 'manual-mode-live-local-draft.png') });
    page.once('dialog', dialog => dialog.accept()); await page.getByRole('button', { name: 'Сбросить', exact: true }).click(); await settle();
    assert.deepEqual(await get(root), before); assert.deepEqual(await get(root + '/versions'), versions); assert.deepEqual(writes, []); assert.deepEqual(errors, []);
    fs.writeFileSync(path.join(output, 'result.json'), JSON.stringify({ processId: selected.process.id, stageId: selected.stage.id, revision: before.definitionRevision, writes, errors, discarded: true }, null, 2));
    console.log(`PASS installed live editor: Manual selection in spacious dock, local draft only, explicit discard; no browser writes and definition/journal unchanged. Evidence: ${output}`);
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
