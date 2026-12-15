const assert = require('node:assert/strict');
const path = require('node:path');
const { spawn } = require('node:child_process');
const { chromium } = require(process.env.PLAYWRIGHT_MODULE || path.join(require('node:os').homedir(), '.config/opencode/node_modules/playwright'));
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
(async () => {
  const [api, processId, firstId, secondId, projectId, taskId, output, ui = api] = process.argv.slice(2);
  await new Promise((resolve, reject) => {
    const child = spawn(process.execPath, ['tests/OutgoingCountRoutesSmoke/browser.cjs', api, processId, firstId, secondId, output, ui], { stdio: 'inherit' });
    child.once('error', reject); child.once('exit', code => code === 0 ? resolve() : reject(new Error(`Source-preserving Chrome child failed: ${code}`)));
  });
  const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  try {
    const context = await browser.newContext({ viewport: null }); const page = await context.newPage(); page.setDefaultTimeout(30000);
    const errors = [], writes = []; page.on('pageerror', error => errors.push(error.message));
    page.on('request', request => { if (request.url().includes('/api/') && !['GET', 'HEAD'].includes(request.method())) writes.push(request.url()); });
    if (ui !== api) await page.route('**/api/**', async route => {
      const url = new URL(route.request().url()); await route.fulfill({ response: await route.fetch({ url: api + url.pathname + url.search }) });
    });
    await page.goto(`${ui}/projects/${projectId}/tasks/${taskId}`);
    await page.getByText('Выполняет инструкции после работы', { exact: true }).first().waitFor();
    await page.screenshot({ path: path.join(output, 'phase-status-wide.png') });
    const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 920 } });
    const label = page.getByText('Выполняет инструкции после работы', { exact: true }).first(); await label.scrollIntoViewIfNeeded();
    assert.ok(await label.evaluate(element => { const rect = element.getBoundingClientRect(); return rect.width > 0 && rect.right <= innerWidth + 1; }), 'After phase must be readable on a narrow window');
    await page.screenshot({ path: path.join(output, 'phase-status-narrow.png') });
    assert.deepEqual(errors, []); assert.deepEqual(writes, []);
    console.log('PASS visible Chrome: running After phase is explicit on task, wide/narrow; no task/API writes. Graph save retained stage before/after and branch prompt data.');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
