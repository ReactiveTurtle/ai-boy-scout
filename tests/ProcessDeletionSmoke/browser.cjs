const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { chromium } = require(process.argv[2]);

(async () => {
  const [baseUrl, evidenceRoot = 'artifacts/process-deletion-browser'] = process.argv.slice(3);
  assert.ok(baseUrl, 'Supply API/UI base URL');
  fs.mkdirSync(evidenceRoot, { recursive: true });
  const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  const context = await browser.newContext({ viewport: null });
  const page = await context.newPage();
  const errors = [];
  page.on('pageerror', error => errors.push(error.message));
  let processId;
  let release = () => {};
  try {
    // This script only deletes the new disposable definition it creates, never a user's process.
    const created = await context.request.post(`${baseUrl}/api/processes`, { data: {
      name: `Проверка удаления: длинное русское название процесса ${Date.now()}`,
      initialStageInstructions: 'Одноразовый шаблон для проверки удаления, без запуска агентов.',
    } });
    assert.equal(created.status(), 201, await created.text());
    const fixture = await created.json();
    processId = fixture.id;
    await page.goto(`${baseUrl}/processes`);
    const picker = page.getByRole('combobox', { name: 'Текущий процесс', exact: true });
    await picker.selectOption(processId);
    await page.getByRole('button', { name: 'Параметры процесса', exact: true }).click();
    const editor = page.getByRole('complementary', { name: 'Редактор графа', exact: true });
    const button = editor.getByRole('button', { name: 'Удалить процесс', exact: true });
    await button.waitFor();
    const name = editor.getByRole('textbox', { name: 'Название процесса', exact: true });
    const draft = fixture.name + ' — несохранённый черновик';
    await name.fill(draft);
    let deletes = 0;
    page.on('request', request => { if (request.method() === 'DELETE' && request.url().endsWith(`/processes/${processId}`)) deletes++; });
    page.once('dialog', async dialog => {
      assert.equal(dialog.type(), 'confirm');
      assert.ok(dialog.message().includes(fixture.name) && dialog.message().includes('история и чаты сохранятся'));
      await dialog.dismiss();
    });
    await button.click();
    assert.equal(deletes, 0, 'Cancel sent DELETE');
    assert.equal(await name.inputValue(), draft, 'Cancel discarded draft');

    const endpoint = `**/api/processes/${processId}`;
    await page.route(endpoint, route => route.request().method() === 'DELETE'
      ? route.fulfill({ status: 503, contentType: 'application/json', body: JSON.stringify({ error: 'Тестовая ошибка удаления. Попробуйте ещё раз.' }) })
      : route.continue());
    page.once('dialog', dialog => dialog.accept());
    await button.click();
    await editor.locator('.process-deletion [role="alert"]').filter({ hasText: 'Не удалось удалить процесс. Попробуйте ещё раз.' }).waitFor();
    assert.equal(await name.inputValue(), draft, 'Failure discarded draft');
    assert.equal(await button.isEnabled(), true, 'Retry unavailable');
    await page.screenshot({ path: path.join(evidenceRoot, 'delete-error.png'), fullPage: true });
    await page.unroute(endpoint);

    let entered;
    const ready = new Promise(resolve => { entered = resolve; });
    const held = new Promise(resolve => { release = resolve; });
    await page.route(endpoint, async route => {
      if (route.request().method() !== 'DELETE') return route.continue();
      entered(); await held; await route.continue();
    });
    page.once('dialog', dialog => dialog.accept());
    await button.click();
    await ready;
    assert.equal(await editor.getByRole('button', { name: 'Удаляем…', exact: true }).isDisabled(), true);
    assert.equal(await picker.isDisabled(), true, 'Process can change while DELETE is pending');
    const changed = page.waitForResponse(response => response.url().endsWith(`/processes/${processId}`) && response.request().method() === 'DELETE');
    release();
    assert.equal((await changed).status(), 204);
    await page.waitForFunction(id => !Array.from(document.querySelectorAll('select[aria-label="Текущий процесс"] option')).some(option => option.value === id), processId);
    assert.equal(deletes, 2, 'Unexpected duplicate request');
    const catalog = await (await context.request.get(`${baseUrl}/api/processes`)).json();
    assert.equal(catalog.some(item => item.id === processId), false);
    const builtIn = catalog.find(item => item.isBuiltInDefault);
    assert.ok(builtIn, 'Built-in default missing');
    await page.reload();
    await picker.selectOption(builtIn.id);
    await page.getByRole('button', { name: 'Параметры процесса', exact: true }).click();
    await button.waitFor();
    assert.equal(await button.isDisabled(), true, 'Default deletion is enabled');
    await editor.getByText('Встроенный процесс по умолчанию нельзя удалить.', { exact: true }).waitFor();
    assert.equal(await picker.locator(`option[value="${processId}"]`).count(), 0, 'Reload restored deleted definition');
    const typography = await editor.locator('.process-deletion').evaluate(element => {
      const button = element.querySelector('button');
      const hint = element.querySelector('small');
      return { button: getComputedStyle(button).fontSize, hint: getComputedStyle(hint).fontSize,
        overflow: element.scrollWidth > element.clientWidth, viewport: { width: innerWidth, height: innerHeight },
        screen: { width: screen.availWidth, height: screen.availHeight },
        clipped: button.scrollWidth > button.clientWidth || hint.scrollWidth > hint.clientWidth };
    });
    assert.ok(parseFloat(typography.button) >= 14 && parseFloat(typography.hint) >= 14);
    assert.equal(typography.overflow, false); assert.equal(typography.clipped, false);
    assert.deepEqual(errors, []);
    await page.screenshot({ path: path.join(evidenceRoot, 'default-protected.png'), fullPage: true });
    fs.writeFileSync(path.join(evidenceRoot, 'browser-result.json'), JSON.stringify({ processId, baseUrl, deletes, typography, errors,
      browser: 'Google Chrome', headless: false, startMaximized: true, viewport: null }, null, 2));
    console.log('PASS: visible maximized Chrome: cancel/no request, failure/draft retention, retry/busy guard, 204/removal/reload, default protection and readable action/hint.');
  } catch (error) {
    await page.screenshot({ path: path.join(evidenceRoot, 'failure.png'), fullPage: true }).catch(() => {});
    fs.writeFileSync(path.join(evidenceRoot, 'failure.txt'), `${error.stack}\n${await page.locator('body').innerText()}\nPage errors: ${JSON.stringify(errors)}`);
    throw error;
  } finally {
    release();
    // Only clean up our disposable fixture if the scenario failed before successful deletion.
    if (processId) await context.request.delete(`${baseUrl}/api/processes/${processId}`).catch(() => {});
    await browser.close();
  }
})().catch(error => { console.error(error); process.exitCode = 1; });
