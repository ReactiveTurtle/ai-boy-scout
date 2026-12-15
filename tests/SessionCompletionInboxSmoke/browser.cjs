const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { chromium } = require(process.argv[2]);

(async () => {
  const [base, output, sessionId] = process.argv.slice(3);
  const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  try {
    const context = await browser.newContext({ viewport: null });
    const page = await context.newPage();
    const errors = []; page.on('pageerror', error => errors.push(error.message));
    await page.goto(new URL('/inbox', base).href);
    const first = page.locator('app-inbox-card').filter({ has: page.getByText('INBOX_USER_SESSION_COMPLETED', { exact: true }) });
    await first.getByRole('button', { name: 'Ответить', exact: true }).click();
    const reply = 'Do not call tools or access files. Reply with exactly this plain text: INBOX_USER_SESSION_REPLIED';
    await first.getByRole('textbox', { name: 'Сообщение в эту сессию' }).fill(reply);
    // A normal Inbox refresh must not replace a human's draft or remount the form.
    await page.getByRole('button', { name: 'Обновить', exact: true }).click();
    await first.getByRole('textbox', { name: 'Сообщение в эту сессию' }).waitFor();
    assert.equal(await first.getByRole('textbox', { name: 'Сообщение в эту сессию' }).inputValue(), reply);
    const cdp = await context.newCDPSession(page);
    const { windowId } = await cdp.send('Browser.getWindowForTarget');
    const evidence = [];
    for (const mode of ['wide', 'narrow']) {
      if (mode === 'narrow') {
        await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
        await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 600, height: 1000 } });
        await page.waitForFunction(() => innerWidth <= 640);
      }
      const layout = await first.evaluate(node => ({ overflow: node.scrollWidth > node.clientWidth + 1,
        right: node.getBoundingClientRect().right, width: innerWidth,
        messageSize: getComputedStyle(node.querySelector('.notification-message')).fontSize,
        inputSize: getComputedStyle(node.querySelector('textarea')).fontSize,
        controls: [...node.querySelectorAll('button')].map(button => parseFloat(getComputedStyle(button).fontSize)) }));
      assert.equal(layout.overflow, false); assert.ok(layout.right <= layout.width + 1);
      assert.equal(layout.messageSize, '16px'); assert.equal(layout.inputSize, '16px');
      assert.ok(layout.controls.every(size => size >= 14)); evidence.push({ mode, ...layout });
      await page.screenshot({ path: path.join(output, `session-completion-${mode}.png`), fullPage: true });
    }
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
    await first.getByRole('button', { name: 'Отправить в сессию', exact: true }).click();
    const next = page.locator('app-inbox-card').filter({ has: page.getByText('INBOX_USER_SESSION_REPLIED', { exact: true }) });
    await next.getByRole('button', { name: 'Ответить', exact: true }).waitFor({ timeout: 90000 });
    const feed = await (await page.request.get(new URL('/api/inbox/entries', base).href)).json();
    const own = feed.items.filter(item => item.sessionId === sessionId && item.sessionCompletion);
    assert.equal(own.length, 2);
    const sent = own.find(item => item.sessionCompletion.replyStatus === 'Sent');
    assert.ok(sent.notification.readAt); assert.equal(sent.sessionCompletion.replyText, reply);
    await next.getByRole('button', { name: 'Отметить прочитанным', exact: true }).click();
    await page.getByRole('button', { name: /^Завершённые/ }).click();
    await first.getByText('Ответ отправлен в исходную сессию. Новый итог появится во Входящих.', { exact: true }).waitFor();
    await page.reload(); await page.getByRole('button', { name: /^Завершённые/ }).click();
    await first.getByText('Ответ отправлен в исходную сессию. Новый итог появится во Входящих.', { exact: true }).waitFor();
    assert.equal(await first.getByRole('button', { name: 'Ответить', exact: true }).count(), 0);
    await page.screenshot({ path: path.join(output, 'session-completion-replied.png'), fullPage: true });
    assert.deepEqual(errors, []);
    fs.writeFileSync(path.join(output, 'browser-result.json'), JSON.stringify({ status: 'PASS', sessionId, evidence, errors }, null, 2));
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
