// GET-only visible Chrome check of the real application. New navigation runtime is verified separately on exact-published bytes.
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const { chromium } = require(process.env.TODOGRAPH_PLAYWRIGHT ?? path.join(process.env.USERPROFILE, '.config/opencode/node_modules/playwright'));
(async () => {
  assert.ok(process.env.BOY_SCOUT_VERIFY_SESSION, 'Use invoke-verify.ps1.');
  const [url, output] = process.argv.slice(2); assert.equal(new URL(url).hostname, '127.0.0.1'); await fs.mkdir(output, { recursive: true });
  const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  const writes = [], errors = [], reads = [], metrics = [];
  try {
    const context = await browser.newContext({ viewport: null }); const page = await context.newPage(); page.setDefaultTimeout(35000);
    page.on('pageerror', e => errors.push(e.message));
    page.on('request', r => { if (r.method() === 'GET') reads.push(r.url()); else writes.push({ method: r.method(), url: r.url() }); });
    await page.goto(url); await page.getByRole('tab', { name: 'Анализ', exact: true }).click(); const pane = page.locator('app-task-analysis');
    await pane.getByRole('heading', { name: 'Анализ #7', exact: true }).waitFor();
    await pane.getByText('Переходы и длительность → вопросы агента → адресная проверка источников.', { exact: true }).waitFor();
    await pane.getByRole('button', { name: 'Открыть сохранённые результаты', exact: true }).waitFor();
    assert.equal(reads.filter(u => /\/analyses\/7\/notes/.test(u)).length, 0, 'Historical 780 notes are not auto-loaded.');
    assert.equal(await pane.getByRole('button', { name: /Продолжить|Приостановить|Включить четыре/ }).count(), 0);
    async function measure(name) {
      await pane.scrollIntoViewIfNeeded();
      const result = await pane.evaluate(el => ({ width: innerWidth, overflow: document.documentElement.scrollWidth > innerWidth,
        paragraphs: [...el.querySelectorAll('p')].filter(p => p.getClientRects().length).map(p => parseFloat(getComputedStyle(p).fontSize)),
        buttons: [...el.querySelectorAll('button')].filter(b => b.getClientRects().length).map(b => parseFloat(getComputedStyle(b).fontSize)) }));
      assert.equal(result.overflow, false); assert.ok(result.paragraphs.every(n => n >= 14)); assert.ok(result.buttons.every(n => n >= 14)); metrics.push({ name, ...result });
      await page.screenshot({ path: path.join(output, `installed-${name}.png`) });
    }
    await measure('wide');
    const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 1000 } });
    await page.waitForFunction(() => innerWidth < 600); await measure('narrow');
    await pane.getByRole('button', { name: 'Открыть сохранённые результаты', exact: true }).click();
    await page.waitForFunction(() => document.querySelectorAll('app-task-analysis .conclusion').length === 780);
    assert.equal(await pane.getByRole('button', { name: /Продолжить|Приостановить|Включить четыре/ }).count(), 0);
    assert.deepEqual(writes, []); assert.deepEqual(errors, []);
    const health = await context.request.get(new URL('/api/health', url).href); assert.equal(health.status(), 200);
    await fs.writeFile(path.join(output, 'installed-browser-result.json'), JSON.stringify({ status: 'PASS', archivedNotes: 780, lazyArchive: true,
      metrics, writes, errors, liveModelCalls: 0, liveNavigationStarted: false }, null, 2));
  } finally { await browser.close(); }
})().catch(e => { console.error(e); process.exitCode = 1; });
