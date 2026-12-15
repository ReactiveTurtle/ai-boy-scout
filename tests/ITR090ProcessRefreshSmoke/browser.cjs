const assert = require('node:assert/strict');
const { chromium } = require(process.argv[2]);

(async () => {
  const [baseUrl, projectId, taskId, originalRunId] = process.argv.slice(3);
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  try {
    const page = await browser.newPage();
    const errors = [];
    page.on('pageerror', error => errors.push(error.message));
    await page.goto(`${baseUrl}/projects/${projectId}/tasks/${taskId}`);
    const update = page.getByRole('button', { name: 'Обновить процесс', exact: true });
    await update.waitFor();
    await update.click();
    const history = page.locator('app-run-history');
    await history.waitFor();
    await update.waitFor({ state: 'detached' });
    await history.locator('.previous-run > summary').click();
    assert.equal(await history.getByRole('link', { name: 'Открыть чат' }).count(), 2);
    assert.match(await history.innerText(), /Old first conclusion/);
    assert.match(await history.innerText(), new RegExp(originalRunId));
    await page.reload();
    await history.waitFor();
    assert.equal(await update.count(), 0);
    await history.locator('.previous-run > summary').click();
    assert.match(await history.innerText(), /Old first conclusion/);
    assert.deepEqual(errors, []);
    console.log('PASS: real Angular page updates via HTTP, hides the action, displays preserved chats/logs, and restores history after reload.');
  } finally {
    await browser.close();
  }
})().catch(error => { console.error(error); process.exitCode = 1; });
