const assert = require('node:assert/strict');
const path = require('node:path');
const fs = require('node:fs');
const { chromium } = require(process.env.PLAYWRIGHT_MODULE || path.join(require('node:os').homedir(), '.config/opencode/node_modules/playwright'));
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
(async () => {
  const [api, processId, first, next, rework, output, ui = api] = process.argv.slice(2);
  const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  let page;
  try {
    const context = await browser.newContext({ viewport: null }); page = await context.newPage(); page.setDefaultTimeout(30000);
    const writes = [], errors = [];
    page.on('pageerror', error => errors.push(error.message));
    page.on('request', request => { if (request.url().includes('/api/') && !['GET', 'HEAD'].includes(request.method())) writes.push({ method: request.method(), url: request.url(), body: request.postDataJSON() }); });
    if (ui !== api) await page.route('**/api/**', async route => { const url = new URL(route.request().url()); await route.fulfill({ response: await route.fetch({ url: api + url.pathname + url.search }) }); });
    const get = async suffix => { const response = await context.request.get(`${api}/api/processes/${processId}${suffix || ''}`); assert.equal(response.status(), 200); return response.json(); };
    const initial = await get(), versions = await get('/versions');
    const editor = () => page.getByRole('region', { name: 'Редактор элемента графа', exact: true });
    const panel = () => editor().getByRole('region', { name: 'Условия исходящих связей', exact: true });
    const node = id => page.locator(`.graph-node[data-node-id="${id}"]`);
    const settle = async () => { await page.locator('.graph-panel[data-routing-pending="false"]').waitFor(); await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)))); };
    const points = () => page.locator('.graph-node').evaluateAll(nodes => Object.fromEntries(nodes.map(node => [node.dataset.nodeId, [node.dataset.worldX, node.dataset.worldY]])));
    const close = async () => { if (await editor().isVisible()) await editor().getByRole('button', { name: 'Закрыть редактор', exact: true }).click(); await settle(); };
    const choose = async id => { await close(); await page.getByRole('button', { name: 'Вместить', exact: true }).click(); await settle(); await node(id).click(); await settle(); };
    const routesPanel = async () => { await choose(first); await panel().waitFor(); };
    const unchanged = async () => { assert.deepEqual(await get(), initial); assert.deepEqual(await get('/versions'), versions); };
    const approval = label => panel().getByLabel(`Одобрение связи «${label}»`, { exact: true });
    const condition = label => panel().getByLabel(`Условие связи к «${({ 'Передать результат': 'Передача результата', 'Продолжить работу': 'Незавершённая работа' })[label] || label}»`, { exact: true });
    await page.goto(`${ui}/processes`); await page.getByLabel('Текущий процесс', { exact: true }).selectOption(processId); await node(first).waitFor(); await settle();
    const originalPoints = await points();
    await routesPanel();
    assert.equal(await editor().locator('app-stage-routing-panel').count(), 1, 'conversion happens in the spacious dock outside the Stage card');
    assert.equal(await page.locator('.canvas-editor:not([hidden])').count(), 0, 'no required popup/sidebar');
    await panel().getByRole('button', { name: 'Перевести на новые связи', exact: true }).click();
    await condition('Передать результат').waitFor();
    assert.equal(await condition('Передать результат').inputValue(), '', 'old shared criterion is never inferred as a route condition');
    for (const label of ['Передать результат', 'Продолжить работу', 'Завершить процесс']) assert.equal(await approval(label).inputValue(), '', 'each approval choice is explicit');
    await condition('Передать результат').fill('Первое несохранённое условие');
    await page.getByRole('button', { name: 'Сохранить граф', exact: true }).click();
    await page.locator('.graph-feedback[role="alert"]').waitFor(); assert.equal(writes.length, 0, 'unfinished conversion cannot save old or partial new definition');
    await choose(next); await routesPanel();
    assert.equal(await condition('Передать результат').inputValue(), 'Первое несохранённое условие', 'navigation between elements preserves pending conversion');
    await panel().getByRole('button', { name: 'Отменить перевод', exact: true }).click(); await unchanged();
    await panel().getByRole('button', { name: 'Перевести на новые связи', exact: true }).click();
    const conditions = {
      release: 'Результат подготовлен и проверен по согласованным требованиям. Нужен переход к передаче результата.',
      rework: 'Остаётся конкретная незавершённая работа в пределах согласованного объёма.',
      finish: 'Работа завершена; пользователь принимает окончание процесса вместо дальнейшей передачи.',
    };
    await condition('Передать результат').fill(conditions.release); await approval('Передать результат').selectOption('required');
    await condition('Продолжить работу').fill(conditions.rework); await approval('Продолжить работу').selectOption('none');
    await condition('Завершить процесс').fill(conditions.finish); await approval('Завершить процесс').selectOption('required');
    const apply = panel().getByRole('button', { name: 'Перевести этап в черновике', exact: true });
    assert.equal(await apply.isDisabled(), true, 'legacy common approvals cannot be silently replaced');
    await panel().getByRole('checkbox', { name: /Подтверждаю замену прежних правил/ }).check();
    await page.screenshot({ path: path.join(output, 'canvas-conversion-wide.png') });
    await apply.click(); await panel().getByRole('button', { name: 'Добавить связь', exact: true }).waitFor(); await unchanged();
    assert.deepEqual(await points(), originalPoints, 'local conversion does not rearrange cards');
    await panel().getByRole('button', { name: /Результат подготовлен/, exact: false }).click(); await settle();
    const routeCondition = () => editor().getByLabel('Условие этой связи', { exact: true });
    await routeCondition().waitFor(); assert.equal(await routeCondition().inputValue(), conditions.release);
    assert.equal(await editor().getByLabel('Когда переходить', { exact: true }).count(), 0, 'new editor has no polarity control');
    const updatedCondition = 'Очень длинное русское условие отдельной связи: ' + 'результат проверен, ограничения сохранены, доказательства доступны; '.repeat(12);
    await routeCondition().fill(updatedCondition);
    assert.equal(await editor().getByLabel('Название перехода', { exact: true }).count(), 0);
    await editor().getByRole('checkbox', { name: 'Требуется одобрение этой связи', exact: true }).uncheck();
    await editor().getByRole('checkbox', { name: 'Требуется одобрение этой связи', exact: true }).check();
    await editor().getByLabel('Целевой этап', { exact: true }).selectOption(next);
    await routesPanel(); await panel().getByRole('button', { name: 'Добавить связь', exact: true }).click(); await settle();
    await routeCondition().waitFor(); assert.equal(await routeCondition().inputValue(), '');
    await page.getByRole('button', { name: 'Проверить', exact: true }).click();
    await page.locator('.graph-feedback[role="alert"]').waitFor(); assert.equal(writes.length, 0, 'empty new condition blocks validation before any API call');
    await routeCondition().fill('Промежуточная связь будет удалена явно.');
    const remove = async accept => { const shown = page.waitForEvent('dialog'); const click = editor().getByRole('button', { name: 'Удалить связь', exact: true }).click(); const dialog = await shown; assert.equal(dialog.type(), 'confirm'); await (accept ? dialog.accept() : dialog.dismiss()); await click; await settle(); };
    await remove(false); assert.equal(await routeCondition().inputValue(), 'Промежуточная связь будет удалена явно.'); await remove(true);
    assert.deepEqual(await points(), originalPoints, 'confirmed deletion does not move or hide cards');
    await close(); await page.getByRole('button', { name: 'Проверить', exact: true }).click();
    await page.locator('.graph-feedback').getByText(/Граф проверен/).first().waitFor(); await unchanged();
    let failures = 0;
    await page.route(`**/api/processes/${processId}/source`, async route => {
      if (route.request().method() !== 'PUT') return route.fallback();
      failures++; if (failures <= 2) return route.fulfill({ status: failures === 1 ? 503 : 409, contentType: 'application/json', body: JSON.stringify({ error: failures === 1 ? 'Fixture temporary unavailable' : 'Fixture revision conflict' }) });
      await route.fallback();
    });
    for (const status of [503, 409]) {
      const sent = page.waitForResponse(response => response.url().endsWith(`/processes/${processId}/source`) && response.request().method() === 'PUT');
      await page.getByRole('button', { name: 'Сохранить граф', exact: true }).click(); assert.equal((await sent).status(), status); await settle();
      await unchanged();
      await routesPanel(); await panel().getByRole('button', { name: /Очень длинное русское условие/, exact: false }).click(); await settle();
      assert.equal(await routeCondition().inputValue(), updatedCondition, '503/409 retain exact local condition and approvals');
      await close();
    }
    const savedResponse = page.waitForResponse(response => response.url().endsWith(`/processes/${processId}/source`) && response.request().method() === 'PUT');
    await page.getByRole('button', { name: 'Сохранить граф', exact: true }).click(); assert.equal((await savedResponse).status(), 200); await settle();
    const saved = await get(), workflow = saved.blocks[0].stages[0].workflow;
    assert.equal(saved.definitionRevision, initial.definitionRevision + 1);
    assert.equal((await get('/versions')).length, versions.length + 1, 'one atomic definition version after successful save');
    assert.equal(workflow.routing, 'OutgoingCount'); assert.ok(!('requiresApproval' in workflow));
    assert.ok(workflow.transitions.every(route => !('requiresCompletion' in route)));
    assert.ok(workflow.transitions.every(route => !('label' in route)));
    assert.deepEqual(workflow.transitions.map(route => route.id), ['release', 'rework', 'finish']);
    assert.equal(workflow.transitions[0].condition, updatedCondition); assert.equal(workflow.transitions[1].condition, conditions.rework); assert.equal(workflow.transitions[2].condition, conditions.finish);
    assert.deepEqual(workflow.transitions.map(route => route.requiresApproval), [true, false, true]);
    assert.deepEqual(workflow.fields, initial.blocks[0].stages[0].workflow.fields);
    assert.deepEqual(workflow.actions.find(action => action.id === 'clarify'), initial.blocks[0].stages[0].workflow.actions.find(action => action.id === 'clarify'));
    assert.ok(!workflow.actions.some(action => action.id === 'old-approve'));
    assert.deepEqual(workflow.actions.filter(action => action.isApproval).map(action => action.approvalTransitionId).sort(), ['finish', 'release']);
    assert.equal(saved.blocks[0].stages[0].completionCriteria, initial.blocks[0].stages[0].completionCriteria, 'editing an edge never overwrites the Stage work context');
    assert.deepEqual(saved.blocks[0].stages.slice(1), initial.blocks[0].stages.slice(1), 'neighbor stages retain their prior format/content');
    await page.reload(); await page.getByLabel('Текущий процесс', { exact: true }).selectOption(processId);
    await node(first).waitFor(); await settle(); assert.deepEqual(await points(), originalPoints);
    await routesPanel(); await panel().getByRole('button', { name: /Очень длинное русское условие/, exact: false }).click(); await settle();
    assert.equal(await routeCondition().inputValue(), updatedCondition);
    await page.screenshot({ path: path.join(output, 'canvas-condition-wide.png') });
    const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } }); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 920 } }); await settle();
    await routeCondition().scrollIntoViewIfNeeded();
    const accessible = async field => {
      await field.scrollIntoViewIfNeeded();
      assert.equal(await field.evaluate(element => getComputedStyle(element).fontSize), '16px');
      assert.ok(await field.evaluate(element => { const box = element.getBoundingClientRect(); const hit = document.elementFromPoint(box.x + box.width / 2, box.y + box.height / 2); return hit === element || element.contains(hit); }), 'field must not be covered by legend or another card');
    };
    for (const field of await editor().locator('input, textarea, select').all()) await accessible(field);
    await routeCondition().scrollIntoViewIfNeeded();
    assert.ok(await editor().evaluate(element => element.scrollWidth <= element.clientWidth + 1));
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1));
    await page.screenshot({ path: path.join(output, 'canvas-condition-narrow.png') });
    await choose(next); await settle();
    await panel().getByRole('button', { name: 'Перевести на новые связи', exact: true }).click();
    await panel().locator('select').first().waitFor();
    assert.equal(await panel().locator('textarea').count(), 0, 'single output converts without inventing a condition');
    for (const field of await panel().locator('textarea, select').all()) await accessible(field);
    await page.screenshot({ path: path.join(output, 'canvas-conversion-narrow.png') });
    await panel().getByRole('button', { name: 'Отменить перевод', exact: true }).click();
    const constraints = JSON.parse(fs.readFileSync(path.join(output, 'canvas-conversion-constraints.json'), 'utf8'));
    for (const fixture of constraints) {
      const beforeResponse = await context.request.get(`${api}/api/processes/${fixture.processId}`), beforeConstraint = await beforeResponse.json();
      await close(); await page.getByLabel('Текущий процесс', { exact: true }).selectOption(fixture.processId); await node(fixture.stageId).waitFor(); await settle();
      await choose(fixture.stageId); await settle();
      await panel().getByText(new RegExp(fixture.reason)).waitFor();
      assert.equal(await panel().getByRole('button', { name: 'Перевести на новые связи', exact: true }).isDisabled(), true);
      assert.equal(await panel().locator('textarea').count(), 0, 'unsupported legacy semantics are not silently converted');
      assert.deepEqual(await (await context.request.get(`${api}/api/processes/${fixture.processId}`)).json(), beforeConstraint);
    }
    assert.deepEqual(errors, []);
    assert.equal(writes.filter(write => write.method === 'PUT').length, 3, 'only two deliberate failed attempts and one atomic save');
    assert.ok(writes.every(write => write.url.endsWith('/source') || write.url.endsWith('/source/validate')), 'no per-element API writes');
    fs.writeFileSync(path.join(output, 'canvas-editor-result.json'), JSON.stringify({ writes, revision: saved.definitionRevision, oldRevision: initial.definitionRevision, positionsUnchanged: true }, null, 2));
    console.log('PASS: visible Chrome + HTTP/SQLite, explicit all-exit count-based conversion below graph, no inferred conditions/approvals, pending/cancel/navigation guards; condition/approval edits without names, confirmed deletion/layout preserved, read-only validation, 503/409 retain draft, one atomic save/reload; long Russian16px wide/narrow fields.');
  } catch (error) {
    if (page) { await page.screenshot({ path: path.join(output, 'canvas-failure.png') }); fs.writeFileSync(path.join(output, 'canvas-failure.html'), await page.content()); }
    throw error;
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
