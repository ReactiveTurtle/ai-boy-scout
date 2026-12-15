const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { chromium } = require(process.env.PLAYWRIGHT_MODULE || path.join(require('node:os').homedir(), '.config/opencode/node_modules/playwright'));
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
(async () => {
  const [api, fixturePath, output, ui = api] = process.argv.slice(2);
  const fixtures = JSON.parse(fs.readFileSync(fixturePath, 'utf8'));
  const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  try {
    const context = await browser.newContext({ viewport: null }); const page = await context.newPage(); page.setDefaultTimeout(30000);
    const errors = [], writes = []; page.on('pageerror', error => errors.push(error.message));
    page.on('request', request => { if (request.url().includes('/api/') && !['GET', 'HEAD'].includes(request.method())) writes.push(request.url()); });
    if (ui !== api) await page.route('**/api/**', async route => { const url = new URL(route.request().url()); await route.fulfill({ response: await route.fetch({ url: api + url.pathname + url.search }) }); });
    const read = async f => (await context.request.get(`${api}/api/processes/${f.processId}`)).json();
    const editor = page.getByRole('region', { name: 'Редактор элемента графа', exact: true });
    const settle = async () => {
      await page.locator('.graph-panel[data-routing-pending="false"]').waitFor();
      await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
    };
    const open = async f => { await page.goto(`${ui}/processes`); await page.getByLabel('Текущий процесс', { exact: true }).selectOption(f.processId); await settle(); };
    const stage = async f => { await page.locator(`.graph-node[data-node-id="${f.sourceId}"]`).press('Enter'); await settle(); };
    const edge = async (f, id = 'next') => { await page.locator(`.graph-edge[data-source="${f.sourceId}"]`).nth(id === 'next' ? 0 : 1).press('Enter'); await settle(); };
    const save = async (f, status = 200) => {
      const response = page.waitForResponse(r => r.url().endsWith(`/api/processes/${f.processId}/source`) && r.request().method() === 'PUT');
      await page.getByRole('button', { name: 'Сохранить граф', exact: true }).click();
      assert.equal((await response).status(), status); await settle();
    };
    const count = fixtures.find(f => f.kind === 'count'); const original = await read(count);
    await open(count); await stage(count);
    const positions = async () => page.locator('.graph-node').evaluateAll(nodes => Object.fromEntries(nodes.map(n => [n.dataset.nodeId, [n.dataset.worldX, n.dataset.worldY]])));
    const originalPositions = await positions();
    assert.equal(await editor.evaluate(el => !!el.closest('.editor-dock') && !el.closest('.graph-viewport')), true);
    assert.ok((await editor.boundingBox()).width > 800, 'wide form occupies the workspace, not a graph card');
    const before = 'Общие до: проверить готовность и не повторять выполненные действия.';
    const main = 'Основная работа: исследовать факты и сохранить проверенный результат.';
    const after = 'Общие после: зафиксировать передачу результата без повторной основной работы.';
    await editor.getByLabel('Общие инструкции до работы', { exact: true }).fill(before);
    await editor.getByLabel('Инструкции этапа', { exact: true }).fill(main);
    await editor.getByLabel('Общие инструкции после работы', { exact: true }).fill(after);
    await editor.getByText('Дополнительно: поля ответа и обычные кнопки', { exact: true }).click();
    await editor.getByLabel('Подпись поля', { exact: true }).fill('Проверенное свидетельство');
    assert.equal(await editor.getByLabel('Текст кнопки', { exact: true }).inputValue(), 'Передать замечание');
    await edge(count);
    for (const forbidden of ['Название перехода', 'Когда переходить', 'Условие этой связи']) assert.equal(await editor.getByLabel(forbidden, { exact: true }).count(), 0);
    assert.equal(await editor.getByRole('button', { name: 'Удалить связь', exact: true }).isDisabled(), true);
    const exit = 'Выбранный выход: оформить передачу только по этой связи.';
    const entry = 'Фактический вход: проверить полученную передачу перед работой цели.';
    await editor.getByLabel('Инструкции выбранного выхода', { exact: true }).fill(exit);
    await editor.getByLabel('Инструкции фактического входа', { exact: true }).fill(entry);
    await settle();
    assert.equal(await editor.getByLabel('Целевой этап', { exact: true }).locator('option[value=""]').evaluate(o => o.disabled), true);
    await editor.getByLabel('Целевой этап', { exact: true }).selectOption(count.neighborId);
    await editor.getByLabel('Целевой этап', { exact: true }).selectOption(count.targetId);
    assert.equal(await editor.getByLabel('Инструкции фактического входа', { exact: true }).inputValue(), entry);
    await editor.getByLabel('Инструкции фактического входа', { exact: true }).fill(''); await settle();
    await edge(count);
    assert.equal(await editor.getByLabel('Инструкции фактического входа', { exact: true }).inputValue(), '', 'explicit clearing must not restore the previous route prompt');
    await editor.getByLabel('Целевой этап', { exact: true }).selectOption(''); await settle();
    assert.equal(await editor.getByLabel('Инструкции фактического входа', { exact: true }).isDisabled(), true);
    await editor.getByLabel('Целевой этап', { exact: true }).selectOption(count.targetId);
    await editor.getByLabel('Инструкции фактического входа', { exact: true }).fill(entry); await settle();
    await page.getByRole('button', { name: 'Вместить', exact: true }).click(); await settle();
    await page.getByRole('button', { name: `Создать связь из этапа ${original.blocks[0].stages[0].title}`, exact: true }).click(); await settle();
    await editor.getByLabel('Целевой этап', { exact: true }).selectOption(count.neighborId); await settle();
    assert.equal(await page.locator(`.graph-edge[data-source="${count.sourceId}"]`).count(), 2);
    assert.equal(await editor.locator('.missing-conditions button').count(), 2, 'both old and new output require conditions');
    const noWrite = writes.length;
    await page.getByRole('button', { name: 'Сохранить граф', exact: true }).click(); await settle();
    assert.equal(writes.length, noWrite, 'incomplete branching draft must not reach source API');
    assert.equal((await read(count)).definitionRevision, original.definitionRevision);
    await editor.getByLabel('Условие этой связи', { exact: true }).fill('Нужна проверенная доработка результата');
    await editor.getByLabel('Требуется одобрение этой связи', { exact: true }).check();
    await editor.getByLabel('Инструкции выбранного выхода', { exact: true }).fill('Передать только замечания выбранной ветви');
    await editor.locator('.missing-conditions button').click(); await settle();
    assert.equal(await editor.getByLabel('Инструкции выбранного выхода', { exact: true }).inputValue(), exit);
    await editor.getByLabel('Условие этой связи', { exact: true }).fill('Результат подтверждён проверками и готов к передаче');
    assert.equal(await editor.getByLabel('Условие этой связи', { exact: true }).evaluate(el => getComputedStyle(el).fontSize), '16px');
    await page.screenshot({ path: path.join(output, 'connection-wide.png') });
    await save(count);
    assert.deepEqual(await positions(), originalPositions, 'editing/saving connections must not rearrange the graph');
    let saved = await read(count); let s = saved.blocks[0].stages[0];
    assert.equal(saved.definitionRevision, original.definitionRevision + 1);
    assert.equal(s.beforeInstructions, before); assert.equal(s.instructions, main); assert.equal(s.afterInstructions, after);
    assert.equal(s.workflow.fields[0].label, 'Проверенное свидетельство'); assert.equal(s.workflow.selection, 'Manual');
    assert.equal(s.workflow.actions.find(a => a.id === 'approve').label, 'Особое адресное одобрение');
    assert.equal(s.workflow.actions.find(a => a.id === 'comment').label, 'Передать замечание');
    assert.equal(s.workflow.transitions[0].afterSourceInstructions, exit); assert.equal(s.workflow.transitions[0].beforeTargetInstructions, entry);
    assert.equal(s.workflow.transitions[1].requiresApproval, true);
    assert.ok(s.workflow.transitions.every(r => !('label' in r) && !('requiresCompletion' in r)));
    assert.deepEqual(saved.blocks[0].stages.slice(1), original.blocks[0].stages.slice(1));
    await open(count); await edge(count, 'second');
    page.once('dialog', dialog => dialog.dismiss()); await editor.getByRole('button', { name: 'Удалить связь', exact: true }).click();
    assert.equal(await page.locator(`.graph-edge[data-source="${count.sourceId}"]`).count(), 2);
    page.once('dialog', async dialog => { assert.match(dialog.message(), /станет безусловной/); await dialog.accept(); });
    await editor.getByRole('button', { name: 'Удалить связь', exact: true }).click(); await settle();
    await edge(count); assert.equal(await editor.getByLabel('Условие этой связи', { exact: true }).count(), 0);
    assert.equal(await editor.getByLabel('Инструкции фактического входа', { exact: true }).inputValue(), entry);
    await save(count); saved = await read(count); s = saved.blocks[0].stages[0];
    assert.equal(s.workflow.transitions.length, 1); assert.equal(s.workflow.transitions[0].condition, undefined);
    assert.equal(s.workflow.transitions[0].requiresApproval, true);
    assert.equal(s.workflow.actions.filter(a => a.isApproval).length, 1);
    assert.equal(s.workflow.actions.find(a => a.id === 'approve').label, 'Особое адресное одобрение');
    // Physical narrow Chrome window, no artificial viewport or smaller type.
    const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 920 } });
    await editor.getByLabel('Инструкции фактического входа', { exact: true }).scrollIntoViewIfNeeded();
    assert.ok(await editor.evaluate(el => el.scrollWidth <= el.clientWidth + 1));
    for (const label of ['Инструкции выбранного выхода', 'Инструкции фактического входа']) {
      const field = editor.getByLabel(label, { exact: true }); await field.scrollIntoViewIfNeeded();
      assert.ok(await field.evaluate(el => { const r = el.getBoundingClientRect(); return r.width > 250 && r.right <= innerWidth + 1 && getComputedStyle(el).fontSize === '16px'; }));
    }
    await page.screenshot({ path: path.join(output, 'connection-narrow.png') });
    await stage(count); await editor.getByLabel('Общие инструкции после работы', { exact: true }).scrollIntoViewIfNeeded();
    assert.equal(await editor.getByLabel('Общие инструкции после работы', { exact: true }).inputValue(), after);
    await page.screenshot({ path: path.join(output, 'stage-narrow.png') });
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
    // Backend budget400 retains all three stage sections and the local draft.
    await editor.getByLabel('Инструкции этапа', { exact: true }).fill('x'.repeat(30000));
    await save(count, 400); assert.equal(await editor.getByLabel('Инструкции этапа', { exact: true }).inputValue(), 'x'.repeat(30000));
    assert.equal(await editor.getByLabel('Общие инструкции до работы', { exact: true }).inputValue(), before);
    await editor.getByLabel('Инструкции этапа', { exact: true }).fill(main + ' RETRY');
    // Transport503 is injected, not claimed as a backend outage.
    await page.route(`**/api/processes/${count.processId}/source`, async route => {
      if (route.request().method() === 'PUT') await route.fulfill({ status: 503, contentType: 'application/json', body: '{"error":"Fixture unavailable"}' });
      else await route.fallback();
    }, { times: 1 });
    await save(count, 503); assert.equal(await editor.getByLabel('Общие инструкции после работы', { exact: true }).inputValue(), after);
    // Actual revision conflict against a separate source writer.
    saved = await read(count);
    const concurrent = await context.request.put(`${api}/api/processes/${count.processId}/source`, { data: { expectedRevision: saved.definitionRevision,
      sourceText: saved.sourceText.replace(main, main + ' SERVER'), summary: 'Fixture competing source editor' } });
    assert.equal(concurrent.status(), 200);
    await editor.getByLabel('Инструкции этапа', { exact: true }).fill(main + ' LOCAL');
    await save(count, 409); assert.equal(await editor.getByLabel('Инструкции этапа', { exact: true }).inputValue(), main + ' LOCAL');
    for (const f of fixtures.filter(f => f.kind !== 'count')) {
      const old = await read(f); await open(f); await stage(f);
      assert.equal(await editor.getByLabel('Общие инструкции до работы', { exact: true }).count(), 0);
      assert.equal((await read(f)).sourceText, old.sourceText, 'opening old stage must not opt in');
      await editor.getByRole('button', { name: 'Перевести на новые связи', exact: true }).click();
      const apply = editor.getByRole('button', { name: 'Перевести этап в черновике', exact: true });
      assert.equal(await apply.isDisabled(), true);
      if (f.kind === 'legacy') {
        const conditions = editor.locator('app-stage-routing-panel textarea');
        await conditions.nth(0).fill('Доказано завершение исходной работы'); await conditions.nth(1).fill('Есть конкретные замечания для исправления');
        const approvals = editor.locator('app-stage-routing-panel select');
        await approvals.nth(0).selectOption('required'); await approvals.nth(1).selectOption('none');
      }
      await editor.getByRole('checkbox', { name: /Подтверждаю замену прежних правил/ }).check();
      await apply.click(); await settle();
      await editor.getByLabel('Общие инструкции до работы', { exact: true }).fill('Before ' + f.kind);
      await save(f);
      const updated = await read(f); const a = updated.blocks[0].stages[0];
      assert.equal(a.workflow.routing, 'OutgoingCount'); assert.equal(a.beforeInstructions, 'Before ' + f.kind);
      assert.ok(a.workflow.transitions.every(r => !('label' in r) && !('requiresCompletion' in r)));
      assert.deepEqual(a.workflow.fields, old.blocks[0].stages[0].workflow.fields);
      assert.equal(a.workflow.actions.find(action => !action.isApproval).id, 'comment');
      assert.deepEqual(updated.blocks[0].stages.slice(1), old.blocks[0].stages.slice(1));
      if (f.kind !== 'legacy') {
        assert.deepEqual(a.workflow.actions, old.blocks[0].stages[0].workflow.actions, 'addressed custom approvals must survive conversion');
        assert.equal(a.workflow.selection, 'Manual');
        assert.equal(a.workflow.transitions[0].condition, f.kind === 'conditionalSingle' ? undefined : 'OLD_CONDITION');
      }
    }
    const createdIn = fixtures.find(f => f.kind === 'conditionalSingle');
    await page.getByRole('button', { name: 'Добавить этап', exact: true }).click(); await settle();
    await editor.getByLabel('Название этапа', { exact: true }).fill('Новый этап с инструкциями всех фаз');
    await editor.getByLabel('Инструкции этапа', { exact: true }).fill('MAIN_NEW_STAGE');
    await editor.getByLabel('Общие инструкции до работы', { exact: true }).fill('BEFORE_NEW_STAGE');
    await editor.getByLabel('Общие инструкции после работы', { exact: true }).fill('AFTER_NEW_STAGE');
    await page.getByLabel('Масштаб графа', { exact: true }).selectOption({ label: '50%' });
    assert.equal(await editor.getByLabel('Инструкции этапа', { exact: true }).evaluate(el => getComputedStyle(el).fontSize), '16px');
    await page.screenshot({ path: path.join(output, 'stage-wide.png') });
    await save(createdIn);
    const created = (await read(createdIn)).blocks[0].stages.at(-1);
    assert.equal(created.workflow.routing, 'OutgoingCount'); assert.equal(created.workflow.transitions.length, 1);
    assert.equal(created.beforeInstructions, 'BEFORE_NEW_STAGE'); assert.equal(created.afterInstructions, 'AFTER_NEW_STAGE');
    assert.deepEqual(errors, []);
    fs.writeFileSync(path.join(output, 'browser-evidence.json'), JSON.stringify({ fixtures, writes, errors, checks: 'spacious stage/connection; prompts; cardinality; approvals; explicit conversion; actual400/409 and injected503; wide/narrow' }, null, 2));
    console.log('PASS visible Chrome editor: full-width dock, stage before/main/after, route prompts/approval, second-output validation, confirmed return to unconditional single, explicit legacy/Conditions conversions, preserved actions/neighbors, real source400/409 and injected503 draft retention, wide/narrow16px. All writes isolated.');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
