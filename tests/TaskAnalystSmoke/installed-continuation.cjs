// Read-only installed UI verification. Never clicks continuation or sends task/model requests.
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const { chromium } = require(process.env.TODOGRAPH_PLAYWRIGHT ?? path.join(process.env.LOCALAPPDATA, 'Temp', 'opencode', 'node_modules', 'playwright'));

(async () => {
  assert.ok(process.env.BOY_SCOUT_VERIFY_SESSION, 'Use scripts/invoke-verify.ps1');
  const url = new URL(process.argv[2]); assert.ok(['127.0.0.1', 'localhost'].includes(url.hostname));
  const output = path.resolve(process.argv[3]); await fs.mkdir(output, { recursive: true });
  const api = url.origin + '/api' + url.pathname;
  const read = async route => { const response = await fetch(route); assert.equal(response.status, 200); return response.json(); };
  assert.equal((await read(url.origin + '/api/health')).status, 'ok');
  const history = await read(api + '/analyses');
  let source;
  for (const row of history.items) {
    const detail = await read(api + '/analyses/' + row.id);
    if (detail.canContinue) { source = detail; break; }
  }
  assert.ok(source, 'Need an existing Partial with a pinned snapshot; do not fabricate a live analysis');
  const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  const writes = [], errors = [], metrics = [];
  try {
    const context = await browser.newContext({ viewport: null });
    await context.route('**/api/**', route => route.request().method() === 'GET' ? route.continue() : route.abort());
    const page = await context.newPage(); page.setDefaultTimeout(25000);
    page.on('request', request => { if (request.method() !== 'GET') writes.push({ method: request.method(), url: request.url() }); });
    page.on('pageerror', error => errors.push(error.message));
    await page.goto(url.href);
    const pane = page.locator('app-task-analysis');
    await pane.getByRole('button', { name: 'История и отчёты анализов' }).click();
    await pane.getByRole('button', { name: `Открыть анализ #${source.analysis.id}`, exact: true }).click();
    const action = pane.getByRole('article').getByRole('button', { name: 'Продолжить анализ', exact: true });
    await action.waitFor();
    assert.equal(await action.isEnabled(), !history.items.some(row => row.activeTaskId !== null));
    const cdp = await context.newCDPSession(page); const { windowId } = await cdp.send('Browser.getWindowForTarget');
    for (const size of ['maximized', 500]) {
      if (size === 500) {
        await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
        await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 500, height: 1000 } });
      }
      await action.scrollIntoViewIfNeeded();
      const metric = await pane.locator('.continuation-actions').evaluate(element => ({ width: innerWidth, pageWidth: document.documentElement.scrollWidth,
        buttonFont: getComputedStyle(element.querySelector('button')).fontSize,
        clipped: [...element.querySelectorAll('button,p')].filter(node => node.clientWidth && node.scrollWidth > node.clientWidth + 2).map(node => node.tagName) }));
      assert.ok(metric.pageWidth <= metric.width); assert.ok(parseFloat(metric.buttonFont) >= 14); assert.deepEqual(metric.clipped, []);
      metrics.push(metric); await page.screenshot({ path: path.join(output, `installed-continuation-${size}.png`) });
    }
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
    const after = await read(api + '/analyses/' + source.analysis.id);
    assert.deepEqual(after.analysis, source.analysis); assert.equal(after.report, source.report); assert.deepEqual(after.files, source.files);
    assert.deepEqual(writes, []); assert.deepEqual(errors, []);
    const result = { passed: true, analysisId: source.analysis.id, snapshotId: source.analysis.snapshotId, capturedAt: source.capturedAt,
      metrics, writes, errors, scope: 'Installed button/detail/typography in visible Chrome; no click, model, task or continuation POST.' };
    await fs.writeFile(path.join(output, 'installed-result.json'), JSON.stringify(result, null, 2));
    console.log(JSON.stringify(result, null, 2));
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
