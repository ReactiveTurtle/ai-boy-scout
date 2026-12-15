const assert = require('node:assert/strict');
const path = require('node:path');
const { chromium } = require(process.env.PLAYWRIGHT_MODULE || path.join(process.env.LOCALAPPDATA, 'Temp/opencode/node_modules/playwright'));

assert(process.env.BOY_SCOUT_VERIFY_SESSION, 'Run through scripts/invoke-verify.ps1');
(async () => {
  const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  const context = await browser.newContext({ viewport: null });
  const page = await context.newPage();
  const errors = [];
  page.on('pageerror', error => errors.push(error.message));
  try {
    const url = 'http://127.0.0.1:5207';
    const health = await page.request.get(`${url}/api/health`);
    assert(health.ok());
    assert.equal((await health.json()).status, 'ok');
    const response = await page.request.get(`${url}/api/settings/vk`);
    assert(response.ok(), `Deployed VK settings returned ${response.status()}`);
    const status = await response.json();
    assert.equal(typeof status.configured, 'boolean');
    assert(!('token' in status) && !('protectedToken' in status));
    const telegram = await page.request.get(`${url}/api/settings/telegram`);
    assert(telegram.ok(), `Telegram settings returned ${telegram.status()}`);
    await page.goto(`${url}/settings`);
    const card = page.getByRole('region', { name: 'VK', exact: true });
    await card.getByLabel('ID сообщества VK', { exact: true }).waitFor();
    await card.getByLabel('Ключ доступа сообщества', { exact: true }).waitFor();
    await card.getByRole('button', { name: 'Подключить VK', exact: true }).waitFor();
    await page.getByRole('heading', { name: 'Telegram', exact: true }).waitFor();
    assert.equal(await card.getByLabel('Ключ доступа сообщества', { exact: true }).inputValue(), '');
    assert.equal(await card.getByRole('alert').count(), 0);
    // Verify error presentation in the installed UI without sending credentials or a write to the API.
    const explanation = 'VK отклонил токен. Используйте ключ доступа нужного сообщества.';
    let intercepted = false;
    await page.route('**/api/settings/vk', async route => {
      if (route.request().method() === 'PUT') {
        intercepted = true;
        await route.fulfill({ status: 502, contentType: 'application/problem+json', body: JSON.stringify({ status: 502, detail: explanation }) });
      } else await route.continue();
    });
    await card.getByLabel('ID сообщества VK', { exact: true }).fill('123');
    const token = card.getByLabel('Ключ доступа сообщества', { exact: true });
    await token.fill('diagnostic-placeholder-not-a-real-token');
    await card.getByRole('button', { name: 'Подключить VK', exact: true }).click();
    await card.getByRole('alert').filter({ hasText: explanation }).waitFor();
    assert(intercepted, 'Diagnostic request reached actual settings API');
    assert(!(await card.getByRole('alert').innerText()).includes('diagnostic-placeholder'));
    await token.fill('');
    await page.unroute('**/api/settings/vk');
    assert.deepEqual(errors, []);
    console.log(`PASS: deployed health, VK and Telegram settings API, visible maximized Chrome settings UI, secret-free empty token field, sanitized 502 explanation using intercepted diagnostic (no real write). VK configured=${status.configured}, connected=${status.connected}. No configuration or business request was changed.`);
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
