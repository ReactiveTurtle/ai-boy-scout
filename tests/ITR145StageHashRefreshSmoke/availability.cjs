const assert = require('node:assert/strict');
const { chromium } = require(process.argv[2]);

(async () => {
  const [baseUrl, projectId, taskId, expectedRunId] = process.argv.slice(3);
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  try {
    const page = await browser.newPage();
    const errors = [];
    page.on('pageerror', error => errors.push(error.message));
    const runUrl = `${baseUrl}/api/projects/${projectId}/tasks/${taskId}/process-run`;
    const before = await (await page.request.get(runUrl)).json();
    assert.equal(before.id, expectedRunId);
    assert.equal(before.hasProcessChanges, true);
    await page.goto(`${baseUrl}/projects/${projectId}/tasks/${taskId}`);
    const update = page.getByRole('button', { name: 'Обновить процесс', exact: true });
    await update.waitFor({ state: 'visible' });
    assert.equal(await update.isEnabled(), true);
    const after = await (await page.request.get(runUrl)).json();
    assert.equal(after.id, before.id);
    assert.equal(after.stages.length, before.stages.length);
    assert.deepEqual(errors, []);
    console.log(`PASS: Update Process is visible and enabled; original run and ${after.stages.length}-Stage snapshot are preserved until explicit refresh.`);
  } finally {
    await browser.close();
  }
})().catch(error => { console.error(error); process.exitCode = 1; });
