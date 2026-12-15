import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
import { readFile } from 'node:fs/promises';

// Server-read-only check: local preview files are removed without sending any user's answer.
const { chromium } = createRequire(import.meta.url)(process.argv[2]);
const base = 'http://127.0.0.1:5207';
const health = await fetch(base + '/api/health');
assert(health.ok);
assert.equal((await health.json()).status, 'ok');
const home = await fetch(base + '/');
assert(home.ok);
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
try {
  const page = await browser.newPage({ viewport: null });
  const errors = [];
  const submissions = [];
  page.on('pageerror', error => errors.push(error.message));
  await page.route('**/api/inbox/**', route => {
    if (route.request().method() !== 'GET') { submissions.push(route.request().url()); return route.abort('blockedbyclient'); }
    return route.continue();
  });
  await page.goto(base + '/inbox');
  await page.getByRole('heading', { name: 'Входящие', exact: true }).waitFor();
  const items = await (await page.request.get(base + '/api/inbox')).json();
  const supported = items.filter(item => item.projectTaskId && item.processRunId &&
    (item.kind === 'Question' || item.kind === 'ProcessState' && item.processStatus === 'WaitingForUser'));
  if (supported.length) {
    await page.locator('app-reply-image-attachments:not([hidden])').first().waitFor();
    assert(await page.getByRole('button', { name: 'Прикрепить изображения', exact: true }).count() > 0);
    assert.equal(await page.locator('app-reply-image-attachments:not([hidden]) small').first().evaluate(el => getComputedStyle(el).fontSize), '14px');
    const composer = page.locator('app-reply-image-attachments:not([hidden])').first();
    const png = Buffer.from(await readFile('tests/Fixtures/reply-image.png.base64', 'utf8'), 'base64');
    await composer.locator('input[type=file]').setInputFiles([
      { name: 'Проверка просмотра 1.png', mimeType: 'image/png', buffer: png },
      { name: 'Проверка просмотра 2.png', mimeType: 'image/png', buffer: png },
    ]);
    await composer.locator('figure').nth(1).waitFor();
    const first = await composer.locator('figure').nth(0).boundingBox();
    const second = await composer.locator('figure').nth(1).boundingBox();
    assert(second.y >= first.y + first.height);
    await composer.locator('.image-open').first().click();
    const dialog = page.getByRole('dialog', { name: 'Просмотр изображений', exact: true });
    await dialog.waitFor();
    assert.equal(await dialog.getByRole('status').innerText(), '1 из 2');
    await page.keyboard.press('ArrowRight');
    await page.waitForFunction(() => document.querySelector('dialog[open] .position')?.textContent.trim() === '2 из 2');
    await page.keyboard.press('Escape');
    await dialog.waitFor({ state: 'detached' });
    for (let remaining = 2; remaining > 0; remaining--) {
      await composer.getByRole('button', { name: /^Удалить изображение/ }).first().click();
      await composer.locator('figure').nth(remaining - 1).waitFor({ state: 'detached' });
    }
  }
  assert.deepEqual(errors, []);
  assert.deepEqual(submissions, [], 'Read-only check attempted a reply');
  console.log(supported.length
    ? `PASS installed API/UI ready, visible Chrome inbox, ordered local previews and in-app viewer checked for ${supported.length} applicable pending requests; draft cleared, no user answers/files submitted.`
    : 'PASS installed API/UI ready in visible Chrome; no pending task questions, so live preview/viewer branch was not exercised. No user answers/files submitted.');
} finally {
  await browser.close();
}
