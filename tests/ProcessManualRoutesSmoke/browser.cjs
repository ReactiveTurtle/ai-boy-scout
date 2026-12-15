const assert = require('node:assert/strict');
const path = require('node:path');
const fs = require('node:fs');
const { chromium } = require(process.env.PLAYWRIGHT_MODULE || path.join(require('node:os').homedir(), '.config/opencode/node_modules/playwright'));
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
(async () => {
  const [api, projectId, taskId, processId, stageId, output, ui] = process.argv.slice(2);
  const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  let page;
  try {
    const context = await browser.newContext({ viewport: null }); page = await context.newPage(); page.setDefaultTimeout(30000);
    const errors = [], writes = [];
    page.on('pageerror', error => errors.push(error.message));
    page.on('request', request => { if (request.url().includes('/api/') && !['GET', 'HEAD'].includes(request.method())) writes.push({ method: request.method(), url: request.url(), body: request.postDataJSON() }); });
    if (ui !== api) await page.route('**/api/**', async route => {
      const request = route.request(), url = new URL(request.url());
      await route.fulfill({ response: await route.fetch({ url: api + url.pathname + url.search, headers: { ...request.headers(), origin: api } }) });
    });
    const get = async route => { const response = await context.request.get(api + route); assert.equal(response.status(), 200); return response.json(); };
    const processPath = `/api/processes/${processId}`, taskPath = `/api/projects/${projectId}/tasks/${taskId}/process-run`;
    const initial = await get(processPath), oldRun = await get(taskPath);
    const settle = async () => { await page.locator('.graph-panel[data-routing-pending="false"]').waitFor(); await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)))); };
    await page.goto(ui + '/processes'); await page.getByLabel('Текущий процесс', { exact: true }).selectOption(processId);
    await page.locator(`.graph-node[data-node-id="${stageId}"]`).waitFor(); await settle();
    await page.getByRole('button', { name: 'Вместить', exact: true }).click(); await settle();
    await page.locator(`.graph-node[data-node-id="${stageId}"]`).press('Enter'); await settle();
    const editor = page.getByRole('region', { name: 'Редактор элемента графа', exact: true });
    if (initial.blocks[0].stages[0].workflow.routing !== 'OutgoingCount') {
      await editor.getByRole('button', { name: 'Перевести на новые связи', exact: true }).click();
      await editor.getByRole('checkbox', { name: /Подтверждаю замену прежних правил/ }).check();
      await editor.getByRole('button', { name: 'Перевести этап в черновике', exact: true }).click(); await settle();
    }
    const select = editor.getByLabel('Следующую связь выбирает', { exact: true });
    assert.equal(await select.inputValue(), ''); await select.selectOption('Manual');
    assert.equal(await select.inputValue(), 'Manual'); assert.equal(await select.evaluate(element => getComputedStyle(element).fontSize), '16px');
    assert.deepEqual(await get(processPath), initial, 'mode is only a graph draft until whole save');
    await page.screenshot({ path: path.join(output, 'manual-mode-on-card.png') });
    const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 920 } }); await settle();
    await select.scrollIntoViewIfNeeded();
    assert.equal(await select.evaluate(element => getComputedStyle(element).fontSize), '16px');
    assert.ok(await select.evaluate(element => { const box = element.getBoundingClientRect(); const hit = document.elementFromPoint(box.x + box.width / 2, box.y + box.height / 2); return hit === element || element.contains(hit); }));
    await page.screenshot({ path: path.join(output, 'manual-mode-narrow.png') });
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } }); await settle();
    const saved = page.waitForResponse(response => response.url().endsWith(`/processes/${processId}/source`) && response.request().method() === 'PUT');
    await page.getByRole('button', { name: 'Сохранить граф', exact: true }).click(); assert.equal((await saved).status(), 200);
    const definition = await get(processPath); assert.equal(definition.definitionRevision, initial.definitionRevision + 1);
    assert.equal(definition.blocks[0].stages[0].workflow.selection, 'Manual');
    assert.equal(definition.blocks[0].stages[0].workflow.routing, 'OutgoingCount');
    assert.deepEqual((await get(taskPath)).currentStageWorkflow, oldRun.currentStageWorkflow, 'existing run snapshot not reinterpreted');
    await page.reload(); await page.getByLabel('Текущий процесс', { exact: true }).selectOption(processId); await page.locator(`.graph-node[data-node-id="${stageId}"]`).waitFor();
    await page.goto(`${ui}/projects/${projectId}/tasks/${taskId}?panel=progress`);
    const choice = page.getByRole('region', { name: 'Выбор следующей связи', exact: true }); await choice.waitFor();
    assert.equal(await page.getByLabel('Ваш ответ', { exact: true }).count(), 0, 'completed result is not an ordinary resume/question');
    await choice.getByText('Результат этапа', { exact: true }).click();
    await choice.getByRole('heading', { name: 'Готовый результат', exact: true }).waitFor();
    await page.screenshot({ path: path.join(output, 'manual-choice-wide.png') });
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 920 } });
    const approve = choice.getByRole('button', { name: 'Одобрить эту связь и текущие документы', exact: true });
    await approve.scrollIntoViewIfNeeded();
    assert.equal(await choice.locator('article p').nth(1).evaluate(element => getComputedStyle(element).fontSize), '16px', 'route condition uses body text; the short destination caption is auxiliary');
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1), 'narrow page must wrap labels without shrinking text');
    assert.ok(await approve.evaluate(element => { const box = element.getBoundingClientRect(); const hit = document.elementFromPoint(box.x + box.width / 2, box.y + box.height / 2); return hit === element || element.contains(hit); }));
    await page.screenshot({ path: path.join(output, 'manual-choice-narrow.png') });
    const selected = page.waitForResponse(response => response.url().endsWith('/route-choice') && response.request().method() === 'POST');
    await approve.click(); assert.equal((await selected).status(), 200); await choice.waitFor({ state: 'detached' });
    const completed = await get(taskPath); assert.equal(completed.status, 'Completed');
    assert.equal(completed.taskLog.filter(log => log.kind === 'ManualRouteSelected').length, 1);
    assert.equal(writes.filter(write => write.url.endsWith('/route-choice')).length, 1);
    assert.equal(writes.filter(write => write.method === 'PUT').length, 1);
    assert.deepEqual(errors, []);
    fs.writeFileSync(path.join(output, 'browser-result.json'), JSON.stringify({ writes, revision: definition.definitionRevision, status: completed.status }, null, 2));
    console.log('PASS visible Chrome: manual mode in spacious Stage dock after explicit count-based opt-in, one graph save/current snapshot preserved; completed work and route conditions/approval visible; exact addressed choice completes without resume form; wide/narrow16px, wrapping/hit-tests.');
  } catch (error) {
    if (page) { await page.screenshot({ path: path.join(output, 'failure.png') }); fs.writeFileSync(path.join(output, 'failure.html'), await page.content()); }
    throw error;
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
