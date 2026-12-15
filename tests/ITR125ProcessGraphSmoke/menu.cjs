const assert = require('node:assert/strict');
const { chromium } = require(process.argv[2]);

(async () => {
  const base = process.argv[3] || 'http://127.0.0.1:5207';
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  try {
    const page = await browser.newPage();
    const downloads = []; const errors = [];
    page.on('download', download => { downloads.push({ name: download.suggestedFilename(), url: download.url() }); void download.cancel(); });
    page.on('pageerror', error => errors.push(error.message));
    await page.goto(`${base}/processes`);
    await page.locator('.main-nav').waitFor();
    for (const route of ['/', '/inbox', '/processes', '/settings', '/processes']) {
      await page.locator(`.main-nav a[href="${route}"]`).click();
      await page.waitForURL(`${base}${route}`);
      await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
      console.log('MENU', route, await page.title());
    }
    for (const route of ['/', '/inbox', '/processes', '/settings']) {
      const response = await page.goto(`${base}${route}`);
      assert.ok(response.ok());
      assert.match(response.headers()['content-type'], /^text\/html/);
      assert.equal(response.headers()['content-disposition'], undefined);
    }
    assert.deepEqual(downloads, [], `Menu produced downloads: ${JSON.stringify(downloads)}`);
    assert.deepEqual(errors, []);
    console.log('PASS: every live menu link navigates; direct loads return HTML without attachment headers; no downloads or JS errors.');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
