const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const [base, projectId, processId, stageId, output, playwright] = process.argv.slice(2);
const { chromium } = require(playwright);

(async () => {
  const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  try {
    const context = await browser.newContext({ viewport: null });
    const page = await context.newPage(); page.setDefaultTimeout(15000);
    const errors = [], serverErrors = [], layouts = [];
    page.on('pageerror', error => errors.push(error.message));
    page.on('response', response => { if (response.status() >= 500) serverErrors.push(`${response.status()} ${response.url()}`); });
    await page.goto(`${base}/projects/${projectId}/settings#stage-scripts`);
    const card = page.getByRole('region', { name: 'Скрипты этапов', exact: true });
    const save = card.getByRole('button', { name: 'Сохранить скрипты и привязки', exact: true });
    await card.getByText('Скриптов пока нет.', { exact: false }).waitFor();
    assert.equal(await save.isDisabled(), true);
    await card.getByRole('button', { name: 'Добавить скрипт', exact: true }).click();
    const title = 'Подготовить компоненты приложения перед проверкой очень длинного русского сценария';
    await card.getByLabel('Название скрипта', { exact: true }).fill(title);
    await card.getByLabel('Команда PowerShell', { exact: true }).fill("Write-Output 'browser-stage-script'");
    await card.getByLabel('Таймаут, секунд (0 — без ограничения)', { exact: true }).fill('30');
    const target = `${processId}/${stageId}`;
    for (const [index, phase] of ['Before', 'After'].entries()) {
      await card.getByRole('button', { name: 'Привязать скрипт', exact: true }).click();
      // Wait for the newly added row, not the old "last" row before Angular renders.
      const binding = card.locator('.binding').nth(index);
      await binding.getByLabel('Процесс и этап', { exact: true }).selectOption(target);
      await binding.getByLabel('Когда', { exact: true }).selectOption(phase);
    }
    const endpoint = `${base}/api/projects/${projectId}/stage-automation`;
    const saved = page.waitForResponse(response => response.url() === endpoint && response.request().method() === 'PUT');
    await save.click(); assert.equal((await saved).status(), 200);
    const published = await (await page.request.get(endpoint)).json();
    assert.deepEqual(published.definition.bindings.map(binding => [binding.processId, binding.stageId, binding.phase]),
      [[processId, stageId, 'Before'], [processId, stageId, 'After']]);
    await card.getByText('Сохранено.', { exact: false }).waitFor();
    assert.equal(await save.isDisabled(), true);
    await page.reload();
    await card.locator('summary').filter({ hasText: title }).click();
    assert.equal(await card.getByLabel('Команда PowerShell', { exact: true }).inputValue(), "Write-Output 'browser-stage-script'");
    assert.equal(await card.locator('.binding').count(), 2);

    // A second editor changes the revision. Rejected local save must preserve the draft.
    const current = await (await page.request.get(endpoint)).json();
    assert.equal((await page.request.put(endpoint, { data: { expectedRevision: current.revision, definition: current.definition } })).status(), 200);
    await card.getByLabel('Название скрипта', { exact: true }).fill('Несохранённый черновик после конфликта');
    const rejected = page.waitForResponse(response => response.url() === endpoint && response.request().method() === 'PUT');
    await save.click(); assert.equal((await rejected).status(), 409);
    await card.getByRole('alert').waitFor();
    assert.equal(await card.getByLabel('Название скрипта', { exact: true }).inputValue(), 'Несохранённый черновик после конфликта');
    page.once('dialog', dialog => dialog.accept());
    await card.getByRole('button', { name: 'Перечитать сохранённое', exact: true }).click();
    await card.locator('summary').filter({ hasText: title }).waitFor();
    if (!await card.getByLabel('Команда PowerShell', { exact: true }).isVisible()) await card.locator('summary').filter({ hasText: title }).click();

    const cdp = await context.newCDPSession(page); const { windowId } = await cdp.send('Browser.getWindowForTarget');
    async function layout(region, prefix) {
      for (const narrow of [false, true]) {
        await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: narrow ? 'normal' : 'maximized' } });
        if (narrow) await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 600, height: 1000 } });
        await page.waitForFunction(value => value ? innerWidth <= 640 : innerWidth > 640, narrow);
        const result = await region.evaluate(node => ({ width: innerWidth, height: innerHeight, overflow: node.scrollWidth > node.clientWidth + 1,
          outside: node.getBoundingClientRect().left < -1 || node.getBoundingClientRect().right > innerWidth + 1,
          fields: [...node.querySelectorAll('input,textarea,select')].map(element => parseFloat(getComputedStyle(element).fontSize)),
          buttons: [...node.querySelectorAll('button')].map(element => parseFloat(getComputedStyle(element).fontSize)) }));
        assert.equal(result.overflow, false); assert.equal(result.outside, false);
        assert.ok(result.fields.every(size => size === 16)); assert.ok(result.buttons.every(size => size >= 14));
        layouts.push({ prefix, narrow, ...result });
        await page.screenshot({ path: path.join(output, `${prefix}-${narrow ? 'narrow' : 'wide'}.png`), fullPage: true });
      }
      await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
    }
    await layout(card, 'editor');
    const executed = await page.request.post(`${base}/fixture/run/${projectId}`);
    assert.equal(executed.status(), 200); const task = await executed.json(); assert.equal(task.status, 'Completed');
    const history = await (await page.request.get(`${base}/api/projects/${projectId}/tasks/${task.taskId}/stage-automation`)).json();
    assert.equal(history[0].attempts.length, 2);
    assert.ok(history[0].attempts.every(attempt => attempt.state === 'Succeeded' && attempt.output.includes('browser-stage-script')));
    await page.goto(`${base}/projects/${projectId}/tasks/${task.taskId}?panel=progress`);
    const diagnostics = page.getByRole('region', { name: 'Выполнение скриптов этапов', exact: true });
    await diagnostics.getByText('Скрипты этапов · Выполнено 2 из 2', { exact: true }).waitFor();
    await diagnostics.getByText('Результаты и диагностика', { exact: true }).click();
    const firstAttempt = diagnostics.locator('.attempt').first();
    await firstAttempt.locator('summary').click();
    await firstAttempt.getByText('browser-stage-script', { exact: true }).waitFor();
    await layout(diagnostics, 'diagnostics');
    assert.deepEqual(errors, []); assert.deepEqual(serverErrors, []);
    fs.writeFileSync(path.join(output, 'browser-result.json'), JSON.stringify({ status: 'PASS', errors, serverErrors, layouts, taskId: task.taskId }, null, 2));
  } catch (error) {
    const page = browser.contexts()[0]?.pages().at(-1);
    if (page) {
      await page.screenshot({ path: path.join(output, 'browser-failure.png'), fullPage: true });
      fs.writeFileSync(path.join(output, 'browser-failure.txt'), `${error.stack}\nURL: ${page.url()}\n${await page.locator('body').innerText()}`);
    }
    throw error;
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
