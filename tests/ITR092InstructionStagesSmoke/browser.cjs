const assert = require('node:assert/strict');
const { chromium } = require(process.argv[2]);

(async () => {
  const [baseUrl, defaultId, stageId, projectId, taskId, directory] = process.argv.slice(3);
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  try {
    const page = await browser.newPage();
    const errors = [];
    page.on('pageerror', error => errors.push(error.message));
    const defaultName = (await (await page.request.get(`${baseUrl}/api/processes/${defaultId}`)).json()).name;
    await page.goto(`${baseUrl}/processes`);
    await page.getByRole('button').filter({ hasText: defaultName }).click();
    await page.locator('.editor-header h2').filter({ hasText: defaultName }).waitFor();
    const card = page.locator('article.stage-card').first();
    const title = card.locator('input').first();
    await title.fill('Edited in the actual browser');
    const saved = page.waitForResponse(response => response.url().includes('/opencode-profile') && response.request().method() === 'PUT');
    await card.getByRole('button', { name: 'Сохранить этап', exact: true }).click();
    await saved;
    await page.waitForFunction(async ({ defaultId }) => {
      const process = await fetch(`/api/processes/${defaultId}`).then(response => response.json());
      return process.blocks[0].stages[0].title === 'Edited in the actual browser';
    }, { defaultId });
    await page.reload();
    await page.getByRole('button').filter({ hasText: defaultName }).click();
    await page.locator('.editor-header h2').filter({ hasText: defaultName }).waitFor();
    await title.waitFor();
    assert.equal(await title.inputValue(), 'Edited in the actual browser');
    assert.equal(await page.getByLabel('Исполнитель', { exact: true }).count(), 0);
    await page.goto(`${baseUrl}/projects/${projectId}/tasks/${taskId}`);
    await page.getByText('Рабочая директория, переданная этапом').waitFor();
    assert.ok((await page.locator('body').innerText()).includes(directory));
    assert.deepEqual(errors, []);
    console.log('PASS: real Angular editor edits/reloads the standard Stage without executor settings; task page shows the persisted LLM directory.');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
