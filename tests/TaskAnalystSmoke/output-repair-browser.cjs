const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const crypto = require('node:crypto');
const { chromium } = require(process.env.TODOGRAPH_PLAYWRIGHT ?? path.join(process.env.USERPROFILE, '.config/opencode/node_modules/playwright'));

(async () => {
  if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
  const fixture = JSON.parse(await fs.readFile(process.argv[2], 'utf8'));
  const url = new URL(fixture.url), api = url.origin + '/api' + url.pathname + '/analyses/' + fixture.analysisId;
  const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  let page; const errors = [], metrics = [];
  try {
    const context = await browser.newContext({ viewport: null }); page = await context.newPage(); page.setDefaultTimeout(20000);
    page.on('pageerror', error => errors.push(error.message));
    await page.goto(fixture.url); await page.getByRole('tab', { name: 'Анализ', exact: true }).click();
    const pane = page.locator('app-task-analysis');
    await pane.getByRole('heading', { name: `Анализ #${fixture.analysisId}`, exact: true }).waitFor();
    await pane.getByText('Уплотнение сохранённого вывода · без перечитывания материалов', { exact: true }).waitFor();
    await pane.getByText('Сохранённый ответ и уплотнение', { exact: true }).click();
    await pane.getByRole('link', { name: 'Полный исходный ответ', exact: true }).waitFor();
    await pane.locator('.detail-heading').scrollIntoViewIfNeeded();
    await page.screenshot({ path: path.join(fixture.output, 'output-repair-pending.png') });
    // Isolated controlled fixture only: one worker visit performs repair. Never points at the installed live host.
    const step = await fetch(url.origin + `/fixture/output-repair/${fixture.analysisId}/step`, { method: 'POST' }); assert.equal(step.status, 200);
    await pane.locator('.conclusion').waitFor(); await pane.locator('.conclusion').getByRole('button').click();
    const link = pane.getByRole('link', { name: 'Полный исходный ответ', exact: true }); await link.waitFor();
    await pane.getByRole('link', { name: 'Чат уплотнения', exact: true }).waitFor();
    const notes = await (await fetch(api + '/notes')).json(), provenance = notes.items[0].outputRepair;
    assert.equal(await link.getAttribute('href'), provenance.originalAnswerUrl);
    const original = await (await fetch(url.origin + provenance.originalAnswerUrl)).json();
    assert.equal(crypto.createHash('sha256').update(original.answer).digest('hex').toUpperCase(), original.sha256);
    assert.equal(JSON.parse(original.answer).conclusion.length, 8114);
    const cdp = await context.newCDPSession(page); const { windowId } = await cdp.send('Browser.getWindowForTarget');
    for (const size of ['maximized', 500]) {
      if (size === 500) {
        await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
        await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 500, height: 1000 } });
      }
      await link.scrollIntoViewIfNeeded();
      const measured = await pane.evaluate(e => ({ width: innerWidth, pageWidth: document.documentElement.scrollWidth,
        clipped: [...e.querySelectorAll('h3,p,button,a')].filter(x => x.clientWidth && x.scrollWidth > x.clientWidth + 2).map(x => x.tagName),
        sizes: [...e.querySelectorAll('.conclusion-body p,.conclusion-body a')].filter(x => x.getClientRects().length).map(x => getComputedStyle(x).fontSize) }));
      assert.ok(measured.pageWidth <= measured.width); assert.deepEqual(measured.clipped, []); assert.ok(measured.sizes.every(x => parseFloat(x) >= 14)); metrics.push(measured);
      await page.screenshot({ path: path.join(fixture.output, `output-repair-${size}.png`) });
    }
    assert.deepEqual(errors, []);
    await fs.writeFile(path.join(fixture.output, 'output-repair-browser-result.json'), JSON.stringify({ status: 'PASS', metrics, errors, originalSha256: original.sha256 }, null, 2));
    console.log('PASS visible Chrome: repair phase, preserved full original SHA/link, formatting provenance, wide/narrow wrapping and typography.');
  } catch (error) {
    if (page) { await page.screenshot({ path: path.join(fixture.output, 'output-repair-failure.png') }); await fs.writeFile(path.join(fixture.output, 'output-repair-failure.txt'), error.stack + '\n' + await page.locator('body').innerText()); }
    throw error;
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
