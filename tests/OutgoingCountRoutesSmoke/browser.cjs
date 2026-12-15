const assert = require('node:assert/strict');
const path = require('node:path');
const { chromium } = require(process.env.PLAYWRIGHT_MODULE || path.join(require('node:os').homedir(), '.config/opencode/node_modules/playwright'));
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');

(async () => {
  const [api, processId, firstId, secondId, output, ui = api] = process.argv.slice(2);
  const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  try {
    const context = await browser.newContext({ viewport: null });
    const page = await context.newPage(); page.setDefaultTimeout(30000);
    const errors = [], writes = [];
    page.on('pageerror', error => errors.push(error.message));
    page.on('request', request => { if (request.url().includes('/api/') && !['GET', 'HEAD'].includes(request.method())) writes.push({ method: request.method(), url: request.url() }); });
    // Installed UI assets may be used, but EVERY API request remains on the isolated fixture.
    if (ui !== api) await page.route('**/api/**', async route => {
      const original = new URL(route.request().url());
      await route.fulfill({ response: await route.fetch({ url: api + original.pathname + original.search }) });
    });
    const read = async () => (await context.request.get(`${api}/api/processes/${processId}`)).json();
    const before = await read();
    await page.goto(`${ui}/processes`);
    await page.getByLabel('Текущий процесс', { exact: true }).selectOption(processId);
    const settle = async () => {
      await page.locator('.graph-panel[data-routing-pending="false"]').waitFor();
      await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
    };
    await page.locator(`.graph-node[data-node-id="${firstId}"]`).waitFor(); await settle();
    await page.getByRole('button', { name: 'Вместить', exact: true }).click(); await settle();
    const single = page.locator(`.graph-edge[data-source="${firstId}"]`);
    const branches = page.locator(`.graph-edge[data-source="${secondId}"]`);
    assert.equal(await single.count(), 1);
    assert.match(await single.getAttribute('class'), /edge-next/);
    assert.equal(await single.locator('.edge-line').evaluate(element => getComputedStyle(element).stroke), 'rgb(39, 134, 76)');
    assert.equal(await branches.count(), 2);
    for (const edge of await branches.all()) {
      assert.match(await edge.getAttribute('class'), /edge-route/);
      assert.doesNotMatch(await edge.getAttribute('class'), /revision/);
    }
    await single.press('Enter'); await settle();
    const editor = page.getByRole('region', { name: 'Редактор элемента графа', exact: true });
    await editor.locator('.route-condition').waitFor();
    assert.equal(await editor.locator('.route-condition').innerText(), 'Безусловный переход');
    for (const name of ['Название перехода', 'Когда переходить', 'Условие этой связи']) assert.equal(await editor.getByLabel(name, { exact: true }).count(), 0);
    assert.equal(await editor.getByRole('button', { name: 'Удалить связь', exact: true }).isDisabled(), true);
    assert.equal(await editor.locator('.route-condition').evaluate(element => getComputedStyle(element).fontSize), '16px');
    await branches.first().press('Enter'); await settle();
    const expectedCondition = before.blocks[0].stages[1].workflow.transitions[0].condition;
    assert.equal(await editor.getByLabel('Условие этой связи', { exact: true }).inputValue(), expectedCondition);
    assert.equal(await editor.getByRole('button', { name: 'Удалить связь', exact: true }).isEnabled(), true);
    assert.equal(await branches.count(), 2, 'opening the editable connection must not mutate the graph');
    assert.deepEqual(writes, []);
    await page.screenshot({ path: path.join(output, 'count-based-wide.png') });
    const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 920 } });
    await editor.scrollIntoViewIfNeeded();
    assert.ok(await editor.evaluate(element => element.scrollWidth <= element.clientWidth + 1), 'narrow editor must wrap');
    assert.equal(await editor.locator('.route-condition').evaluate(element => getComputedStyle(element).fontSize), '16px');
    assert.ok(await editor.locator('.route-condition').evaluate(element => {
      const rect = element.getBoundingClientRect();
      return rect.width > 200 && element.scrollWidth <= element.clientWidth + 1;
    }), 'Russian condition stays readable without horizontal overflow');
    await page.screenshot({ path: path.join(output, 'count-based-narrow.png') });
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
    await page.locator(`.graph-node[data-node-id="${firstId}"]`).press('Enter'); await settle();
    const instructions = editor.getByLabel('Инструкции этапа', { exact: true });
    await instructions.fill('Выполнить работу первого этапа. Проверка сохранения без изменения формата связей.');
    assert.equal(await instructions.evaluate(element => getComputedStyle(element).fontSize), '16px');
    const save = page.waitForResponse(response => response.url().endsWith(`/api/processes/${processId}/source`) && response.request().method() === 'PUT');
    await page.getByRole('button', { name: 'Сохранить граф', exact: true }).click();
    assert.equal((await save).status(), 200); await settle();
    const after = await read();
    assert.equal(after.definitionRevision, before.definitionRevision + 1);
    assert.deepEqual(after.blocks[0].stages[0].workflow, before.blocks[0].stages[0].workflow);
    assert.deepEqual(after.blocks[0].stages[1].workflow, before.blocks[0].stages[1].workflow);
    assert.equal(after.blocks[0].stages[0].workflow.transitions[0].condition, undefined);
    assert.equal(after.blocks[0].stages[0].workflow.transitions[0].label, undefined);
    assert.equal(writes.filter(write => write.method === 'PUT').length, 1);
    await page.reload(); await page.getByLabel('Текущий процесс', { exact: true }).selectOption(processId); await settle();
    assert.match(await page.locator(`.graph-edge[data-source="${firstId}"]`).getAttribute('class'), /edge-next/);
    assert.deepEqual(errors, []);
    console.log('PASS visible maximized Chrome + physical narrow window: green single route, editable branch conditions, readable 16px/no legacy controls, graph-save preserves unnamed format and neighbor; all writes isolated.');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
