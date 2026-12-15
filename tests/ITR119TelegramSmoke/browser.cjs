const { spawn } = require('node:child_process');
const { once } = require('node:events');
const path = require('node:path');
const { chromium } = require(process.env.PLAYWRIGHT_MODULE || 'playwright');
const assert = require('node:assert/strict');

(async () => {
  const server = spawn('dotnet', [path.join(__dirname, 'bin/Debug/net10.0/ITR119TelegramSmoke.dll'), '--serve'], { stdio: ['ignore', 'pipe', 'pipe'] });
  let browser;
  let page;
  let output = '';
  const errors = [];
  try {
    const url = await new Promise((resolve, reject) => {
      const timer = setTimeout(() => reject(new Error(`Fixture startup timeout: ${output}`)), 60000);
      server.stdout.on('data', chunk => {
        output += chunk;
        const match = output.match(/BROWSER_URL=(http:\/\/[^\s]+)/);
        if (match) { clearTimeout(timer); resolve(match[1]); }
      });
      server.stderr.on('data', chunk => { output += chunk; });
      server.once('exit', code => { clearTimeout(timer); reject(new Error(`Fixture exit ${code}: ${output}`)); });
    });
    browser = await chromium.launch({ channel: 'msedge', headless: true });
    page = await browser.newPage({ viewport: { width: 1280, height: 1000 } });
    page.on('pageerror', error => errors.push(error.message));
    page.on('response', response => { if (response.status() >= 500) errors.push(`${response.status()} ${response.url()}`); });
    await page.goto(`${url}/settings`);
    const tokenInput = page.getByLabel('Токен бота', { exact: true });
    const connect = page.getByRole('button', { name: 'Подключить бота', exact: true });
    await tokenInput.waitFor();
    assert(await connect.isDisabled());
    await tokenInput.fill('bad');
    await connect.click();
    await page.getByRole('alert').filter({ hasText: 'Введите токен бота' }).waitFor();
    await tokenInput.fill('123456:abcdefghijklmnopqrstuvwxyz0123456789');
    await page.getByLabel('Адрес TodoGraph для ссылок (необязательно)', { exact: true }).fill('http://desktop:5207');
    await connect.click();
    const link = page.getByRole('link', { name: 'Открыть бота и нажать Start' });
    await link.waitFor();
    assert.match(await link.getAttribute('href'), /^https:\/\/t.me\/todograph_test_bot\?start=[a-f0-9]{48}$/);
    assert.equal(await tokenInput.inputValue(), '');
    await page.getByText('Ожидаем привязку чата', { exact: true }).waitFor();
    const bind = await page.request.get(`${url}/fixture/start`);
    assert(bind.ok());
    await page.getByText('Уведомления включены', { exact: true }).waitFor({ timeout: 15000 });
    assert.equal(await link.count(), 0);
    await page.getByRole('button', { name: 'Тестовое сообщение', exact: true }).click();
    await page.getByRole('status').filter({ hasText: 'Тестовое сообщение отправлено' }).waitFor();
    await page.reload();
    await page.getByText('Уведомления включены', { exact: true }).waitFor();
    assert.equal(await tokenInput.inputValue(), '');
    await page.setViewportSize({ width: 390, height: 844 });
    assert(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), 'Mobile page overflows horizontally');
    await page.getByRole('button', { name: 'Отключить', exact: true }).click();
    await page.getByRole('status').filter({ hasText: 'Уведомления Telegram отключены' }).waitFor();
    assert.equal(await page.getByRole('button', { name: 'Тестовое сообщение', exact: true }).count(), 0);
    assert.deepEqual(errors, []);
    console.log('PASS: browser settings validation, connect/link, cleared token, automatic /start status, test send, reload, mobile layout and disconnect; no page errors/HTTP 5xx.');
  } catch (error) {
    console.error('Browser errors:', errors);
    if (page) console.error('Page:', await page.locator('body').innerText());
    throw error;
  } finally {
    if (browser) await browser.close();
    if (server.exitCode === null) {
      server.kill();
      await once(server, 'exit').catch(() => {});
    }
  }
})().catch(error => { console.error(error); process.exitCode = 1; });
