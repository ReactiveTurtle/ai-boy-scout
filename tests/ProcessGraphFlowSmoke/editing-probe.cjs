const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const { chromium } = require(process.env.PLAYWRIGHT_MODULE || path.join(require('node:os').homedir(), '.config/opencode/node_modules/playwright'));

(async () => {
  const after = process.argv.includes('--after');
  const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  try {
    const context = await browser.newContext({ viewport: null });
    const page = await context.newPage();
    const errors = [], writes = [];
    page.on('pageerror', error => errors.push(error.message));
    page.on('request', request => { if (request.url().includes('/api/') && !['GET', 'HEAD'].includes(request.method())) writes.push(request.url()); });
    await page.goto('http://127.0.0.1:5207/processes');
    await page.locator('.graph-panel[data-routing-pending="false"]').waitFor({ timeout: 60000 });
    if (after) {
      await page.getByRole('button', { name: 'Редактировать этап', exact: true }).click();
      assert.equal(await page.locator('.node-start').count(), 1);
      assert.equal(await page.locator('.node-start .start-marker').innerText(), 'Старт');
      assert.ok((await page.locator('.node-meta').allTextContents()).every(text => !/Этап\s+\d/.test(text)));
      assert.ok(await page.locator('.graph-help').isVisible());
    } else await page.locator('.graph-node:not(.node-terminal)').first().click();
    const editor = page.getByRole('region', { name: 'Редактор элемента графа', exact: true });
    await editor.getByLabel('Инструкции этапа', { exact: true }).waitFor();
    console.log('Existing graph editor opens:', await editor.getByLabel('Название этапа', { exact: true }).inputValue());
    console.log('Inspector size:', await editor.boundingBox());
    await fs.mkdir(path.resolve('artifacts/process-graph-editing'), { recursive: true });
    await page.screenshot({ path: path.resolve(`artifacts/process-graph-editing/${after ? 'after' : 'before'}.png`) });
    if (after) {
      const response = await context.request.get('http://127.0.0.1:5207/api/processes');
      assert.equal(response.status(), 200);
      const processes = await response.json();
      assert.ok(processes.every(process => Object.hasOwn(process, 'startStageId')), 'installed backend exposes the entry-point contract');
      await editor.getByRole('button', { name: 'Закрыть редактор', exact: true }).click();
      await page.getByRole('button', { name: 'Вместить', exact: true }).click();
      await page.locator('.graph-panel[data-routing-pending="false"]').waitFor();
      await page.locator('.graph-node:not(.node-start):not(.node-terminal)').first().click();
      await editor.getByRole('button', { name: 'Сделать стартовым', exact: true }).waitFor();
      await page.screenshot({ path: path.resolve('artifacts/process-graph-editing/start-selection.png') });
      console.log('Installed API exposes startStageId; another graph stage offers Make start, without applying it.');
    }
    assert.deepEqual(errors, []); assert.deepEqual(writes, []);
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
