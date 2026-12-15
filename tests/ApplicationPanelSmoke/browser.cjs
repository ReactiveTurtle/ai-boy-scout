const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const [base, projectId, taskId, output, playwright] = process.argv.slice(2);
const { chromium } = require(playwright);
(async () => {
  const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  let page;
  try {
    const context = await browser.newContext({ viewport: null }); page = await context.newPage(); page.setDefaultTimeout(20000);
    const errors = [], serverErrors = [], layouts = [];
    page.on('pageerror', error => errors.push(error.message)); page.on('response', response => { if (response.status() >= 500) serverErrors.push(`${response.status()} ${response.url()}`); });
    const panelUrl = `${base}/api/projects/${projectId}/application-panel`;
    const applicationUrl = `${base}/api/projects/${projectId}/tasks/${taskId}/application`;
    async function readyStatus() {
      const deadline = Date.now() + 20000;
      while (Date.now() < deadline) {
        const status = await (await page.request.get(applicationUrl)).json();
        if (status.services.length && status.services.every(service => service.state === 'Running')) return status;
        if (status.services.some(service => service.state === 'Failed')) throw new Error(JSON.stringify(status));
        await new Promise(resolve => setTimeout(resolve, 100));
      }
      throw new Error('Real managed runtime did not reach its process/TCP state');
    }
    await page.goto(`${base}/projects/${projectId}/settings#application-panel`);
    const editor = page.getByRole('region', { name: 'Панель приложения', exact: true });
    await editor.getByText('Сценариев пока нет', { exact: false }).waitFor();
    const save = editor.getByRole('button', { name: 'Сохранить панель', exact: true });
    const webTitle = 'Запустить API и Web для проверки приложения с очень длинным русским названием';
    await editor.getByRole('button', { name: 'Добавить сценарий', exact: true }).click();
    let form = editor.locator('.preset-editor').nth(0);
    await form.getByLabel('Название сценария', { exact: true }).fill(webTitle);
    await form.getByRole('checkbox', { name: /^Web/ }).check();
    await editor.getByText('дополнительно выберите: Api.', { exact: false }).waitFor();
    assert.equal(await save.isDisabled(), true); assert.equal(await form.getByRole('checkbox', { name: 'Api', exact: true }).isChecked(), false);
    await form.getByRole('checkbox', { name: 'Api', exact: true }).check();
    await editor.getByRole('button', { name: 'Добавить сценарий', exact: true }).click();
    form = editor.locator('.preset-editor').nth(1);
    await form.getByLabel('Название сценария', { exact: true }).fill('Только API');
    await form.getByRole('checkbox', { name: 'Api', exact: true }).check();
    const response = page.waitForResponse(response => response.url() === panelUrl && response.request().method() === 'PUT');
    await save.click(); assert.equal((await response).status(), 200);
    let panel = await (await page.request.get(panelUrl)).json(); assert.equal(panel.revision, 1);
    assert.deepEqual(panel.definition.launches.map(preset => preset.components), [['Api', 'Web'], ['Api']]);
    await page.reload(); await editor.locator('summary').filter({ hasText: webTitle }).click();
    form = editor.locator('.preset-editor').nth(0); assert.equal(await form.getByRole('checkbox', { name: /^Web/ }).isChecked(), true);
    assert.equal((await page.request.put(panelUrl, { data: { expectedRevision: panel.revision, expectedProfileVersion: panel.profileVersion, definition: panel.definition } })).status(), 200);
    await form.getByLabel('Название сценария', { exact: true }).fill('Несохранённый черновик после конфликта');
    const rejected = page.waitForResponse(response => response.url() === panelUrl && response.request().method() === 'PUT');
    await save.click(); assert.equal((await rejected).status(), 409);
    assert.equal(await form.getByLabel('Название сценария', { exact: true }).inputValue(), 'Несохранённый черновик после конфликта');
    page.once('dialog', dialog => dialog.accept());
    const reloaded = page.waitForResponse(response => response.url() === panelUrl && response.request().method() === 'GET');
    await editor.getByRole('button', { name: 'Перечитать панель', exact: true }).click(); await reloaded;
    await editor.getByText('Версия 2', { exact: false }).waitFor();
    const titleInput = editor.locator('.preset-editor').first().getByLabel('Название сценария', { exact: true });
    if (!await titleInput.isVisible()) await editor.locator('summary').filter({ hasText: webTitle }).click();
    await titleInput.waitFor();
    const cdp = await context.newCDPSession(page); const { windowId } = await cdp.send('Browser.getWindowForTarget');
    async function layout(region, prefix) {
      for (const narrow of [false, true]) {
        await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
        if (!narrow) await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
        if (narrow) await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 600, height: 1000 } });
        await page.waitForFunction(value => value ? innerWidth <= 640 : innerWidth > 640, narrow);
        const sizes = await region.evaluate(node => ({ width: innerWidth, overflow: node.scrollWidth > node.clientWidth + 1,
          outside: node.getBoundingClientRect().left < -1 || node.getBoundingClientRect().right > innerWidth + 1,
          fields: [...node.querySelectorAll('input[type=text],textarea,select')].map(element => parseFloat(getComputedStyle(element).fontSize)),
          controls: [...node.querySelectorAll('button')].map(element => parseFloat(getComputedStyle(element).fontSize)) }));
        assert.equal(sizes.overflow, false); assert.equal(sizes.outside, false); assert.ok(sizes.fields.every(size => size === 16)); assert.ok(sizes.controls.every(size => size >= 14));
        if (prefix === 'panel-editor') assert.ok(sizes.fields.length > 0, 'Layout check must include the open editor field');
        layouts.push({ prefix, narrow, ...sizes }); await page.screenshot({ path: path.join(output, `${prefix}-${narrow ? 'narrow' : 'wide'}.png`), fullPage: true });
      }
      await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
      await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
    }
    await layout(editor, 'panel-editor');
    await page.goto(`${base}/projects/${projectId}/tasks/${taskId}?panel=progress`);
    await page.getByRole('tab', { name: 'Приложение', exact: true }).click();
    const card = page.getByRole('region', { name: 'Приложение задачи', exact: true });
    const api = card.getByRole('button', { name: 'Только API', exact: true });
    await api.and(page.locator(':enabled')).waitFor();
    assert.equal(await card.getByRole('group', { name: 'Компоненты для запуска' }).isVisible(), false, 'Manual details start collapsed when named presets exist');
    const started = page.waitForResponse(response => response.url() === applicationUrl + '/launch-preset' && response.request().method() === 'POST');
    await api.click(); assert.equal((await started).status(), 200);
    await card.getByText('Текущий сценарий: Только API', { exact: false }).waitFor();
    let status = await readyStatus(); assert.deepEqual(status.selectedComponents, ['Api']);
    const actual = await (await page.request.get(`http://127.0.0.1:${status.services[0].ports[0].port}`)).json();
    assert.equal(actual.directory, status.worktreePath); assert.equal(actual.components, '["Api"]'); assert.equal(actual.taskId, taskId);
    await card.getByText('Выбрать другой состав вручную', { exact: true }).click();
    assert.equal(await card.getByRole('button', { name: 'Запустить приложение', exact: true }).isDisabled(), true);
    await layout(card, 'panel-task');
    panel = await (await page.request.get(panelUrl)).json();
    panel.definition.launches[1].title = 'Изменённое название только для будущего запуска';
    assert.equal((await page.request.put(panelUrl, { data: { expectedRevision: panel.revision, expectedProfileVersion: panel.profileVersion, definition: panel.definition } })).status(), 200);
    await card.getByRole('button', { name: 'Обновить статус', exact: true }).click();
    await card.getByRole('button', { name: panel.definition.launches[1].title, exact: true }).waitFor();
    await card.getByText('Текущий сценарий: Только API · версия панели 2', { exact: true }).waitFor();
    const stop = card.getByRole('button', { name: 'Остановить приложение', exact: true }); await stop.click();
    const web = card.getByRole('button', { name: webTitle, exact: true }); await web.and(page.locator(':enabled')).waitFor();
    const fullStart = page.waitForResponse(response => response.url() === applicationUrl + '/launch-preset' && response.request().method() === 'POST');
    await web.click(); assert.equal((await fullStart).status(), 200);
    status = await (await page.request.get(applicationUrl)).json(); assert.deepEqual(status.selectedComponents, ['Api', 'Web']);
    await stop.and(page.locator(':enabled')).waitFor(); await stop.click();
    assert.deepEqual(errors, []); assert.deepEqual(serverErrors, []);
    fs.writeFileSync(path.join(output, 'browser-result.json'), JSON.stringify({ status: 'PASS', errors, serverErrors, layouts, realLaunch: true }, null, 2));
  } catch (error) {
    if (page) { await page.screenshot({ path: path.join(output, 'browser-failure.png'), fullPage: true }); fs.writeFileSync(path.join(output, 'browser-failure.txt'), `${error.stack}\nURL: ${page.url()}\n${await page.locator('body').innerText()}`); }
    throw error;
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
