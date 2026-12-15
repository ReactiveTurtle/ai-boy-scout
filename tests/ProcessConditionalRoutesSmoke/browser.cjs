const assert = require('node:assert/strict');
const path = require('node:path');
const { chromium } = require(process.env.PLAYWRIGHT_MODULE || path.join(require('node:os').homedir(), '.config/opencode/node_modules/playwright'));
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
(async () => {
  const [api, processId, stageId, output, ui = api] = process.argv.slice(2);
  const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  try {
    const context = await browser.newContext({ viewport: null }), page = await context.newPage();
    const writes = [], errors = []; page.setDefaultTimeout(30000);
    page.on('pageerror', error => errors.push(error.message));
    page.on('request', request => { if (request.url().includes('/api/') && !['GET', 'HEAD'].includes(request.method())) writes.push(request.url()); });
    if (ui !== api) await page.route('**/api/**', async route => {
      const url = new URL(route.request().url()); await route.fulfill({ response: await route.fetch({ url: api + url.pathname + url.search }) });
    });
    const before = await (await context.request.get(`${api}/api/processes/${processId}`)).json();
    await page.goto(`${ui}/processes`); await page.getByLabel('Текущий процесс', { exact: true }).selectOption(processId);
    const settle = async () => {
      await page.locator('.graph-panel[data-routing-pending="false"]').waitFor();
      await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
    };
    await page.locator(`.graph-node[data-node-id="${stageId}"]`).waitFor(); await settle();
    await page.getByRole('button', { name: 'Вместить', exact: true }).click(); await settle();
    const edge = page.getByRole('button', { name: 'Редактировать связь: Publish reviewed result', exact: true });
    assert.match(await edge.getAttribute('class'), /edge-route/);
    assert.doesNotMatch(await edge.getAttribute('class'), /revision/);
    await edge.press('Enter'); await settle();
    const editor = page.getByRole('region', { name: 'Редактор элемента графа', exact: true });
    const condition = () => editor.locator('.route-condition');
    await condition().waitFor(); assert.equal(await condition().innerText(), 'Reviewed result is ready to publish');
    assert.equal(await editor.getByLabel('Условие этой связи', { exact: true }).count(), 0, 'historical Conditions needs explicit per-stage opt-in before new editing semantics');
    assert.equal(await editor.getByRole('button', { name: 'Перевести исходный этап на новые связи', exact: true }).count(), 1);
    assert.equal(await editor.getByLabel('Когда переходить', { exact: true }).count(), 0);
    await page.screenshot({ path: path.join(output, 'conditional-compat-wide.png') });
    const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 920 } });
    await editor.scrollIntoViewIfNeeded();
    assert.ok(await editor.evaluate(element => element.scrollWidth <= element.clientWidth + 1), 'read-only explanation/condition wraps');
    assert.equal(await condition().evaluate(element => getComputedStyle(element).fontSize), '16px');
    await condition().scrollIntoViewIfNeeded();
    assert.ok(await condition().evaluate(element => {
      const box = element.getBoundingClientRect(), parent = element.closest('.inspector-content').getBoundingClientRect();
      return box.top >= parent.top && box.bottom <= parent.bottom;
    }), 'condition remains reachable in the bounded narrow scroll area');
    await page.screenshot({ path: path.join(output, 'conditional-compat-narrow.png') });
    assert.deepEqual(writes, []); assert.deepEqual(errors, []);
    assert.deepEqual(await (await context.request.get(`${api}/api/processes/${processId}`)).json(), before);
    console.log('PASS: visible Chrome, historical Conditions stays neutral and unchanged on open; explicit source-stage opt-in entry, no writes; wide/narrow16px condition preview. Full editing/conversion is covered by ProcessPromptEditorSmoke.');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
