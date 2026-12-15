const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const { chromium } = require(process.env.TODOGRAPH_PLAYWRIGHT ?? path.join(process.env.LOCALAPPDATA, 'Temp', 'opencode', 'node_modules', 'playwright'));

(async () => {
  const fixture = JSON.parse(await fs.readFile(process.argv[2], 'utf8'));
  const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  const writes = [], errors = [], metrics = [];
  try {
    const context = await browser.newContext({ viewport: null });
    const page = await context.newPage(); page.setDefaultTimeout(20000);
    page.on('pageerror', error => errors.push(error.message));
    page.on('request', request => {
      if (request.method() === 'GET') return;
      const payload = request.postData()?.match(/name="payload"\r\n\r\n(\{[^\r\n]*\})/);
      writes.push({ url: request.url(), body: payload ? JSON.parse(payload[1]) : request.postDataJSON() });
    });
    const taskUrl = new URL(fixture.url);
    const api = taskUrl.origin + '/api' + taskUrl.pathname;
    const beforeRun = await (await fetch(api + '/process-run')).json();
    await page.goto(fixture.url);
    await page.getByRole('tab', { name: 'Анализ', exact: true }).click();
    const pane = page.locator('app-task-analysis');
    const history = pane.locator('.analysis-history');
    const commentField = pane.getByLabel('На что обратить внимание', { exact: false });
    const focus = 'После обновления этап снова просит назвать API.\nПроверьте доставку OpenSpecContext.md, а не наличие change. <script>window.__commentInjected=true</script>';
    const retryFocus = 'Проверьте конкретную неполадку: ответ принят сервером, но браузер не получил подтверждение.\nНе создавайте второй анализ и не теряйте первоначальный комментарий.';
    await pane.getByRole('heading', { name: 'Анализ задачи', exact: true }).waitFor();
    assert.equal(await pane.evaluate(e => e.closest('[role=tabpanel]')?.id), 'task-analysis-panel', 'Analysis has its own task panel, not a process stage');
    await pane.getByRole('button', { name: 'История и отчёты анализов' }).click();
    const selected = () => pane.locator('.analysis-detail');
    const openAnalysis = async id => { await pane.getByRole('button', { name: `Открыть анализ #${id}`, exact: true }).click(); await selected().getByRole('heading', { name: `Анализ #${id}`, exact: true }).waitFor(); };
    await openAnalysis(fixture.partialId);
    const info = async () => { if (await selected().locator('.analysis-info').getAttribute('open') === null) await selected().getByText('Сведения об анализе', { exact: true }).click(); };
    const materials = async () => { await selected().getByRole('tab', { name: /^Материалы/ }).click(); await selected().locator('.coverage > summary').click(); };
    await info();
    await selected().getByText(/Промежуточный анализ · Ручной запуск/).waitFor();
    await selected().getByRole('heading', { name: 'Сохранённый отчёт', exact: true }).waitFor();
    await selected().getByRole('heading', { name: 'Фокус анализа', exact: true }).waitFor();
    assert.equal(await pane.locator('app-markdown script').count(), 0);
    assert.equal(await page.evaluate(() => window.__analysisInjected), undefined);
    await materials();
    await selected().getByText('Отмечено как разобранное: 0 из 1 файлов', { exact: true }).waitFor();
    await selected().getByText('Прочитано символов: 200 из 1234', { exact: true }).waitFor();
    await selected().getByText('Источник и редакция', { exact: true }).click();
    await selected().getByText('A'.repeat(64), { exact: true }).waitFor();
    assert.equal(writes.length, 0, 'Viewing reports must not start analysis');

    // Polling must not collapse the selected report or its evidence details.
    const refreshed = page.waitForResponse(r => r.url().endsWith('/analyses') && r.request().method() === 'GET');
    await refreshed;
    assert.equal(await selected().locator('.coverage').getAttribute('open'), '');
    assert.equal(await pane.getByRole('button', { name: `Открыть анализ #${fixture.partialId}`, exact: true }).getAttribute('aria-pressed'), 'true');
    await pane.getByRole('button', { name: 'Показать прежние анализы', exact: true }).click();
    await pane.getByRole('button', { name: `Открыть анализ #${fixture.oldestId}`, exact: true }).waitFor();
    assert.equal(await history.locator('li').count(), fixture.historyCount);
    await openAnalysis(fixture.oldestId);
    await info();
    await selected().getByText(/Итоговый анализ · Автоматически после задачи/).waitFor();
    assert.equal(await selected().getByRole('heading', { name: 'Фокус анализа', exact: true }).count(), 0);

    // Late detail for another selection must not replace the current report.
    let gotDelayed, releaseDelayed;
    const delayed = new Promise(resolve => { gotDelayed = resolve; });
    const released = new Promise(resolve => { releaseDelayed = resolve; });
    await page.route(`**/analyses/${fixture.failedId}`, async route => {
      const response = await route.fetch(); gotDelayed(); await released; await route.fulfill({ response });
    });
    await pane.getByRole('button', { name: `Открыть анализ #${fixture.failedId}`, exact: true }).click();
    await delayed;
    await openAnalysis(fixture.partialId);
    await selected().getByRole('heading', { name: `Анализ #${fixture.partialId}`, exact: true }).waitFor();
    const lateResponse = page.waitForResponse(r => r.url().endsWith('/analyses/' + fixture.failedId));
    releaseDelayed(); await lateResponse;
    assert.equal(await selected().getAttribute('aria-label'), `Отчёт анализа #${fixture.partialId}`);
    await page.unroute(`**/analyses/${fixture.failedId}`);
    await openAnalysis(fixture.failedId);
    await selected().getByText(/ошибка прежнего анализа сохранена/).waitFor();

    let failDetail = true;
    await page.route(`**/analyses/${fixture.partialId}`, route => {
      if (failDetail) { failDetail = false; return route.fulfill({ status: 503, contentType: 'application/json', body: '{"error":"Fixture: report temporarily unavailable"}' }); }
      return route.continue();
    });
    await pane.getByRole('button', { name: `Открыть анализ #${fixture.partialId}`, exact: true }).click();
    await pane.getByRole('button', { name: 'Повторить загрузку отчёта', exact: true }).click();
    await selected().getByRole('heading', { name: `Анализ #${fixture.partialId}`, exact: true }).waitFor();
    await page.unroute(`**/analyses/${fixture.partialId}`);
    assert.equal(writes.length, 0, 'Retrying report reads never starts work');

    // New request is real HTTP -> queue -> real workers -> controlled analyst report, without stage writes.
    await pane.getByRole('button', { name: 'Новый анализ', exact: true }).click();
    await commentField.fill(focus);
    await pane.getByRole('button', { name: 'Запустить анализ', exact: true }).click();
    await selected().getByRole('status').filter({ hasText: 'Анализируем историю задачи' }).waitFor({ timeout: 30000 });
    assert.equal(writes.length, 1);
    assert.equal(writes[0].body.comment, focus);
    const firstId = (await (await fetch(api + '/analyses')).json()).items[0].id;
    await pane.getByRole('button', { name: 'Открыть текущий анализ', exact: true }).click();
    assert.equal(writes.length, 1, 'Opening active analysis must not POST another request');
    await fetch(taskUrl.origin + '/fixture/analysis-release', { method: 'POST' });
    await selected().getByText('Разбор доступных материалов завершён', { exact: true }).waitFor({ timeout: 30000 });
    await info();
    assert.equal(await selected().locator('.analysis-comment p').innerText(), focus);
    assert.equal(await selected().locator('.analysis-comment script').count(), 0);
    assert.equal(await page.evaluate(() => window.__commentInjected), undefined);
    await selected().getByRole('heading', { name: 'Анализ задачи', exact: true }).waitFor();
    assert.equal(await selected().getByText('Передано координатору · это ещё не применение улучшений', { exact: true }).count(), 0);
    assert.equal(await selected().locator('a[href^="/feedback"]').count(), 0);
    assert.ok((await selected().getByRole('link', { name: 'Открыть чат анализатора' }).getAttribute('href')).startsWith('/api/opencode/chats/'));
    assert.equal((await (await fetch(api + '/process-run')).json()).pendingInteractionId, beforeRun.pendingInteractionId);

    // Lose an already accepted HTTP response. Disabled state prevents double-click; retry keeps requestId.
    let acknowledge, releaseLoss;
    const accepted = new Promise(resolve => { acknowledge = resolve; });
    const lossReleased = new Promise(resolve => { releaseLoss = resolve; });
    let drop = true;
    await page.route('**/analyses', async route => {
      if (route.request().method() === 'POST' && drop) {
        drop = false; const response = await route.fetch(); assert.equal(response.status(), 202);
        acknowledge(); await lossReleased; return route.abort();
      }
      return route.continue();
    });
    await pane.getByRole('button', { name: 'Новый анализ', exact: true }).click();
    await commentField.fill(retryFocus);
    const png = Buffer.from(await fs.readFile('tests/Fixtures/reply-image.png.base64', 'utf8'), 'base64');
    const composer = pane.locator('app-agent-context-form');
    await composer.locator('input[type=file]').setInputFiles({ name: 'analysis.png', mimeType: 'image/png', buffer: png });
    await composer.locator('figure img').evaluate(img => img.decode());
    await pane.getByRole('button', { name: 'Запустить анализ', exact: true }).click(); await accepted;
    const sending = pane.getByRole('button', { name: 'Сохраняем запрос…', exact: true });
    assert.equal(await sending.isDisabled(), true); await sending.evaluate(e => e.click());
    assert.equal(await commentField.isDisabled(), true);
    assert.equal(writes.length, 2); releaseLoss();
    await pane.locator('.error[role=alert]').waitFor();
    assert.equal(await composer.locator('figure img').count(), 1);
    await pane.getByRole('button', { name: 'Повторить запрос анализа', exact: true }).click();
    const lostSaved = (await (await fetch(api + '/analyses')).json()).items.find(row => row.requestId === writes[1].body.requestId);
    assert.ok(lostSaved);
    await selected().getByRole('heading', { name: `Анализ #${lostSaved.id}`, exact: true }).waitFor();
    await selected().getByText('Разбор доступных материалов завершён', { exact: true }).waitFor({ timeout: 30000 });
    assert.equal(await selected().getByText('Передано координатору · это ещё не применение улучшений', { exact: true }).count(), 0);
    await info();
    assert.equal(writes.length, 3); assert.equal(writes[1].body.requestId, writes[2].body.requestId);
    assert.equal(writes[1].body.comment, retryFocus); assert.equal(writes[2].body.comment, retryFocus);
    assert.equal(await selected().locator('.analysis-comment p').innerText(), retryFocus);
    const preview = selected().getByRole('button', { name: 'Открыть изображение «analysis.png»', exact: true });
    await preview.click();
    const dialog = page.getByRole('dialog', { name: 'Просмотр изображений' });
    await dialog.getByRole('img').evaluate(img => img.decode());
    const stored = await fetch(new URL(await dialog.getByRole('img').getAttribute('src'), taskUrl));
    assert.deepEqual(Buffer.from(await stored.arrayBuffer()), png);
    await page.keyboard.press('Escape');
    await page.unroute('**/analyses');
    assert.equal((await (await fetch(api + '/analyses')).json()).items.filter(row => row.requestId === writes[1].body.requestId).length, 1);
    assert.equal((await (await fetch(api + '/analyses')).json()).items.some(row => row.id === firstId), true);

    // Explicit historical continuation: response loss/retry must preserve source, snapshot, notes and old report.
    await openAnalysis(fixture.continuableId);
    await pane.getByRole('button', { name: 'Новый анализ', exact: true }).click();
    await selected().getByRole('heading', { name: 'Исходный частичный отчёт', exact: true }).waitFor();
    const oldDetail = await (await fetch(api + '/analyses/' + fixture.continuableId)).json();
    assert.equal(oldDetail.canContinue, true);
    assert.equal(await selected().getByRole('button', { name: 'Продолжить анализ', exact: true }).isEnabled(), true);
    let continuationAccepted, releaseContinuationLoss;
    const continuationSaved = new Promise(resolve => { continuationAccepted = resolve; });
    const continuationLossReleased = new Promise(resolve => { releaseContinuationLoss = resolve; });
    let loseContinuation = true;
    await page.route(`**/analyses/${fixture.continuableId}/continue`, async route => {
      if (loseContinuation) {
        loseContinuation = false;
        const response = await route.fetch(); assert.equal(response.status(), 202);
        continuationAccepted(); await continuationLossReleased; return route.abort();
      }
      return route.continue();
    });
    await commentField.fill('Этот черновик относится к новому анализу и не должен менять историческое продолжение.');
    await selected().getByRole('button', { name: 'Продолжить анализ', exact: true }).click(); await continuationSaved;
    const continueSending = selected().getByRole('button', { name: 'Сохраняем продолжение…', exact: true });
    assert.equal(await continueSending.isDisabled(), true); await continueSending.evaluate(e => e.click());
    assert.equal(await commentField.isDisabled(), true);
    assert.equal(writes.length, 4); releaseContinuationLoss();
    await pane.locator('.error[role=alert]').waitFor();
    await selected().getByRole('button', { name: 'Повторить продолжение анализа', exact: true }).click();
    const linked = (await (await fetch(api + '/analyses')).json()).items.find(row => row.continuationOfId === fixture.continuableId);
    assert.ok(linked); const continuationId = linked.id;
    await selected().getByRole('heading', { name: `Анализ #${continuationId}`, exact: true }).waitFor();
    await selected().getByRole('heading', { name: 'Продолжение частичного отчёта', exact: true }).waitFor({ timeout: 30000 });
    assert.equal(await selected().getByText('Передано координатору · это ещё не применение улучшений', { exact: true }).count(), 0);
    assert.equal(writes.length, 5); assert.deepEqual(writes[3].body, writes[4].body);
    assert.deepEqual(Object.keys(writes[3].body), ['requestId']);
    const childDetail = await (await fetch(api + '/analyses/' + continuationId)).json();
    assert.equal(childDetail.analysis.snapshotId, oldDetail.analysis.snapshotId);
    assert.equal(childDetail.capturedAt, oldDetail.capturedAt);
    assert.equal(childDetail.analysis.comment, oldDetail.analysis.comment);
    assert.ok(childDetail.report.includes(`Продолжение анализа #${fixture.continuableId}`));
    await info();
    await selected().getByRole('button', { name: `Открыть исходный анализ #${fixture.continuableId}`, exact: true }).click();
    await selected().getByRole('heading', { name: 'Исходный частичный отчёт', exact: true }).waitFor();
    const oldAfter = await (await fetch(api + '/analyses/' + fixture.continuableId)).json();
    assert.deepEqual(oldAfter.analysis, oldDetail.analysis); assert.equal(oldAfter.report, oldDetail.report);
    assert.deepEqual(oldAfter.files, oldDetail.files); assert.equal(oldAfter.continuationId, continuationId);
    assert.equal(await selected().getByRole('button', { name: 'Продолжить анализ', exact: true }).count(), 0);
    await info();
    await selected().getByRole('button', { name: `Открыть продолжение #${continuationId}`, exact: true }).click();
    await selected().getByRole('heading', { name: `Анализ #${continuationId}`, exact: true }).waitFor();
    assert.equal(writes.length, 5, 'Opening parent/successor does not start another model pass');
    await page.unroute(`**/analyses/${fixture.continuableId}/continue`);

    // A GET failure preserves the loaded history and offers a retry without new work.
    let failRead = true;
    await page.route('**/analyses*', route => {
      if (failRead && route.request().method() === 'GET') { failRead = false; return route.abort(); }
      return route.continue();
    });
    await pane.getByRole('button', { name: 'Повторить загрузку истории', exact: true }).waitFor();
    assert.ok(await history.locator('li').count() >= fixture.historyCount);
    await pane.getByRole('button', { name: 'Повторить загрузку истории', exact: true }).click();
    await pane.getByRole('button', { name: 'Повторить загрузку истории', exact: true }).waitFor({ state: 'hidden' });
    await page.unroute('**/analyses*');

    await page.reload();
    await page.getByRole('tab', { name: 'Анализ', exact: true }).click();
    await pane.getByRole('button', { name: 'История и отчёты анализов' }).click();
    await openAnalysis(continuationId);
    await materials();
    await selected().getByText('Источник и редакция', { exact: true }).first().click();
    const cdp = await context.newCDPSession(page); const { windowId } = await cdp.send('Browser.getWindowForTarget');
    await pane.getByRole('button', { name: 'Новый анализ', exact: true }).click();
    await commentField.fill('Длинный русский комментарий для проверки ширины и переноса: повторное ожидание внутреннего механизма передачи привязки после успешной проверки файлов.');
    for (const size of ['maximized', 500]) {
      if (size === 500) {
        await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
        await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 500, height: 1000 } });
      }
      await pane.scrollIntoViewIfNeeded();
      const metric = await pane.evaluate(e => ({ windowWidth: innerWidth, pageWidth: document.documentElement.scrollWidth,
        clipped: [...e.querySelectorAll('h2,h3,h4,p,button,summary,label')].filter(x => x.clientWidth && x.scrollWidth > x.clientWidth + 2).map(x => x.tagName),
        buttonFonts: [...e.querySelectorAll('button')].map(x => getComputedStyle(x).fontSize),
        bodyFonts: [...e.querySelectorAll('app-markdown p,.review-note')].map(x => getComputedStyle(x).fontSize),
        inputFonts: [...e.querySelectorAll('textarea')].map(x => getComputedStyle(x).fontSize),
      }));
      metrics.push(metric); assert.ok(metric.pageWidth <= metric.windowWidth); assert.deepEqual(metric.clipped, []);
      assert.ok(metric.buttonFonts.every(font => parseFloat(font) >= 14)); assert.ok(metric.bodyFonts.every(font => font === '16px'));
      assert.ok(metric.inputFonts.length > 0 && metric.inputFonts.every(font => font === '16px'));
      await selected().locator('.content-tabs').scrollIntoViewIfNeeded();
      await page.screenshot({ path: path.join(fixture.output, `analysis-continuation-${size}.png`) });
      await pane.locator('header').scrollIntoViewIfNeeded();
      await page.screenshot({ path: path.join(fixture.output, `analysis-controls-${size}.png`) });
      await selected().locator('.coverage').scrollIntoViewIfNeeded();
      await page.screenshot({ path: path.join(fixture.output, `analysis-report-${size}.png`) });
    }
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
    const afterRun = await (await fetch(api + '/process-run')).json();
    assert.equal(afterRun.status, beforeRun.status); assert.equal(afterRun.pendingInteractionId, beforeRun.pendingInteractionId);
    assert.equal(afterRun.currentUserPrompt, beforeRun.currentUserPrompt);
    await page.goto(fixture.noRunUrl);
    await page.getByRole('tab', { name: 'Анализ', exact: true }).click();
    await pane.getByRole('button', { name: 'Новый анализ', exact: true }).waitFor();
    assert.equal(await pane.getByRole('button', { name: 'Новый анализ', exact: true }).isDisabled(), true);
    assert.equal(writes.length, 5); assert.ok(writes.every(write => write.url.endsWith('/analyses') || write.url.endsWith(`/analyses/${fixture.continuableId}/continue`))); assert.deepEqual(errors, []);
    await fs.writeFile(path.join(fixture.output, 'browser-result.json'), JSON.stringify({ passed: true, metrics, writes, errors }, null, 2));
    console.log('PASS visible Chrome: task analysis launch/report/history/coverage, worker completion, stable selection and lost-response retry, wide/narrow typography, no task/process writes.');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
