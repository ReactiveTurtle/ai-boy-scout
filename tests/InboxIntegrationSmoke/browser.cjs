const assert = require('node:assert/strict');
const path = require('node:path');
const fs = require('node:fs');
const { chromium } = require(process.argv[2]);

(async () => {
  const [base, output, id, title, sessionId] = process.argv.slice(3);
  const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  try {
    const context = await browser.newContext({ viewport: null });
    const page = await context.newPage();
    const errors = []; page.on('pageerror', e => errors.push(e.message));
    await page.goto(new URL('/inbox', base).href);
    const notification = page.locator('app-inbox-card').filter({ has: page.getByRole('heading', { name: title, exact: true }) });
    await notification.getByRole('button', { name: 'Отметить прочитанным', exact: true }).waitFor();
    assert.ok((await notification.innerText()).includes('<script>Текст, не исполняемый HTML.</script>'));
    assert.equal(await notification.locator('script').count(), 0);
    const cdp = await context.newCDPSession(page);
    const { windowId } = await cdp.send('Browser.getWindowForTarget');
    const evidence = [];
    for (const mode of ['wide', 'narrow']) {
      if (mode === 'narrow') {
        await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
        await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 600, height: 1000 } });
        await page.waitForFunction(() => innerWidth <= 640);
      }
      const layout = await notification.evaluate(node => ({ overflow: node.scrollWidth > node.clientWidth + 1,
        right: node.getBoundingClientRect().right, width: innerWidth,
        messageSize: getComputedStyle(node.querySelector('.notification-message')).fontSize,
        controls: [...node.querySelectorAll('button')].map(button => parseFloat(getComputedStyle(button).fontSize)) }));
      assert.equal(layout.overflow, false); assert.ok(layout.right <= layout.width + 1);
      assert.equal(layout.messageSize, '16px'); assert.ok(layout.controls.every(size => size >= 14));
      evidence.push({ mode, ...layout });
      await page.screenshot({ path: path.join(output, `inbox-${mode}.png`), fullPage: true });
    }
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
    await notification.getByRole('button', { name: 'Отметить прочитанным', exact: true }).click();
    await notification.waitFor({ state: 'hidden' });
    await page.getByRole('button', { name: /^Завершённые/ }).click();
    await notification.getByText('Прочитано', { exact: true }).waitFor();
    await page.reload();
    await page.getByRole('button', { name: /^Завершённые/ }).click();
    await notification.getByText('Прочитано', { exact: true }).waitFor();
    const stored = await (await page.request.get(new URL(`/api/inbox/notifications/${id}`, base).href)).json();
    assert.ok(stored.readAt);
    await page.getByRole('button', { name: /^Требуют внимания/ }).click();
    // Locate and reject ONLY this test session, never another live user's request.
    const feed = await (await page.request.get(new URL('/api/inbox/entries', base).href)).json();
    const own = feed.items.find(item => item.kind === 'Permission' && item.sessionId === sessionId);
    assert.ok(own);
    const permission = page.locator('app-inbox-card').filter({ has: page.getByRole('heading', { name: own.sessionTitle, exact: true }) });
    await permission.getByText('Read harmless fixture instructions; do not grant automatically', { exact: true }).waitFor();
    await permission.getByRole('button', { name: 'Отклонить', exact: true }).click();
    await permission.waitFor({ state: 'hidden' });
    assert.deepEqual(errors, []);
    fs.writeFileSync(path.join(output, 'browser-result.json'), JSON.stringify({ status: 'PASS', evidence, errors }, null, 2));
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
