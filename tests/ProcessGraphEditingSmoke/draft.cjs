const assert = require('node:assert/strict');
const path = require('node:path');
const fs = require('node:fs');
const { chromium } = require(process.env.PLAYWRIGHT_MODULE || path.join(require('node:os').homedir(), '.config/opencode/node_modules/playwright'));

(async () => {
  const [api, processId, output, ui = api] = process.argv.slice(2);
  const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  try {
    const context = await browser.newContext({ viewport: null });
    const page = await context.newPage(); page.setDefaultTimeout(30000);
    const errors = [], writes = [];
    page.on('pageerror', error => errors.push(error.message));
    page.on('request', request => { if (request.url().includes('/api/') && !['GET', 'HEAD'].includes(request.method())) writes.push({ method: request.method(), url: request.url() }); });
    if (ui !== api) await page.route('**/api/**', async route => {
      const url = new URL(route.request().url());
      await route.fulfill({ response: await route.fetch({ url: api + url.pathname + url.search }) });
    });
    const get = async suffix => { const response = await context.request.get(`${api}/api/processes/${processId}${suffix || ''}`); assert.equal(response.status(), 200); return response.json(); };
    const initial = await get(), [first, second] = initial.blocks[0].stages;
    const versionsBefore = await get('/versions');
    const editor = page.getByRole('region', { name: 'Редактор элемента графа', exact: true });
    const node = id => page.locator(`.graph-node[data-node-id="${id}"]`);
    const settle = async () => {
      await page.locator('.graph-panel[data-routing-pending="false"]').waitFor();
      await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
    };
    const close = async () => { if (await editor.isVisible()) await editor.getByRole('button', { name: 'Закрыть редактор', exact: true }).click(); await settle(); };
    const fit = async () => { await close(); await page.getByRole('button', { name: 'Вместить', exact: true }).click(); await settle(); };
    const choose = async id => { await fit(); await node(id).click(); await editor.getByLabel('Название этапа', { exact: true }).waitFor(); await settle(); };
    const points = () => page.locator('.graph-node').evaluateAll(nodes => Object.fromEntries(nodes.map(node => [node.dataset.nodeId, { x: +node.dataset.worldX, y: +node.dataset.worldY }])));
    const assertFieldsInside = async () => {
      const bounds = await editor.boundingBox();
      for (const field of await editor.locator('input:visible, textarea:visible, select:visible').all()) {
        const box = await field.boundingBox();
        assert.ok(box.x >= bounds.x && box.y >= bounds.y && box.x + box.width <= bounds.x + bounds.width + 1 && box.y + box.height <= bounds.y + bounds.height + 1, 'inline field fits its card without clipping/overlap');
        assert.equal(await field.evaluate(element => getComputedStyle(element).fontSize), '16px');
      }
    };
    const submit = async (name, suffix, status) => {
      const response = page.waitForResponse(response => response.url().endsWith(suffix) && ['POST', 'PUT'].includes(response.request().method()));
      await page.getByRole('button', { name, exact: true }).click();
      const result = await response; assert.equal(result.status(), status, await result.text()); await settle();
    };
    const savedUnchanged = async () => {
      assert.deepEqual(await get(), initial, 'draft edits/validation never mutate stored process');
      assert.deepEqual(await get('/versions'), versionsBefore, 'draft edits/validation never create journal versions');
    };
    await page.goto(`${ui}/processes`); await page.getByLabel('Текущий процесс', { exact: true }).selectOption(processId); await node(first.id).waitFor(); await settle();
    await fit();
    const originalPoints = await points();
    const viewportBefore = await page.locator('.graph-viewport').boundingBox();
    await node(first.id).click(); await settle();
    assert.equal((await page.locator('.graph-viewport').boundingBox()).width, viewportBefore.width, 'editing never docks a sidebar or narrows the canvas');
    assert.equal(await node(first.id).locator('app-process-graph-inline-editor').count(), 1, 'primary editing happens inside the actual card');
    assert.equal(await page.locator('.canvas-editor:not([hidden])').count(), 0, 'clicking a card opens no popup');
    assert.equal(await page.locator('.graph-inspector').count(), 0);
    assert.equal(await editor.getByRole('button', { name: /Сохранить этап|Сохранить связь|Сохранить изменения/ }).count(), 0, 'no per-element persistence action');
    const firstTitle = 'Подготовка результата непосредственно на полотне';
    await editor.getByLabel('Название этапа', { exact: true }).fill(firstTitle);
    await editor.getByLabel('Инструкции этапа', { exact: true }).fill('Первый этап: подготовьте проверяемый результат. Единый черновик.');
    await assertFieldsInside();
    await page.screenshot({ path: path.join(output, 'draft-inline-card.png') });
    await editor.getByRole('button', { name: 'Модель и размышления', exact: true }).click();
    await editor.getByLabel('Вариант размышлений', { exact: true }).selectOption('high');
    await assertFieldsInside();
    await editor.getByRole('button', { name: 'Подробные настройки этапа', exact: true }).click();
    await page.locator('.canvas-editor:not([hidden])').waitFor({ state: 'visible' });
    assert.equal(await page.locator('.canvas-editor:not([hidden])').count(), 1, 'large instructions/details expand only on explicit request');
    assert.match(await editor.getByLabel('Инструкции этапа', { exact: true }).inputValue(), /Единый черновик/);
    assert.deepEqual(await points(), originalPoints, 'expanding details does not rearrange cards');
    await choose(second.id);
    await editor.getByLabel('Инструкции этапа', { exact: true }).fill('Второй этап: проверьте все требования и объясните результат.');
    await editor.getByRole('button', { name: 'Сделать стартовым', exact: true }).click(); await settle();
    assert.equal(await page.locator('.node-start').getAttribute('data-node-id'), second.id, 'entry changes only in the draft');
    await close(); await page.getByRole('button', { name: 'Параметры процесса', exact: true }).click();
    await editor.getByLabel('Название процесса', { exact: true }).fill('Общий черновик: несколько изменений и одно сохранение');
    await editor.getByLabel('Общий промпт', { exact: true }).fill('Общий контекст изменён вместе с графом.');
    await close(); await page.getByRole('button', { name: 'Добавить этап', exact: true }).click(); await settle();
    const freshId = await page.locator('.graph-node.node-selected').getAttribute('data-node-id');
    assert.ok(freshId && freshId !== first.id && freshId !== second.id);
    await editor.getByLabel('Название этапа', { exact: true }).fill('Очень длинное русское название нового этапа для проверки переноса и доступности редактирования');
    await page.getByRole('button', { name: 'Проверить', exact: true }).click();
    await page.locator('.graph-feedback[role="alert"]').waitFor();
    await page.locator('.graph-feedback summary').click();
    assert.match(await page.locator('.graph-feedback').innerText(), /инструкции/);
    await page.locator('.graph-feedback summary').click();
    assert.equal(await node(freshId).evaluate(element => element.classList.contains('node-invalid')), true);
    assert.deepEqual(writes, [], 'no card, connection, profile or entry autosaves');
    await savedUnchanged();

    // A domain-format error reaches the real read-only endpoint and keeps every edit.
    await editor.getByLabel('Инструкции этапа', { exact: true }).fill('Не допускается служебная метка <!-- todograph:unknown --> внутри текста.');
    const beforeInvalid = await points();
    await submit('Проверить', '/source/validate', 400);
    assert.deepEqual(await points(), beforeInvalid);
    assert.match(await editor.getByLabel('Инструкции этапа', { exact: true }).inputValue(), /todograph:unknown/);
    await savedUnchanged();
    await editor.getByLabel('Инструкции этапа', { exact: true }).fill('Новый этап: зафиксируйте итог после проверки.');

    await fit(); await page.locator('.graph-port').first().click(); await settle();
    await editor.getByLabel('Целевой этап', { exact: true }).selectOption(freshId);
    await editor.getByLabel('Название перехода', { exact: true }).fill('К итоговому этапу'); await settle();
    await fit(); await page.locator('.graph-port').first().click(); await settle();
    await editor.getByLabel('Целевой этап', { exact: true }).selectOption(second.id);
    await editor.getByLabel('Название перехода', { exact: true }).fill('Удаляемая связь черновика'); await settle();
    await fit();
    const removable = page.getByRole('button', { name: 'Редактировать связь: Удаляемая связь черновика', exact: true });
    await removable.locator('text').click(); await settle();
    const beforeDelete = await points();
    const deleteWithConfirmation = async accept => {
      await removable.focus(); const shown = page.waitForEvent('dialog'); const press = page.keyboard.press('Delete');
      const dialog = await shown; assert.equal(dialog.type(), 'confirm');
      await (accept ? dialog.accept() : dialog.dismiss()); await press; await settle();
    };
    await deleteWithConfirmation(false); assert.equal(await removable.count(), 1); assert.deepEqual(await points(), beforeDelete);
    await deleteWithConfirmation(true); assert.equal(await removable.count(), 0); assert.deepEqual(await points(), beforeDelete);
    assert.equal(writes.filter(write => !write.url.endsWith('/source/validate')).length, 0, 'structural changes also stay local');
    await savedUnchanged();
    for (const [id, point] of Object.entries(originalPoints)) assert.deepEqual((await points())[id], point, 'multiple edits preserve existing card positions');

    const completePoints = await points();
    await submit('Проверить', '/source/validate', 204);
    await savedUnchanged(); assert.deepEqual(await points(), completePoints);
    await submit('Сохранить граф', '/source', 200);
    const saved = await get();
    assert.equal(saved.definitionRevision, initial.definitionRevision + 1);
    assert.equal((await get('/versions')).length, versionsBefore.length + 1);
    assert.equal(writes.filter(write => write.method === 'PUT').length, 1, 'one atomic write for the whole graph');
    assert.equal(saved.startStageId, second.id);
    assert.equal(saved.openCodePrompt, 'Общий контекст изменён вместе с графом.');
    assert.equal(saved.blocks[0].stages.length, 3);
    assert.equal(saved.blocks[0].stages[0].title, firstTitle);
    assert.equal(saved.blocks[0].stages[0].openCodeVariantOverride, 'high');
    assert.match(saved.blocks[0].stages[1].instructions, /Второй этап/);
    assert.deepEqual(saved.blocks[0].stages[0].workflow.transitions.map(route => route.label), ['Далее', 'К итоговому этапу']);
    assert.deepEqual(await points(), completePoints);
    await page.screenshot({ path: path.join(output, 'draft-saved-wide.png') });
    await page.reload(); await node(first.id).waitFor(); await settle();
    assert.deepEqual(await points(), completePoints);
    assert.equal(await page.getByRole('button', { name: 'Сохранить граф', exact: true }).isDisabled(), true);

    // Server failure and a real external version advance must preserve the whole draft.
    await choose(first.id);
    const retained = 'Несохранённый текст после ошибки и конфликта; не терять.';
    await editor.getByLabel('Инструкции этапа', { exact: true }).fill(retained);
    const sourceUrl = `**/api/processes/${processId}/source`;
    const fail = route => route.fulfill({ status: 503, contentType: 'application/json', body: '{}' });
    await page.route(sourceUrl, fail); await submit('Сохранить граф', '/source', 503); await page.unroute(sourceUrl, fail);
    assert.equal(await editor.getByLabel('Инструкции этапа', { exact: true }).inputValue(), retained);
    assert.equal((await get()).definitionRevision, saved.definitionRevision);
    const navigationDialog = page.waitForEvent('dialog');
    const navigate = page.getByRole('link', { name: 'Проекты', exact: true }).click();
    await (await navigationDialog).dismiss(); await navigate;
    assert.ok(page.url().endsWith('/processes'), 'cancelled navigation keeps the editor');
    assert.equal(await editor.getByLabel('Инструкции этапа', { exact: true }).inputValue(), retained);
    const external = await context.request.put(`${api}/api/processes/${processId}/source`, { data: {
      expectedRevision: saved.definitionRevision, sourceText: saved.sourceText.replace(`# ${saved.name}`, '# Внешняя версия процесса'), summary: 'External edit for graph conflict check',
    } });
    assert.equal(external.status(), 200);
    await submit('Проверить', '/source/validate', 409);
    await submit('Сохранить граф', '/source', 409);
    assert.equal(await editor.getByLabel('Инструкции этапа', { exact: true }).inputValue(), retained);
    assert.deepEqual(await points(), completePoints);
    assert.equal((await get()).definitionRevision, saved.definitionRevision + 1);

    // Resize the physical Chrome window; keep the default viewport and 16px form text.
    const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 920 } }); await settle();
    const input = editor.getByLabel('Инструкции этапа', { exact: true });
    await assertFieldsInside();
    assert.equal(await input.evaluate(element => getComputedStyle(element).fontSize), '16px');
    await editor.getByRole('button', { name: 'Закрыть редактор', exact: true }).click({ trial: true });
    const panelBox = await editor.boundingBox(), canvasBox = await page.locator('.graph-viewport').boundingBox();
    assert.ok(panelBox.x >= canvasBox.x && panelBox.x + panelBox.width <= canvasBox.x + canvasBox.width + 1);
    assert.ok(panelBox.y >= canvasBox.y && panelBox.y + panelBox.height <= canvasBox.y + canvasBox.height + 1, 'context form stays inside canvas, not over global actions');
    assert.ok(await page.getByRole('button', { name: 'Сохранить граф', exact: true }).isVisible());
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1));
    await page.screenshot({ path: path.join(output, 'draft-narrow.png') });
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } }); await settle();
    const discard = async accept => {
      const shown = page.waitForEvent('dialog'); const click = page.getByRole('button', { name: 'Сбросить', exact: true }).click();
      const dialog = await shown; await (accept ? dialog.accept() : dialog.dismiss()); await click; await settle();
    };
    await discard(false); assert.equal(await input.inputValue(), retained);
    await discard(true); await choose(first.id);
    assert.equal(await input.inputValue(), saved.blocks[0].stages[0].instructions);
    assert.equal((await get()).name, 'Внешняя версия процесса');
    assert.deepEqual(await points(), completePoints);
    assert.deepEqual(errors, []);
    fs.writeFileSync(path.join(output, 'draft-result.json'), JSON.stringify({ revision: saved.definitionRevision, points: completePoints, writes }, null, 2));
    console.log('PASS: visible Chrome + real HTTP/SQLite; direct card editing, inline connection edits, optional expanded details, no sidebar/autosaves; multi-stage/profile/start/structure edits; invalid/read-only validation; one atomic version; reload and exact layout; 503/409 preserve draft; confirmed discard/navigation; physical narrow window and 16px inputs without clipping.');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
