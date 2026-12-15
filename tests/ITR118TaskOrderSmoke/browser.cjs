const assert = require('node:assert/strict');
const { chromium } = require(process.argv[2]);
(async () => {
  const [base, project, first, older] = process.argv.slice(3);
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  try {
    const page = await browser.newPage(); const errors = [];
    page.on('pageerror', error => errors.push(error.message));
    page.on('response', response => { if (response.status() >= 500) errors.push(`HTTP ${response.status()} ${response.url()}`); });
    await page.goto(`${base}/projects/${project}`);
    const rows = page.locator('.task-list .task-card');
    await rows.first().waitFor();
    assert.ok((await rows.first().innerText()).includes('Task A: edited'));
    await page.reload(); await rows.first().waitFor();
    assert.ok((await rows.first().innerText()).includes('Task A: edited'));
    assert.equal((await page.request.post(base + '/smoke/update-older')).status(), 200);
    await page.reload(); await rows.first().waitFor();
    assert.ok((await rows.first().innerText()).includes('Legacy published result'));
    assert.deepEqual(errors, []);
    console.log('PASS: latest-updated task is first in actual project UI and retains server order after reload; a newer reply moves an older task above it.');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
