const assert = require('node:assert/strict');
const path = require('node:path');
const fs = require('node:fs');
const { chromium } = require(process.env.PLAYWRIGHT_MODULE || path.join(require('node:os').homedir(), '.config/opencode/node_modules/playwright'));
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');

(async () => {
  const [api, project, processId, entry, release, task, output, ui = api] = process.argv.slice(2);
  const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  try {
    const context = await browser.newContext({ viewport: null }), page = await context.newPage();
    page.setDefaultTimeout(30000);
    const errors = [], writes = [];
    page.on('pageerror', error => errors.push(error.message));
    page.on('request', request => { if (request.url().includes('/api/') && !['GET', 'HEAD'].includes(request.method())) writes.push(request.url()); });
    if (ui !== api) await page.route('**/api/**', async route => {
      const url = new URL(route.request().url()); await route.fulfill({ response: await route.fetch({ url: api + url.pathname + url.search }) });
    });
    const root = `/api/projects/${project}`, policyPath = root + '/rule-review', taskPath = root + `/tasks/${task}/rule-review`;
    const get = async route => { const response = await context.request.get(api + route); assert.equal(response.status(), 200); return response.json(); };
    const beforeTask = await get(taskPath), initial = await get(policyPath);
    assert.equal(initial.policy.explicitBoundary, false); assert.deepEqual(initial.policy.protectedStageIds, [release]);
    const boundary = page.getByRole('group', { name: 'Граница обязательного ревью', exact: true });
    const mode = () => boundary.getByRole('checkbox', { name: 'Защищённые этапы выбираются явно, независимо от типа связи', exact: true });
    const save = page.getByRole('button', { name: 'Сохранить политику будущих задач', exact: true });
    const savePolicy = async expected => {
      const response = page.waitForResponse(response => response.url().endsWith('/rule-review/policy') && response.request().method() === 'PUT');
      await save.click(); const result = await response;
      assert.equal(result.status(), 204, await result.text()); assert.deepEqual(result.request().postDataJSON().protectedStageIds, expected);
      await page.getByText('Политика сохранена только для будущих новых задач.', { exact: true }).waitFor();
    };
    await page.goto(`${ui}/projects/${project}/rules`); await mode().waitFor();
    assert.equal(await mode().isChecked(), false);
    await mode().check();
    await boundary.locator('summary').click();
    const releaseCheck = () => boundary.getByRole('checkbox', { name: /Release/, exact: false });
    assert.equal(await releaseCheck().isChecked(), true, 'explicit opt-in keeps the already protected legacy set');
    assert.equal(writes.length, 0, 'selection never autosaves policy');
    await savePolicy([release]);
    let current = await get(policyPath); assert.equal(current.policy.explicitBoundary, true);
    assert.deepEqual(await get(taskPath), beforeTask, 'project policy change does not rebind existing tasks');
    await page.reload(); await mode().waitFor();
    assert.equal(await mode().isChecked(), true); assert.equal(await mode().isDisabled(), true, 'normal edits cannot downgrade the explicit policy');
    await boundary.locator('summary').click();
    const writesBeforeEmpty = writes.length;
    await page.evaluate(() => {
      const clickBeforeRender = event => {
        if (!event.target.closest('fieldset[aria-label="Граница обязательного ревью"]')) return;
        document.removeEventListener('change', clickBeforeRender);
        [...document.querySelectorAll('button')].find(button => button.textContent.trim() === 'Сохранить политику будущих задач').click();
      };
      document.addEventListener('change', clickBeforeRender);
    });
    await releaseCheck().uncheck();
    const completionOnly = () => boundary.getByRole('checkbox', { name: 'Подтверждаю защиту только завершения, без ограничения входа в этапы', exact: true });
    // Angular renders signal changes asynchronously. Wait for that same render,
    // not a fixed sleep; the action guard must also reject the pre-render click.
    await completionOnly().waitFor();
    assert.equal(await completionOnly().isChecked(), false);
    assert.equal(await save.isDisabled(), true, 'empty protected set needs explicit completion-only confirmation');
    assert.equal(writes.length, writesBeforeEmpty, 'even a pre-render save click cannot bypass confirmation');
    await completionOnly().check(); await savePolicy([]);
    current = await get(policyPath); assert.equal(current.policy.explicitBoundary, true); assert.deepEqual(current.policy.protectedStageIds, []);
    assert.deepEqual(await get(taskPath), beforeTask);
    await page.reload(); await mode().waitFor(); assert.equal(await completionOnly().isChecked(), true);
    await boundary.scrollIntoViewIfNeeded(); await page.screenshot({ path: path.join(output, 'explicit-boundary-project-wide.png') });

    await page.goto(`${ui}/projects/${project}/tasks/${task}/rule-review`);
    await page.getByText('Настроить правила, привязку, входы и модель этой задачи', { exact: true }).click();
    await mode().waitFor(); assert.equal(await mode().isChecked(), false, 'task still has its own legacy binding');
    await mode().check(); await boundary.locator('summary').click(); assert.equal(await releaseCheck().isChecked(), true);
    assert.equal((await releaseCheck().locator('..').innerText()).trim(), 'Release', 'stage titles are displayed without positional numbering');
    const adopt = page.getByRole('button', { name: 'Явно подтвердить настройки ревью этой задачи', exact: true });
    const adopted = page.waitForResponse(response => response.url().endsWith('/rule-review/adopt') && response.request().method() === 'POST');
    await adopt.click(); assert.equal((await adopted).status(), 204);
    await page.getByText('Подтверждены правила, привязка, входы и модель. Прежние находки сохранены.', { exact: true }).waitFor();
    let taskView = await get(taskPath); assert.equal(taskView.explicitBoundary, true); assert.deepEqual(taskView.protectedStageIds, [release]);

    // A background poll may update progress/revision, but must not overwrite local
    // settings or make stale settings eligible to replace an external boundary edit.
    const model = page.getByLabel('Модель проверяющего этой задачи', { exact: true });
    await model.fill('fixture/unsaved-checker');
    const workCheck = boundary.getByRole('checkbox', { name: /Этап 1/ });
    await workCheck.check();
    const external = await context.request.post(api + taskPath + '/adopt', { data: {
      expectedRevision: taskView.revision, ruleSetId: taskView.ruleSetId, entryStageId: entry,
      inputPaths: taskView.inputPaths, model: 'fixture/external-checker', variant: null, protectedStageIds: [release],
    } });
    assert.equal(external.status(), 204);
    await page.getByText('Настройки или запуск задачи изменились. Ваши поля не перезаписаны; перечитайте настройки перед подтверждением.', { exact: true }).waitFor();
    assert.equal(await model.inputValue(), 'fixture/unsaved-checker'); assert.equal(await workCheck.isChecked(), true);
    assert.equal(await adopt.isDisabled(), true);
    const reread = async accept => {
      const shown = page.waitForEvent('dialog'); const click = page.getByRole('button', { name: 'Перечитать настройки этой задачи', exact: true }).click();
      const dialog = await shown; assert.equal(dialog.type(), 'confirm'); await (accept ? dialog.accept() : dialog.dismiss()); await click;
    };
    await reread(false); assert.equal(await model.inputValue(), 'fixture/unsaved-checker');
    await reread(true);
    await page.waitForFunction(() => document.querySelector('input') && [...document.querySelectorAll('input')].some(input => input.value === 'fixture/external-checker'));
    assert.equal(await model.inputValue(), 'fixture/external-checker'); assert.equal(await workCheck.isChecked(), false);
    assert.equal(await releaseCheck().isChecked(), true); assert.equal(await adopt.isEnabled(), true);
    await boundary.scrollIntoViewIfNeeded();
    const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 920 } });
    await boundary.scrollIntoViewIfNeeded();
    assert.equal(await model.evaluate(element => getComputedStyle(element).fontSize), '16px');
    for (const label of await boundary.locator('label').all()) assert.ok(await label.evaluate(element => element.scrollWidth <= element.clientWidth + 1), 'long Russian labels wrap without clipping');
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1));
    await page.screenshot({ path: path.join(output, 'explicit-boundary-task-narrow.png') });
    assert.deepEqual(errors, []); assert.equal(writes.length, 3, 'two policy saves and one deliberate task adoption, no other writes');
    fs.writeFileSync(path.join(output, 'explicit-boundary-browser.json'), JSON.stringify({ writes, projectId: project, processId, taskId: task }, null, 2));
    console.log('PASS: visible Chrome, inline explicit boundary selection, legacy protected set preserved on opt-in, future-only scope, reload and completion-only acknowledgement, deliberate task adoption; polling does not overwrite or reauthorize stale settings; confirmed reread and narrow 16px layout.');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
