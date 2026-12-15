const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const { chromium } = require(process.env.TODOGRAPH_PLAYWRIGHT ?? path.join(process.env.USERPROFILE, '.config/opencode/node_modules/playwright'));
(async () => {
  assert.ok(process.env.BOY_SCOUT_VERIFY_SESSION, 'Use invoke-verify.ps1.');
  const fixture = JSON.parse(await fs.readFile(process.argv[2], 'utf8'));
  const origin = new URL(fixture.url).origin;
  const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  const errors = [], writes = [], metrics = [];
  try {
    const context = await browser.newContext({ viewport: null });
    const page = await context.newPage(); page.setDefaultTimeout(25000);
    page.on('pageerror', error => errors.push(error.message));
    page.on('request', req => { if (req.method() !== 'GET') writes.push({ url: req.url(), body: req.postDataJSON() }); });
    let loseResponse = true;
    await page.route(`**/analyses/${fixture.pausedId}/enable-parallel`, async route => {
      if (!loseResponse) return route.continue(); loseResponse = false;
      const response = await route.fetch(); assert.equal(response.status(), 202); await route.abort();
    });
    await page.goto(fixture.url); await page.getByRole('tab', { name: 'Анализ', exact: true }).click();
    const pane = page.locator('app-task-analysis');
    async function select(id) {
      if (!(await pane.getByRole('heading', { name: `Анализ #${id}`, exact: true }).count())) {
        const history = pane.getByRole('button', { name: 'История и отчёты анализов', exact: false });
        if (await history.getAttribute('aria-expanded') !== 'true') await history.click();
        await pane.getByRole('button', { name: `Открыть анализ #${id}`, exact: true }).click();
      }
      await pane.getByRole('heading', { name: `Анализ #${id}`, exact: true }).waitFor();
    }
    await select(fixture.pausedId);
    await pane.getByRole('button', { name: 'Включить четыре слота', exact: true }).click();
    await pane.getByRole('alert').waitFor();
    await pane.getByRole('button', { name: 'Повторить включение четырёх слотов', exact: true }).click();
    await pane.getByText(/Активных вызовов: 0 из 4/).waitFor();
    await pane.locator('article .state[role="status"]').filter({ hasText: 'Анализ на паузе · выводы сохранены' }).waitFor();
    const controls = writes.filter(w => w.url.endsWith('/enable-parallel'));
    assert.equal(controls.length, 2); assert.equal(controls[0].body.requestId, controls[1].body.requestId);
    assert.equal(writes.filter(w => w.url.endsWith('/resume')).length, 0, 'Enabling never resumes the model');
    await select(fixture.parallelId);
    await pane.getByText(/Активных вызовов: 4 из 4/).waitFor();
    await page.waitForFunction(() => document.querySelectorAll('app-task-analysis .conclusion').length === 1);
    const release = await fetch(origin + '/fixture/range-release-later', { method: 'POST' }); assert.equal(release.status, 200);
    await page.waitForFunction(() => document.querySelectorAll('app-task-analysis .conclusion').length === 4);
    await pane.getByText(/Остальные завершённые диапазоны сохранены и не будут перечитаны/).waitFor();
    const before = await pane.locator('.conclusion .note-meta').allTextContents();
    const oldMax = Math.max(...before.map(t => Number(t.match(/#(\d+)/)[1])));
    assert.equal((await fetch(origin + '/fixture/range-release-first', { method: 'POST' })).status, 200);
    await page.waitForFunction(() => document.querySelectorAll('app-task-analysis .conclusion').length === 5);
    const after = await pane.locator('.conclusion .note-meta').allTextContents();
    assert.ok(Number(after[0].match(/#(\d+)/)[1]) < oldMax, 'Late smaller passId is fetched and displayed as newest accepted note');
    await page.reload(); await page.getByRole('tab', { name: 'Анализ', exact: true }).click(); await select(fixture.parallelId);
    await page.waitForFunction(() => document.querySelectorAll('app-task-analysis .conclusion').length === 5);
    async function measure(name) {
      const value = await pane.evaluate(el => ({ overflow: document.documentElement.scrollWidth > innerWidth,
        body: getComputedStyle(el.querySelector('.reading-progress')).fontSize,
        buttons: [...el.querySelectorAll('button')].filter(b => b.getClientRects().length).map(b => Number.parseFloat(getComputedStyle(b).fontSize)) }));
      assert.equal(value.overflow, false); assert.equal(value.body, '16px'); assert.ok(value.buttons.every(n => n >= 14)); metrics.push({ name, ...value });
      await page.screenshot({ path: path.join(fixture.output, `range-${name}.png`), fullPage: true });
    }
    await measure('wide');
    const cdp = await context.newCDPSession(page); const { windowId } = await cdp.send('Browser.getWindowForTarget');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 1000 } });
    await page.waitForFunction(() => innerWidth < 600); await measure('narrow');
    assert.deepEqual(errors, []);
    assert.equal(writes.filter(w => /\/analyses\/[0-9]+\/(resume|pause)$/.test(w.url)).length, 0);
    await fs.writeFile(path.join(fixture.output, 'range-browser-result.json'), JSON.stringify({ status: 'PASS', controls, metrics, errors,
      lateSmallerIdDelivered: true, sameIdEnableWithoutResume: true, liveModelCalls: 0 }, null, 2));
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
