const assert = require('node:assert/strict');
const { chromium } = require(process.argv[2]);

(async () => {
  const [baseUrl, projectId, taskId, humanTaskId, readyTaskId, modelTaskId, revisionTaskId] = process.argv.slice(3);
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  try {
    const page = await browser.newPage();
    const errors = [];
    let requests = 0;
    let failedContinuationRequests = 0;
    let modelChanges = 0;
    page.on('pageerror', error => errors.push(error.message));
    page.on('response', response => {
      if (response.status() === 503 && response.url().endsWith('/request-result')) { failedContinuationRequests++; return; }
      if (response.status() === 503 && response.url().endsWith('/agent-activity')) return;
      if (response.status() >= 500) errors.push(`HTTP ${response.status()} ${response.url()}`);
    });
    page.on('request', request => {
      if (request.method() === 'POST' && request.url().endsWith('/request-result')) requests++;
      if (request.method() === 'POST' && request.url().endsWith('/stage-model')) modelChanges++;
    });
    await page.goto(`${baseUrl}/projects/${projectId}/tasks/${humanTaskId}`);
    await page.getByText('Укажите недостающие данные для продолжения', { exact: true }).waitFor();
    assert.equal(await page.getByRole('textbox', { name: 'Ваш ответ', exact: true }).isVisible(), true);
    assert.equal(await page.getByText('Ответьте на вопрос или запрос доступа ниже.', { exact: false }).count(), 0);
    const inboxCard = taskId => page.locator('.inbox-card').filter({ has: page.locator(`a.task-link[href="/projects/${projectId}/tasks/${taskId}"]`) });
    await page.goto(`${baseUrl}/inbox`);
    const readyCard = inboxCard(readyTaskId);
    try { await readyCard.getByRole('button', { name: 'Продолжить', exact: true }).waitFor(); }
    catch (error) {
      console.error('Inbox page:', await page.locator('body').innerText());
      console.error('Browser errors:', errors);
      throw error;
    }
    const storedBefore = await (await page.request.get(`${baseUrl}/api/projects/${projectId}/tasks/${readyTaskId}/process-run`)).json();
    await readyCard.getByRole('button', { name: 'Продолжить', exact: true }).click();
    await readyCard.waitFor({ state: 'hidden' });
    assert.equal(new URL(page.url()).pathname, '/inbox');
    const storedAfter = await (await page.request.get(`${baseUrl}/api/projects/${projectId}/tasks/${readyTaskId}/process-run`)).json();
    assert.equal(storedAfter.id, storedBefore.id);
    assert.equal(storedAfter.stageExecutions[0].executionId, storedBefore.stageExecutions[0].executionId);
    assert.equal(storedAfter.stageExecutions[0].chatUrl, storedBefore.stageExecutions[0].chatUrl);
    assert.equal(storedAfter.taskLog.filter(entry => entry.kind === 'StageResultRequested').length, 0);
    assert.equal(requests, 1);
    requests = 0;
    await page.goto(`${baseUrl}/projects/${projectId}/tasks/${taskId}`);
    await page.getByText('Этап можно продолжить в исходном чате', { exact: true }).waitFor();
    const restart = page.locator('.state-blocked details');
    assert.equal(await restart.evaluate(element => element.open), false);
    assert.equal(await page.getByRole('button', { name: 'Повторить этап заново', exact: true }).isVisible(), false);
    const before = await (await page.request.get(`${baseUrl}/api/projects/${projectId}/tasks/${taskId}/process-run`)).json();
    assert.equal(before.canRequestStageResult, true);
    assert.match(before.error, /состояние чата неизвестно/);
    const failed = page.waitForResponse(response => response.request().method() === 'POST' && response.url().endsWith('/request-result'));
    await page.getByRole('button', { name: 'Продолжить', exact: true }).click();
    assert.equal((await failed).status(), 503);
    const stillBlocked = await (await page.request.get(`${baseUrl}/api/projects/${projectId}/tasks/${taskId}/process-run`)).json();
    assert.equal(stillBlocked.canRequestStageResult, true);
    assert.equal(stillBlocked.taskLog.filter(entry => entry.kind === 'StageResultRequested').length, 0);
    await page.request.post(`${baseUrl}/test/reconnect`);
    await page.getByRole('button', { name: 'Продолжить', exact: true }).click();
    const formattingHint = page.getByText('Запрашиваем только итоговый JSON по уже выполненной работе.', { exact: false });
    await formattingHint.waitFor();
    for (const width of [1440, 390]) {
      await page.setViewportSize({ width, height: 941 });
      const layout = await formattingHint.evaluate(element => ({
        fontSize: getComputedStyle(element).fontSize,
        clipped: element.scrollWidth > element.clientWidth || element.scrollHeight > element.clientHeight,
        overflow: document.documentElement.scrollWidth > innerWidth,
      }));
      assert.equal(layout.fontSize, '16px');
      assert.equal(layout.clipped, false, `Formatting hint clips at ${width}px`);
      assert.equal(layout.overflow, false, `Formatting hint overflows at ${width}px`);
    }
    assert.equal(await page.getByRole('button', { name: 'Продолжить', exact: true }).count(), 0);
    await page.reload();
    await formattingHint.waitFor();
    const during = await (await page.request.get(`${baseUrl}/api/projects/${projectId}/tasks/${taskId}/process-run`)).json();
    assert.equal(during.id, before.id);
    assert.equal(during.currentStageExecutionId, before.currentStageExecutionId);
    assert.equal(during.stageExecutions[0].chatUrl, before.stageExecutions[0].chatUrl);
    assert.equal(during.taskLog.filter(entry => entry.kind === 'StageResultRequested').length, 1);
    await page.request.post(`${baseUrl}/test/complete`);
    await page.getByText('Процесс завершён', { exact: true }).waitFor();
    await page.reload();
    await page.getByText('Процесс завершён', { exact: true }).waitFor();
    await page.setViewportSize({ width: 390, height: 844 });
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), true);
    assert.equal(requests, 2);
    assert.equal(failedContinuationRequests, 1);
    await page.goto(`${baseUrl}/projects/${projectId}/tasks/${modelTaskId}`);
    await page.getByText('Выберите другую модель для этого этапа', { exact: true }).waitFor();
    const chooseModel = page.getByRole('combobox', { name: 'Другая модель этапа', exact: true });
    const applyModel = page.getByRole('button', { name: 'Сменить модель и продолжить', exact: true });
    assert.equal(await applyModel.isDisabled(), true);
    await chooseModel.locator('option[value="test/replacement"]').waitFor({ state: 'attached' });
    assert.equal(await chooseModel.locator('option[value="test/model"]').count(), 0);
    assert.equal(await chooseModel.inputValue(), '');
    const modelBefore = await (await page.request.get(`${baseUrl}/api/projects/${projectId}/tasks/${modelTaskId}/process-run`)).json();
    await chooseModel.selectOption('test/replacement');
    await page.getByRole('combobox', { name: 'Вариант модели', exact: true }).selectOption('medium');
    const changedResponse = page.waitForResponse(response => response.request().method() === 'POST' && response.url().endsWith('/stage-model'));
    await applyModel.click();
    const changed = await changedResponse;
    assert.equal(changed.status(), 200, await changed.text());
    const modelAccepted = await changed.json();
    assert.equal(modelAccepted.id, modelBefore.id);
    assert.equal(modelAccepted.currentStageExecutionId, modelBefore.currentStageExecutionId);
    assert.equal(modelAccepted.currentStageModel, 'test/replacement');
    assert.equal(modelAccepted.currentStageVariant, 'medium');
    assert.equal(modelAccepted.stageExecutions[0].chatUrl, modelBefore.stageExecutions[0].chatUrl);
    assert.equal(modelAccepted.taskLog.filter(entry => entry.kind === 'StageModelChanged').length, 1);
    await page.getByText('Review replacement result', { exact: true }).waitFor();
    await page.reload();
    await page.getByText('Review replacement result', { exact: true }).waitFor();
    assert.equal(modelChanges, 1);
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), true);
    // The reported main-document conflict is corrected through the same Inbox action.
    await page.goto(`${baseUrl}/inbox`);
    const revisionCard = inboxCard(revisionTaskId);
    const revisionPath = `${baseUrl}/api/projects/${projectId}/tasks/${revisionTaskId}/process-run`;
    const revisionBefore = await (await page.request.get(revisionPath)).json();
    await revisionCard.getByRole('button', { name: 'Продолжить', exact: true }).waitFor();
    assert.match(await revisionCard.locator('.process-request-prompt').innerText(), /This main document already exists/);
    for (const width of [1440, 390]) {
      await page.setViewportSize({ width, height: 941 });
      const layout = await revisionCard.evaluate(element => {
        const button = [...element.querySelectorAll('button')].find(item => item.textContent.trim() === 'Продолжить');
        const prompt = element.querySelector('.process-request-prompt');
        const content = button.closest('.process-request-content');
        return { overflow: document.documentElement.scrollWidth > innerWidth || content.scrollWidth > content.clientWidth,
          bodySize: getComputedStyle(prompt).fontSize, buttonSize: getComputedStyle(button).fontSize,
          clipped: button.scrollWidth > button.clientWidth || button.scrollHeight > button.clientHeight };
      });
      assert.equal(layout.overflow, false, `Continuation overflows at ${width}px`);
      assert.equal(layout.clipped, false, `Continuation button clips at ${width}px`);
      assert.equal(layout.bodySize, '16px');
      assert.equal(layout.buttonSize, '14px');
    }
    let failCorrection = true;
    await page.route(`**/tasks/${revisionTaskId}/process-run/request-result`, route => {
      if (failCorrection) {
        failCorrection = false;
        return route.fulfill({ status: 503, json: { detail: 'Не удалось проверить исходный чат.' } });
      }
      return route.continue();
    });
    const correctionButton = revisionCard.getByRole('button', { name: 'Продолжить', exact: true });
    await correctionButton.click();
    await revisionCard.getByRole('alert').waitFor();
    assert.equal(await correctionButton.isEnabled(), true);
    assert.equal((await (await page.request.get(revisionPath)).json()).currentStageResumeLogSequence, revisionBefore.currentStageResumeLogSequence);
    await correctionButton.click();
    await revisionCard.waitFor({ state: 'hidden' });
    let revisionAfter;
    const completionDeadline = Date.now() + 20000;
    do {
      revisionAfter = await (await page.request.get(revisionPath)).json();
      if (revisionAfter.status === 'Completed') break;
      await new Promise(resolve => setTimeout(resolve, 100));
    } while (Date.now() < completionDeadline);
    assert.equal(revisionAfter.status, 'Completed', JSON.stringify(revisionAfter));
    assert.equal(revisionAfter.id, revisionBefore.id);
    assert.equal(revisionAfter.stageExecutions.length, 1);
    assert.equal(revisionAfter.stageExecutions[0].chatUrl, revisionBefore.stageExecutions[0].chatUrl);
    assert.equal(revisionAfter.artifacts.length, 2);
    assert.equal(revisionAfter.artifacts[1].sourceArtifactId, revisionBefore.artifacts[0].id);
    assert.equal(revisionAfter.taskLog.filter(item => item.kind === 'StageResultRequested').length, 1);
    assert.equal(new URL(page.url()).pathname, '/inbox');
    assert.deepEqual(errors, []);
    console.log('PASS: Inbox accepts ready results and continues rejected main-document editions in the same chat, retains retry after 503, with 16/14px desktop/mobile typography. Task recovery/model replacement preserve run/execution/chat without duplicate requests or JavaScript errors.');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
