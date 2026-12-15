const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const { chromium } = require(process.env.TODOGRAPH_PLAYWRIGHT ?? path.join(process.env.USERPROFILE, '.config/opencode/node_modules/playwright'));

(async () => {
  if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
  const fixture = JSON.parse(await fs.readFile(process.argv[2], 'utf8'));
  const url = new URL(fixture.url), api = url.origin + '/api' + url.pathname;
  const before = await (await fetch(api + '/process-run')).json();
  const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  const writes = [], errors = [], metrics = [];
  let page;
  try {
    const context = await browser.newContext({ viewport: null });
    page = await context.newPage(); page.setDefaultTimeout(20000);
    page.on('pageerror', error => errors.push(error.message));
    page.on('request', request => {
      if (request.method() === 'GET') return;
      const payload = request.postData()?.match(/name="payload"\r\n\r\n(\{[^\r\n]*\})/);
      writes.push({ url: request.url(), body: payload ? JSON.parse(payload[1]) : request.postDataJSON() });
    });
    let failNotes = true;
    let holdTail = true, tailSeen, releaseTail;
    const tailEntered = new Promise(resolve => { tailSeen = resolve; });
    const tailReleased = new Promise(resolve => { releaseTail = resolve; });
    await page.route(`**/analyses/${fixture.analysisId}/notes*`, async route => {
      if (failNotes) { failNotes = false; return route.abort(); }
      if (holdTail && route.request().url().includes('?after=')) {
        holdTail = false; const response = await route.fetch(); tailSeen(); await tailReleased; return route.fulfill({ response });
      }
      return route.continue();
    });
    await page.goto(fixture.url);
    await page.getByRole('tab', { name: 'Анализ', exact: true }).click();
    const pane = page.locator('app-task-analysis');
    const history = pane.getByRole('button', { name: 'История и отчёты анализов' });
    assert.equal(await history.getAttribute('aria-expanded'), 'false', 'Selected analysis is independent of history disclosure');
    const progress = pane.getByRole('region', { name: 'Прогресс накопительного анализа' });
    await progress.getByText(/Обработано .* символов/).waitFor();
    const notesTab = pane.getByRole('tab', { name: /^Выводы/ });
    const reportTab = pane.getByRole('tab', { name: 'Итоговый отчёт', exact: true });
    const materialsTab = pane.getByRole('tab', { name: /^Материалы/ });
    assert.equal(await notesTab.getAttribute('aria-selected'), 'true');
    await pane.getByRole('button', { name: 'Повторить загрузку выводов', exact: true }).click();
    // A delayed tail from an earlier visit must not become the head after A -> B -> A navigation.
     await tailEntered; await history.click();
     while (await pane.getByRole('button', { name: `Открыть анализ #${fixture.completedId}`, exact: true }).count() === 0) {
       const previousCount = await pane.locator('.history-entry').count();
       await pane.getByRole('button', { name: 'Показать прежние анализы', exact: true }).click();
       await page.waitForFunction(count => document.querySelectorAll('app-task-analysis .history-entry').length > count, previousCount);
     }
    await pane.getByRole('button', { name: `Открыть анализ #${fixture.completedId}`, exact: true }).click();
    await pane.getByRole('heading', { name: `Анализ #${fixture.completedId}`, exact: true }).waitFor();
    await pane.getByRole('button', { name: `Открыть анализ #${fixture.analysisId}`, exact: true }).click();
    await pane.getByRole('heading', { name: `Анализ #${fixture.analysisId}`, exact: true }).waitFor();
    await history.click(); releaseTail();
    await page.waitForFunction(count => document.querySelectorAll('app-task-analysis .conclusion').length === count, fixture.initialNotes);
    await pane.getByText(`Новых выводов: ${fixture.initialNotes - 25} · Из прошлого анализа: 24 · Обобщений: 1`, { exact: true }).waitFor();
    await progress.getByText('Объём структурной очереди', { exact: true }).waitFor();
    await progress.getByText('Межфайловые повторы объединены · пакеты до 96 тыс. символов.', { exact: true }).waitFor();
    await progress.locator('.eta-value').filter({ hasText: /^Примерно/ }).waitFor();
    await progress.getByText('Оценка чтения и обобщения всех выводов. Время ручных пауз не включено.', { exact: true }).waitFor();
    const cards = pane.locator('.conclusion');
    const ids = await cards.locator('.note-meta').allTextContents();
    assert.ok(Number(ids[0].match(/#(\d+)/)[1]) > Number(ids.at(-1).match(/#(\d+)/)[1]), 'Newest conclusions are first across all API pages');
    const firstToggle = cards.first().getByRole('button');
    await firstToggle.click();
    const openedId = await firstToggle.getAttribute('aria-controls');
    await pane.locator(`#${openedId}`).getByText('Источники и границы пакета', { exact: true }).click();
    assert.equal(await pane.getByRole('heading', { name: 'Черновик накопительного анализа', exact: true }).count(), 0);
    await reportTab.click();
    await pane.getByRole('heading', { name: 'Итоговый отчёт ещё не готов', exact: true }).waitFor();
    await materialsTab.click();
    await pane.getByRole('heading', { name: /Ограничения источников/ }).waitFor();
    assert.ok(await pane.locator('.gaps > li').count() > 0);
    await notesTab.click();
    assert.equal(await pane.locator(`[aria-controls="${openedId}"]`).getAttribute('aria-expanded'), 'true', 'Switching content preserves the open conclusion');
    await notesTab.focus(); await notesTab.press('ArrowRight');
    await pane.locator('#analysis-report-tab[aria-selected="true"]').waitFor();
    await reportTab.press('End'); await pane.locator('#analysis-materials-tab[aria-selected="true"]').waitFor();
    await materialsTab.press('Home'); await pane.locator('#analysis-notes-tab[aria-selected="true"]').waitFor();
    let loseResponse = true;
    await page.route(`**/analyses/${fixture.analysisId}/resume`, async route => {
      if (!loseResponse) return route.continue();
      loseResponse = false; const response = await route.fetch(); assert.equal(response.status(), 202); await route.abort();
    });
    await progress.getByRole('button', { name: 'Продолжить накопительный разбор', exact: true }).click();
    await pane.getByRole('alert').waitFor();
    await progress.getByRole('button', { name: 'Повторить продолжение разбора', exact: true }).click();
    await progress.getByRole('button', { name: 'Приостановить анализ', exact: true }).waitFor();
    assert.equal(writes[0].body.requestId, writes[1].body.requestId, 'Resume retry preserves identity');
    await fetch(url.origin + '/fixture/cumulative-entered');
    const running = await (await fetch(api + '/analyses/' + fixture.analysisId)).json();
    await page.waitForFunction(revision => Number(document.querySelector('app-task-analysis .analysis-detail')?.dataset.revision) === revision, running.analysis.revision);
    await progress.getByRole('button', { name: 'Приостановить анализ', exact: true }).click();
    await progress.getByText('Анализ приостановлен пользователем.', { exact: true }).waitFor();
    await fetch(url.origin + '/fixture/cumulative-release', { method: 'POST' });
    await progress.getByRole('button', { name: 'Продолжить накопительный разбор', exact: true }).click();
    await progress.getByRole('button', { name: new RegExp(`Сохранено заключений: ${fixture.initialNotes + 1}`) }).waitFor();
    await page.waitForFunction(count => document.querySelectorAll('app-task-analysis .conclusion').length === count, fixture.initialNotes + 1);
    assert.equal(await pane.locator(`[aria-controls="${openedId}"]`).getAttribute('aria-expanded'), 'true', 'New notes do not replace the reader selection');
    assert.equal(await notesTab.getAttribute('aria-selected'), 'true');
    // Selected report remains visible with history closed; completed and legacy reports still render.
    await history.click();
    await pane.getByRole('button', { name: `Открыть анализ #${fixture.completedId}`, exact: true }).click();
    await reportTab.click();
    await pane.locator('#analysis-report-panel app-markdown').waitFor();
    await history.click();
    await pane.locator('#analysis-report-panel app-markdown').waitFor();
    await history.click();
    await pane.getByRole('button', { name: `Открыть анализ #${fixture.legacyId}`, exact: true }).click();
    await pane.getByRole('tab', { name: 'Отчёт', exact: true }).waitFor();
    await pane.getByText('Immutable legacy report', { exact: true }).waitFor();
    await pane.getByRole('button', { name: `Открыть анализ #${fixture.analysisId}`, exact: true }).click();
    await history.click();
    await page.reload(); await page.getByRole('tab', { name: 'Анализ', exact: true }).click();
    await progress.getByRole('button', { name: new RegExp(`Сохранено заключений: ${fixture.initialNotes + 1}`) }).waitFor();
    await page.waitForFunction(count => document.querySelectorAll('app-task-analysis .conclusion').length === count, fixture.initialNotes + 1);
    await cards.first().getByRole('button').click();
    const cdp = await context.newCDPSession(page); const { windowId } = await cdp.send('Browser.getWindowForTarget');
    for (const size of ['maximized', 500]) {
      if (size === 500) {
        await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
        await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 500, height: 1000 } });
      }
      await pane.locator('.detail-heading').scrollIntoViewIfNeeded();
      const measured = await pane.evaluate(e => ({ width: innerWidth, pageWidth: document.documentElement.scrollWidth,
        clipped: [...e.querySelectorAll('h2,h3,h4,p,button,summary')].filter(x => x.clientWidth && x.scrollWidth > x.clientWidth + 2).map(x => x.tagName),
        buttons: [...e.querySelectorAll('button')].filter(x => x.clientWidth).map(x => getComputedStyle(x).fontSize),
        body: [...e.querySelectorAll('.reading-progress,app-markdown p,.note-preview')].filter(x => x.clientWidth).map(x => getComputedStyle(x).fontSize) }));
      metrics.push(measured); assert.ok(measured.pageWidth <= measured.width); assert.deepEqual(measured.clipped, []);
      assert.ok(measured.buttons.every(x => parseFloat(x) >= 14)); assert.ok(measured.body.every(x => x === '16px'));
      await page.screenshot({ path: path.join(fixture.output, `cumulative-analysis-${size}.png`) });
      await notesTab.evaluate(element => element.scrollIntoView({ block: 'start' }));
      await page.screenshot({ path: path.join(fixture.output, `conclusions-first-${size}.png`) });
    }
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
    assert.equal(writes.length, 4); assert.ok(writes.every(x => /\/analyses\/\d+\/(pause|resume)$/.test(x.url)));
    // Opening the optional composer is not a POST. A lost accepted request retains its comment and identity.
    await pane.getByRole('button', { name: 'Новый анализ', exact: true }).click();
    assert.equal(writes.length, 4);
    await pane.getByLabel('На что обратить внимание', { exact: false }).fill('Фокус нового анализа: проверить сохранение комментария без изменения решений задачи.');
    let dropNew = true;
    await page.route('**/analyses', async route => {
      if (route.request().method() === 'POST' && dropNew) {
        dropNew = false; const response = await route.fetch(); assert.equal(response.status(), 202); return route.abort();
      }
      return route.continue();
    });
    await pane.getByRole('button', { name: 'Запустить анализ', exact: true }).click();
    await pane.getByRole('button', { name: 'Повторить запрос анализа', exact: true }).click();
    const newAnalysis = (await (await fetch(api + '/analyses')).json()).items.find(x => x.requestId === writes[4].body.requestId);
    assert.ok(newAnalysis);
    await pane.getByRole('heading', { name: `Анализ #${newAnalysis.id}`, exact: true }).waitFor();
    await progress.locator('.eta-value').filter({ hasText: 'Пока недостаточно измерений скорости' }).waitFor();
    assert.deepEqual(writes[4].body, writes[5].body);
    const after = await (await fetch(api + '/process-run')).json();
    assert.equal(after.status, before.status); assert.equal(after.pendingInteractionId, before.pendingInteractionId);
    assert.equal(after.currentUserPrompt, before.currentUserPrompt);
    assert.equal(writes.length, 6); assert.ok(writes.slice(4).every(x => x.url.endsWith('/analyses'))); assert.deepEqual(errors, []);
    await fs.writeFile(path.join(fixture.output, 'cumulative-browser-result.json'), JSON.stringify({ status: 'PASS', writes, metrics, errors,
      conclusionsFirst: true, pagedNotes: fixture.initialNotes, preservedSelection: true, legacyAndFinalReports: true }, null, 2));
    console.log('PASS visible Chrome: conclusions-first tabs, paginated notes/newest first, preserved reader, legacy/final reports, pause/resume/retry and responsive typography.');
  } catch (error) {
    if (page) {
      await fs.writeFile(path.join(fixture.output, 'cumulative-browser-failure.txt'), `${error.stack}\n${await page.locator('body').innerText()}`);
      await page.screenshot({ path: path.join(fixture.output, 'cumulative-browser-failure.png') });
    }
    throw error;
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
