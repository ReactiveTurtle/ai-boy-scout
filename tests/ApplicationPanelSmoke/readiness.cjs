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
    const errors = [], serverErrors = [], layouts = [], reports = [], reads = [];
    const panelUrl = `${base}/api/projects/${projectId}/application-panel`;
    const applicationUrl = `${base}/api/projects/${projectId}/tasks/${taskId}/application`;
    page.on('pageerror', error => errors.push(error.message));
    page.on('response', response => {
      if (response.status() >= 500) serverErrors.push(`${response.status()} ${response.url()}`);
      if (response.url() === applicationUrl + '/check-readiness' && response.ok()) reads.push(response.json().then(report => reports.push(report)));
    });
    async function until(condition, message) {
      const deadline = Date.now() + 20000;
      while (Date.now() < deadline) { if (await condition()) return; await new Promise(resolve => setTimeout(resolve, 100)); }
      throw new Error(message);
    }
    const status = await (await page.request.get(applicationUrl)).json();
    const worktree = status.worktreePath, port = status.profile.services[0].ports[0];
    fs.writeFileSync(path.join(worktree, 'health-status.txt'), '503');
    await page.goto(`${base}/projects/${projectId}/settings#application-panel`);
    const editor = page.getByRole('region', { name: 'Панель приложения', exact: true });
    await editor.getByRole('button', { name: 'Добавить HTTP-проверку', exact: true }).and(page.locator(':enabled')).waitFor();
    await editor.getByRole('button', { name: 'Добавить HTTP-проверку', exact: true }).click();
    const form = editor.locator('.http-check').first();
    const title = 'Готовность управляемого API с очень длинным русским названием проверки';
    await form.getByLabel('Название проверки', { exact: true }).fill(title);
    await form.getByLabel('Сервис', { exact: true }).selectOption('Coordinator');
    await form.getByLabel('Когда проверять', { exact: true }).selectOption('Api');
    await form.getByLabel('HTTP-порт', { exact: true }).fill(String(port));
    await form.getByLabel('Путь проверки', { exact: true }).fill('/health?secret=unsupported');
    const save = editor.getByRole('button', { name: 'Сохранить панель', exact: true });
    assert.equal(await save.isDisabled(), true, 'Query/secrets cannot be saved');
    await form.getByLabel('Путь проверки', { exact: true }).fill('/health');
    const saved = page.waitForResponse(response => response.url() === panelUrl && response.request().method() === 'PUT');
    await save.click(); assert.equal((await saved).status(), 200);
    await page.reload(); await form.locator('summary').waitFor();
    assert.equal(await form.evaluate(node => node.open), false, 'Saved check settings start collapsed');
    await form.locator('summary').click(); await form.getByLabel('Путь проверки', { exact: true }).waitFor();
    assert.equal(await form.getByLabel('Путь проверки', { exact: true }).inputValue(), '/health');
    assert.equal(fs.existsSync(path.join(worktree, 'health-hits.txt')), false, 'Editor never probes');
    const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
    async function layout(region, prefix) {
      for (const narrow of [false, true]) {
        await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
        if (!narrow) await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
        if (narrow) await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 600, height: 1000 } });
        await page.waitForFunction(value => value ? innerWidth <= 640 : innerWidth > 640, narrow);
        const sizes = await region.evaluate(node => ({ width: innerWidth, overflow: node.scrollWidth > node.clientWidth + 1,
          outside: node.getBoundingClientRect().left < -1 || node.getBoundingClientRect().right > innerWidth + 1,
          fields: [...node.querySelectorAll('input:not([type=checkbox]),textarea,select')].map(element => parseFloat(getComputedStyle(element).fontSize)),
          controls: [...node.querySelectorAll('button')].map(element => parseFloat(getComputedStyle(element).fontSize)),
          clipped: [...node.querySelectorAll('input,select,button,summary')].filter(element => {
            const rect = element.getBoundingClientRect(); return rect.width && (rect.left < node.getBoundingClientRect().left - 1 || rect.right > node.getBoundingClientRect().right + 1);
          }).length }));
        assert.equal(sizes.overflow, false); assert.equal(sizes.outside, false); assert.equal(sizes.clipped, 0);
        assert.ok(sizes.fields.every(size => size === 16)); assert.ok(sizes.controls.every(size => size >= 14));
        if (prefix === 'readiness-editor') assert.ok(sizes.fields.length >= 7);
        layouts.push({ prefix, narrow, ...sizes });
        const focus = prefix === 'readiness-editor' ? region.locator('.http-check').first() : region.getByRole('region', { name: 'HTTP-готовность', exact: true });
        await focus.scrollIntoViewIfNeeded();
        await page.screenshot({ path: path.join(output, `${prefix}-${narrow ? 'narrow' : 'wide'}.png`), fullPage: true });
        await focus.screenshot({ path: path.join(output, `${prefix}-focused-${narrow ? 'narrow' : 'wide'}.png`) });
      }
      await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
      await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
    }
    await layout(editor, 'readiness-editor');
    await page.goto(`${base}/projects/${projectId}/tasks/${taskId}?panel=progress`);
    await page.getByRole('tab', { name: 'Приложение', exact: true }).click();
    const card = page.getByRole('region', { name: 'Приложение задачи', exact: true });
    const http = card.getByRole('region', { name: 'HTTP-готовность', exact: true });
    await card.getByRole('checkbox', { name: 'Api', exact: true }).check();
    await card.getByRole('button', { name: 'Запустить приложение', exact: true }).click();
    await http.getByText('Проверка не пройдена', { exact: true }).waitFor();
    await http.getByText('Все HTTP-проверки', { exact: true }).click();
    await http.getByText('Проверка не пройдена · HTTP 503', { exact: true }).waitFor();
    await card.locator('.state').filter({ hasText: /^Работает$/ }).waitFor();
    fs.writeFileSync(path.join(worktree, 'health-status.txt'), '200');
    await http.getByText('Проверки пройдены', { exact: true }).first().waitFor();
    await http.getByText('Проверки пройдены · HTTP 200', { exact: true }).waitFor();
    await layout(card, 'readiness-task');
    async function changePath(value, timeoutSeconds = 3) {
      const panel = await (await page.request.get(panelUrl)).json();
      panel.definition.checks[0].path = value; panel.definition.checks[0].timeoutSeconds = timeoutSeconds;
      assert.equal((await page.request.put(panelUrl, { data: { expectedRevision: panel.revision, expectedProfileVersion: panel.profileVersion, definition: panel.definition } })).status(), 200);
    }
    async function reveal(text) {
      const result = http.getByText(text, { exact: true }); await result.waitFor({ state: 'attached' });
      if (!await http.locator('details').evaluate(node => node.open)) await http.getByText('Все HTTP-проверки', { exact: true }).click();
      await result.waitFor();
    }
    await changePath('/redirect'); await reveal('Проверка не пройдена · HTTP 302');
    await changePath('/slow', 1); await reveal('Истёк timeout');
    await changePath('/held', 10);
    await until(() => fs.existsSync(path.join(worktree, 'probe-entered')), 'Automatic held probe did not enter endpoint');
    const lateProbe = page.waitForResponse(response => response.url() === applicationUrl + '/check-readiness' && response.ok());
    const stopped = page.waitForResponse(response => response.url() === applicationUrl + '/stop' && response.request().method() === 'POST');
    await card.getByRole('button', { name: 'Остановить приложение', exact: true }).click(); assert.equal((await stopped).status(), 200);
    assert.equal((await (await lateProbe).json()).state, 'Superseded', 'In-flight probe is fenced after stop');
    await http.getByText('Нет работающего управляемого экземпляра', { exact: true }).waitFor();
    await until(async () => !(await (await page.request.get(applicationUrl)).json()).canStop, 'Managed fixture did not stop');
    await Promise.all(reads);
    assert.equal(await http.getByText('Проверки пройдены', { exact: true }).count(), 0, 'Stopped instance cannot retain Passed');
    assert.ok(reports.some(report => report.checks.some(check => check.statusCode === 503)));
    assert.ok(reports.some(report => report.state === 'Passed'));
    assert.ok(reports.some(report => report.checks.some(check => check.statusCode === 302)));
    assert.ok(reports.some(report => report.checks.some(check => check.state === 'TimedOut')));
    assert.deepEqual(errors, []); assert.deepEqual(serverErrors, []);
    fs.writeFileSync(path.join(output, 'readiness-browser-result.json'), JSON.stringify({ status: 'PASS', errors, serverErrors, layouts, reports,
      actions: 'Editor save/reload/validation; real managed launch; automatic 503→200 separately from Running; redirect/timeout; stop during held probe.' }, null, 2));
  } catch (error) {
    if (page) { await page.screenshot({ path: path.join(output, 'readiness-browser-failure.png'), fullPage: true }); fs.writeFileSync(path.join(output, 'readiness-browser-failure.txt'), `${error.stack}\nURL: ${page.url()}\n${await page.locator('body').innerText()}`); }
    throw error;
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
