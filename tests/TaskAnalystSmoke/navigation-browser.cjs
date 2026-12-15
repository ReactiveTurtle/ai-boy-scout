const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const { chromium } = require(process.env.TODOGRAPH_PLAYWRIGHT ?? path.join(process.env.USERPROFILE, '.config/opencode/node_modules/playwright'));
(async () => {
  assert.ok(process.env.BOY_SCOUT_VERIFY_SESSION, 'Use invoke-verify.ps1.');
  const fixture = JSON.parse(await fs.readFile(process.argv[2], 'utf8'));
  const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  const errors = [], writes = [], reads = [], metrics = [];
  try {
    const context = await browser.newContext({ viewport: null }); const page = await context.newPage(); page.setDefaultTimeout(25000);
    page.on('pageerror', e => errors.push(e.message));
    page.on('request', req => { if (req.method() === 'GET') reads.push(req.url()); else writes.push({ url: req.url(), body: req.postDataJSON() }); });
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
    await select(fixture.completedId);
    await pane.getByRole('heading', { name: 'Итоговый отчёт', exact: true }).waitFor();
    assert.equal(await pane.locator('.report-body').count(), 1);
    assert.equal(reads.filter(u => /\/navigation\/history\//.test(u)).length, 0, 'Timeline stays lazy.');
    await pane.getByRole('button', { name: 'Переходы и длительность этапов', exact: false }).click();
    await page.waitForFunction(() => document.querySelectorAll('app-task-analysis .transition-list > li').length === 16);
    assert.deepEqual(await pane.locator('.transition-list > li').first().locator('dd').allTextContents(), ['30 с', '20 с', '10 с']);
    await pane.getByText('Неизвестно', { exact: true }).first().waitFor();
    await pane.getByRole('button', { name: 'Следующие переходы', exact: true }).click();
    await page.waitForFunction(() => document.querySelectorAll('app-task-analysis .transition-list > li').length === 20);
    const link = await pane.getByRole('link', { name: 'Материалы этого исполнения', exact: false }).first().getAttribute('href');
    const response = await context.request.get(new URL(link, fixture.url).href); assert.equal(response.status(), 200);
    assert.ok((await response.json()).links.some(l => l.includes('/definitions/')));
    await pane.locator('summary').filter({ hasText: 'Открытые агентом источники' }).click();
    assert.ok(await pane.locator('details a[href*="/navigation/"]').count() > 0);
    async function measure(name) {
      const value = await pane.evaluate(el => ({ width: innerWidth, overflow: document.documentElement.scrollWidth > innerWidth,
        body: getComputedStyle(el.querySelector('.navigation-progress p')).fontSize,
        buttons: [...el.querySelectorAll('button')].filter(b => b.getClientRects().length).map(b => parseFloat(getComputedStyle(b).fontSize)) }));
      assert.equal(value.overflow, false); assert.equal(value.body, '16px'); assert.ok(value.buttons.every(n => n >= 14)); metrics.push({ name, ...value });
      await page.screenshot({ path: path.join(fixture.output, `navigation-${name}.png`), fullPage: true });
    }
    await measure('wide');
    const cdp = await context.newCDPSession(page); const { windowId } = await cdp.send('Browser.getWindowForTarget');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 1000 } });
    await page.waitForFunction(() => innerWidth < 600); await measure('narrow');
    await select(fixture.archiveId);
    assert.equal(reads.filter(u => u.includes(`/analyses/${fixture.archiveId}/notes`)).length, 0, '780 old notes not fetched automatically.');
    assert.equal(await pane.getByRole('button', { name: /Продолжить|Приостановить|четыре слота/ }).count(), 0);
    let releaseNotes; const notesGate = new Promise(resolve => { releaseNotes = resolve; }); let held = false;
    await page.route(`**/analyses/${fixture.archiveId}/notes*`, async route => {
      if (!held) { held = true; await notesGate; } await route.continue();
    });
    const notesRequested = page.waitForRequest(r => r.url().includes(`/analyses/${fixture.archiveId}/notes`));
    await pane.getByRole('button', { name: 'Открыть сохранённые результаты', exact: true }).click(); await notesRequested;
    await select(fixture.secondaryArchiveId);
    const notesResponded = page.waitForResponse(r => r.url().includes(`/analyses/${fixture.archiveId}/notes`)); releaseNotes();
    await (await notesResponded).finished(); await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
    assert.equal(reads.filter(u => u.includes(`/analyses/${fixture.secondaryArchiveId}/notes`)).length, 0, 'Late archive response cannot start hidden loading in a different closed archive.');
    await select(fixture.archiveId);
    await pane.getByRole('button', { name: 'Открыть сохранённые результаты', exact: true }).click();
    await page.waitForFunction(() => document.querySelectorAll('app-task-analysis .conclusion').length === 780);
    assert.ok(reads.some(u => u.includes(`/analyses/${fixture.archiveId}/notes`)));
    await select(fixture.completedId);
    assert.equal(await pane.locator('.transition-list').count(), 0, 'A-B-A does not retain prior expansion.');
    await select(fixture.activeId);
    let lose = true;
    await page.route(`**/analyses/${fixture.activeId}/pause`, async route => {
      if (!lose) return route.continue(); lose = false;
      const response = await route.fetch(); assert.equal(response.status(), 202); await route.abort();
    });
    await pane.getByRole('button', { name: 'Приостановить анализ', exact: true }).click();
    await pane.getByRole('alert').first().waitFor();
    await pane.getByRole('button', { name: 'Повторить запрос паузы', exact: true }).click();
    await pane.getByRole('button', { name: 'Продолжить исследование', exact: true }).waitFor();
    const pauses = writes.filter(w => w.url.endsWith('/pause')); assert.equal(pauses.length, 2); assert.equal(pauses[0].body.requestId, pauses[1].body.requestId);
    assert.equal(writes.filter(w => w.url.endsWith('/resume')).length, 0, 'No implicit resume.');
    assert.deepEqual(errors, []);
    await fs.writeFile(path.join(fixture.output, 'navigation-browser-result.json'), JSON.stringify({ status: 'PASS', metrics, pauses,
      timelineLazy16Then20: true, archive780ExplicitOnly: true, realSourceHttp: true, liveModelCalls: 0, errors }, null, 2));
  } finally { await browser.close(); }
})().catch(e => { console.error(e); process.exitCode = 1; });
