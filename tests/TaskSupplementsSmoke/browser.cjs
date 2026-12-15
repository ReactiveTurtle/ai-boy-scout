const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const { chromium } = require(process.env.TODOGRAPH_PLAYWRIGHT ?? path.join(require('node:os').homedir(), '.config', 'opencode', 'node_modules', 'playwright'));

(async () => {
  const fixture = JSON.parse(await fs.readFile(process.argv[2], 'utf8'));
  const png = Buffer.from(await fs.readFile('tests/Fixtures/reply-image.png.base64', 'utf8'), 'base64');
  const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  const errors = [], writes = [], metrics = [];
  let page;
  try {
    const context = await browser.newContext({ viewport: null });
    page = await context.newPage();
    const taskUrl = new URL(fixture.url);
    const runUrl = taskUrl.origin + '/api' + taskUrl.pathname + '/process-run';
    const originalRun = await (await fetch(runUrl)).json();
    page.on('pageerror', error => errors.push(error.message));
    page.on('request', request => {
      if (request.method() === 'GET') return;
      const content = request.postData() ?? '';
      const payload = content.match(/name="payload"\r\n\r\n(\{[^\r\n]*\})/);
      writes.push({ url: request.url(), body: payload ? JSON.parse(payload[1]) : request.postDataJSON() });
    });
    await page.goto(fixture.url);
    const pane = page.locator('app-task-supplements');
    await pane.getByRole('heading', { name: 'Координатор задачи' }).waitFor();
    assert.equal(await pane.evaluate(e => e.closest('[role=tabpanel]').id), 'task-progress-panel');
    assert.equal(await page.locator('#task-progress-tab').getAttribute('aria-selected'), 'true');
    assert.match(await page.locator('#task-progress-tab').innerText(), /Диалог/);
    const input = pane.getByRole('textbox', { name: 'Сообщение координатору' });
    await input.waitFor();
    assert.equal(await pane.locator('#task-supplement-form textarea').count(), 1, 'Composer is present without opening a form');
    assert.equal(await input.evaluate(e => getComputedStyle(e).fontSize), '16px');
    const send = pane.locator('#task-supplement-form button[type="submit"]');
    const initialHeight = await pane.evaluate(e => e.getBoundingClientRect().height);
    assert.equal(await send.isDisabled(), true);
    const legacyMessage = pane.locator('.exchange').filter({ hasText: 'Старое служебное обращение: источник раньше не сохранялся.' });
    assert.equal(await legacyMessage.locator('.input-message .message-heading strong').innerText(), 'Обращение · источник не указан');
    assert.equal(await legacyMessage.locator('.user-message').count(), 0, 'Legacy text is not visually or verbally attributed to the user');
    const agentMessage = pane.locator('.exchange').filter({ hasText: 'Агентский пересказ по поручению, а не слова пользователя.' });
    assert.equal(await agentMessage.locator('.input-message .message-heading strong').innerText(), 'Сообщение агента');
    assert.equal(await agentMessage.locator('.user-message').count(), 0);
    const text = 'Уточнение с первой вкладки: сохранить текущий вопрос и уже выполненную работу. Длинная русская подпись должна переноситься без обрезания, это не approval.';
    await input.fill(text);
    await send.click();
    await pane.getByRole('status').filter({ hasText: /Сообщение сохранено/ }).waitFor({ state: 'attached' });
    assert.equal(await input.isEnabled(), true, 'Next thought does not need reopening the composer');
    assert.equal(await input.inputValue(), '');
    await pane.locator('.exchange').filter({ hasText: text }).locator('.delivery.pending').waitFor();
    const nextThought = 'И ещё мысль, пока координатор разбирает предыдущую: сохранить реальный вопрос без автоматического согласования.';
    await input.fill(nextThought);
    await input.press('Control+Enter');
    await pane.getByRole('status').filter({ hasText: /Сообщение сохранено/ }).waitFor({ state: 'attached' });
    await pane.locator('.exchange').filter({ hasText: nextThought }).filter({ hasText: 'Учтено для продолжения' }).waitFor({ timeout: 20000 });
    await pane.locator('.exchange').filter({ hasText: text }).filter({ hasText: 'Учтено для продолжения' }).waitFor({ timeout: 20000 });
    assert.equal(writes.length, 2);
    assert.ok(writes[0].url.endsWith('/supplements'));
    assert.equal(writes[0].body.text, text);
    assert.equal(writes[0].body.source, 'TaskChat', 'Only the direct composer declares its actual input origin');
    // The real server accepts this message, but its HTTP response is lost. Retry must reuse requestId.
    const lostText = 'Повтор после потерянного HTTP-ответа не должен создавать второе дополнение';
    await input.fill(lostText);
    const composer = pane.locator('#task-supplement-form');
    await composer.locator('input[type=file]').setInputFiles({ name: 'supplement.png', mimeType: 'image/png', buffer: png });
    await composer.locator('figure img').evaluate(img => img.decode());
    let acknowledge, releaseLoss;
    const accepted = new Promise(resolve => { acknowledge = resolve; });
    const release = new Promise(resolve => { releaseLoss = resolve; });
    let drop = true;
    await page.route('**/supplements', async route => {
      if (route.request().method() === 'POST' && drop) {
        drop = false;
        const saved = await route.fetch();
        assert.equal(saved.status(), 202);
        acknowledge();
        await release;
        return route.abort();
      }
      return route.continue();
    });
    await send.click();
    await accepted;
    // Server acceptance may precede Angular's next render. The held HTTP response
    // keeps this state stable; wait for DOM synchronization rather than sample it once.
    await composer.locator('button[type="submit"]:disabled').waitFor();
    await composer.locator('#coordinator-message:disabled').waitFor();
    assert.equal(await send.isDisabled(), true);
    assert.equal(await input.isDisabled(), true);
    await pane.locator('.exchange').filter({ hasText: lostText }).waitFor({ timeout: 15000 });
    assert.equal(await pane.locator('.user-message .message-text').filter({ hasText: lostText }).count(), 1, 'Saved response and optimistic message never duplicate one request');
    const countWhileSending = writes.length;
    await send.evaluate(e => e.click());
    assert.equal(writes.length, countWhileSending);
    releaseLoss();
    await pane.locator('.error[role="alert"]').waitFor();
    assert.equal(await input.inputValue(), lostText);
    assert.equal(await composer.locator('figure img').count(), 1);
    await send.click();
    await pane.getByRole('status').filter({ hasText: /Сообщение сохранено/ }).waitFor({ state: 'attached' });
    assert.equal(writes.length, 4);
    assert.equal(writes[2].body.requestId, writes[3].body.requestId);
    const savedMessages = await (await fetch(taskUrl.origin + '/api' + taskUrl.pathname + '/supplements')).json();
    const saved = savedMessages.items.filter(item => item.text === lostText);
    assert.equal(saved.length, 1);
    assert.equal(saved[0].images.length, 1);
    const savedImage = await fetch(taskUrl.origin + '/api' + taskUrl.pathname + `/supplements/${saved[0].id}/images/${saved[0].images[0].id}`);
    assert.deepEqual(Buffer.from(await savedImage.arrayBuffer()), png);
    await page.unroute('**/supplements');
    await page.reload();
    await pane.locator('.exchange').filter({ hasText: text }).waitFor();
    assert.equal(await pane.locator('.exchange').filter({ hasText: text }).locator('.input-message .message-heading strong').innerText(), 'Вы', 'Direct input keeps its source after reload');
    assert.equal(await legacyMessage.locator('.user-message').count(), 0, 'Reload never upgrades unknown authorship into You');
    const recordedImage = pane.locator('.exchange').filter({ hasText: lostText }).getByRole('button', { name: 'Открыть изображение «supplement.png»' });
    await recordedImage.click();
    await page.getByRole('dialog', { name: 'Просмотр изображений' }).getByRole('img').evaluate(img => img.decode());
    await page.keyboard.press('Escape');
    const afterRun = await (await fetch(runUrl)).json();
    assert.equal(afterRun.status, originalRun.status);
    assert.equal(afterRun.pendingInteractionId, originalRun.pendingInteractionId);
    assert.equal(afterRun.currentUserPrompt, originalRun.currentUserPrompt);
    await input.fill('Несохранённый черновик остаётся при переключении вкладки');
    await page.getByRole('tab', { name: 'Артефакты', exact: true }).click();
    await pane.waitFor({ state: 'hidden' });
    assert.equal(await pane.isVisible(), false, 'Submission must NOT be in artifacts');
    assert.equal(await page.locator('#task-artifacts-panel app-task-supplements').count(), 0);
    await page.locator('#task-progress-tab').click();
    await pane.waitFor({ state: 'visible' });
    assert.equal(await input.inputValue(), 'Несохранённый черновик остаётся при переключении вкладки');
    const labels = await pane.locator('.user-message .message-text').allTextContents();
    assert(labels.indexOf(text) < labels.indexOf(lostText), 'Conversation is chronological');
    assert.equal(await page.locator('.workspace-tools').evaluate(e => e.open), false);
    assert.equal(await page.locator('.execution-details').evaluate(e => e.open), false);
    assert.equal(await page.locator('app-stage-interaction').isVisible(), true, 'Required acceptance remains visible outside technical disclosures');
    assert.equal(await page.locator('app-stage-interaction').evaluate(e => !!e.closest('.transcript')), true, 'Approval is an addressed question INSIDE the chat, not a sidebar or technical drawer');
    assert.equal(await page.locator('app-stage-interaction').count(), 1, 'Do not mount a second approval form');
    assert(Math.abs(await pane.evaluate(e => e.getBoundingClientRect().height) - initialHeight) < 2, 'Messages, replies and images must not grow the chat frame');
    const stream = pane.getByRole('region', { name: 'Переписка с координатором', exact: true });
    assert.match(await pane.locator('.run-card-heading').innerText(), /Текущий этап/);
    await stream.evaluate(e => { e.scrollTop = 0; });
    const latest = pane.getByRole('button', { name: 'К последним сообщениям ↓', exact: true });
    await latest.waitFor();
    await latest.click();
    assert.equal(await stream.evaluate(e => e.scrollHeight - e.scrollTop - e.clientHeight < 4), true);
    await page.getByRole('button', { name: 'Написать координатору', exact: true }).click();
    await page.waitForFunction(() => document.activeElement?.closest('#task-supplement-form'));
    const cdp = await context.newCDPSession(page);
    const { windowId } = await cdp.send('Browser.getWindowForTarget');
    for (const size of ['maximized', 500]) {
      if (size === 500) {
        await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
        await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 500, height: 1000 } });
      }
      await pane.scrollIntoViewIfNeeded();
      const region = await stream.boundingBox();
      await stream.evaluate(e => { e.scrollTop = 0; });
      await page.mouse.move(region.x + region.width / 2, region.y + Math.min(80, region.height / 2));
      const outerTop = await page.locator('.page-host').evaluate(e => e.scrollTop);
      await page.mouse.wheel(0, 400);
      await page.waitForFunction(() => document.querySelector('.transcript').scrollTop > 0);
      assert.equal(await page.locator('.page-host').evaluate(e => e.scrollTop), outerTop, 'Wheel must scroll only the message feed');
      assert(await pane.locator('.run-card-heading').evaluate(e => {
        const stage = e.getBoundingClientRect(), frame = e.closest('app-task-supplements').getBoundingClientRect();
        return stage.top >= frame.top && stage.bottom <= frame.bottom;
      }), 'Current stage remains visible while messages scroll');
      const metric = await pane.evaluate(e => ({
        windowWidth: innerWidth, pageWidth: document.documentElement.scrollWidth,
        width: e.getBoundingClientRect().width,
        frameBottom: e.getBoundingClientRect().bottom, workspaceBottom: e.closest('.page-host').getBoundingClientRect().bottom,
        composerBottom: e.querySelector('.composer').getBoundingClientRect().bottom,
        clipped: [...e.querySelectorAll('p,h3,button,textarea,label,time')].filter(x => !x.classList.contains('sr-only') && x.clientWidth && x.scrollWidth > x.clientWidth + 2).map(x => x.tagName),
        textareaFont: getComputedStyle(e.querySelector('#coordinator-message')).fontSize,
        buttonFonts: [...e.querySelectorAll('button')].map(x => getComputedStyle(x).fontSize),
      }));
      metrics.push(metric);
      assert.ok(metric.pageWidth <= metric.windowWidth);
      assert.deepEqual(metric.clipped, []);
      assert.equal(metric.textareaFont, '16px');
      assert(metric.frameBottom <= metric.workspaceBottom + 1, 'Chat stops at the available workspace boundary');
      assert(metric.composerBottom <= metric.workspaceBottom + 1, 'Composer stays in view below the internally scrolling messages');
      assert.ok(metric.buttonFonts.every(size => parseFloat(size) >= 14));
      await pane.screenshot({ path: path.join(fixture.output, `supplements-${size}.png`) });
      await page.screenshot({ path: path.join(fixture.output, `task-chat-${size}.png`), fullPage: true });
    }
    assert.deepEqual(errors, []);
    assert.equal(writes.length, 4, 'Two thoughts plus a lost-response/retry pair, no approval/user-response/refresh/stop/artifact writes');
    assert.ok(writes.every(write => write.url.endsWith('/supplements')));
    await fs.writeFile(path.join(fixture.output, 'browser-result.json'), JSON.stringify({ passed: true, metrics, writes, errors }, null, 2));
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
    console.log('PASS visible Chrome: chat-first page, persistent composer, real message -> coordinator reply, chronological history/reload, lost-response idempotence/images, approval preserved, wide/narrow layout and typography; no unrelated writes.');
  } catch (error) {
    if (page) {
      await page.screenshot({ path: path.join(fixture.output, 'chat-failure.png'), fullPage: true }).catch(() => {});
      await fs.writeFile(path.join(fixture.output, 'chat-failure.txt'), `${error.stack}\n\n${await page.locator('app-task-progress-page').innerText().catch(() => '')}`).catch(() => {});
    }
    throw error;
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
