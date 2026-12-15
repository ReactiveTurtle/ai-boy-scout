const { spawn } = require('node:child_process');
const { once } = require('node:events');
const path = require('node:path');
const fs = require('node:fs/promises');
const assert = require('node:assert/strict');
const { chromium } = require(process.env.PLAYWRIGHT_MODULE || path.join(process.env.LOCALAPPDATA, 'Temp/opencode/node_modules/playwright'));

assert(process.env.BOY_SCOUT_VERIFY_SESSION, 'Run through scripts/invoke-verify.ps1');

(async () => {
  const server = spawn('dotnet', [path.join(__dirname, 'bin/Debug/net10.0/VkInboxSmoke.dll'), '--serve'], { stdio: ['ignore', 'pipe', 'pipe'] });
  let browser;
  let page;
  let output = '';
  const errors = [];
  let expectedGatewayFailures = 0;
  const screenshots = path.resolve('artifacts/vk-inbox/browser');
  await fs.mkdir(screenshots, { recursive: true });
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
    browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
    const context = await browser.newContext({ viewport: null });
    page = await context.newPage();
    page.on('framenavigated', frame => {
      if (frame === page.mainFrame()) console.log(`Browser navigation: ${new URL(frame.url()).pathname}`);
    });
    page.on('pageerror', error => errors.push(error.message));
    page.on('response', response => {
      if (response.status() < 500) return;
      if (expectedGatewayFailures > 0 && response.status() === 502 && response.url().endsWith('/api/settings/vk') && response.request().method() === 'PUT') {
        expectedGatewayFailures--;
      } else errors.push(`${response.status()} ${response.url()}`);
    });
    await page.goto(`${url}/settings`);
    const card = page.getByRole('region', { name: 'VK', exact: true });
    const group = card.getByLabel('ID сообщества VK', { exact: true });
    const token = card.getByLabel('Ключ доступа сообщества', { exact: true });
    const connect = card.getByRole('button', { name: 'Подключить VK', exact: true });
    await group.waitFor();
    assert(await connect.isDisabled());
    await group.fill('0'); await token.fill('vk1.a.test-community-token-not-real'); await connect.click();
    await card.getByRole('alert').filter({ hasText: 'Введите положительный' }).waitFor();
    await group.fill('123');
    await card.getByLabel('Адрес TodoGraph для ссылок (необязательно)', { exact: true }).fill('http://desktop:5207');

    for (const [code, explanation] of [[5, 'VK отклонил токен.'], [15, 'Проверьте ID сообщества'], [100, 'Bots Long Poll']]) {
      assert((await page.request.post(`${url}/fixture/vk-error/${code}`)).ok());
      expectedGatewayFailures++;
      const failureResponse = page.waitForResponse(response => response.status() === 502 && response.url() === `${url}/api/settings/vk` && response.request().method() === 'PUT');
      await connect.click();
      await failureResponse;
      await card.getByRole('alert').filter({ hasText: explanation }).filter({ hasText: `Метод: groups.getById; код VK: ${code}; HTTP: 200` }).waitFor();
      assert.equal(await token.inputValue(), 'vk1.a.test-community-token-not-real', 'Failed connection cleared unsaved token');
      assert(!(await card.getByRole('alert').innerText()).includes('vk1.a.test-community-token-not-real'), 'Token reflected in error');
      assert(!(await (await page.request.get(`${url}/api/settings/vk`)).json()).configured, 'Failed connection persisted settings');
      assert((await card.getByRole('alert').innerText()).includes(`Метод: groups.getById; код VK: ${code}; HTTP: 200`));
    }
    assert((await page.request.post(`${url}/fixture/vk-error-method/groups.getLongPollServer`)).ok());
    assert((await page.request.post(`${url}/fixture/vk-error/100`)).ok());
    expectedGatewayFailures++;
    const longPollFailure = page.waitForResponse(response => response.status() === 502 && response.url() === `${url}/api/settings/vk` && response.request().method() === 'PUT');
    await connect.click(); await longPollFailure;
    await card.getByRole('alert').filter({ hasText: 'Метод: groups.getLongPollServer; код VK: 100; HTTP: 200' }).waitFor();
    assert(!(await card.getByRole('alert').innerText()).includes('vk1.a.test-community-token-not-real'));
    assert((await page.request.post(`${url}/fixture/vk-error-method/all`)).ok());
    assert.equal(expectedGatewayFailures, 0);
    assert((await page.request.post(`${url}/fixture/vk-error/0`)).ok());

    // Unknown backend failures must not expose arbitrary diagnostics through the 502-only handling.
    await page.route('**/api/settings/vk', async route => {
      if (route.request().method() === 'PUT') {
        await route.fulfill({ status: 500, contentType: 'application/problem+json', body: JSON.stringify({ detail: 'internal diagnostic must not be displayed' }) });
      } else await route.continue();
    });
    // This deliberately injected 500 is asserted below, not a real application failure.
    const expected500 = `${500} ${url}/api/settings/vk`;
    await connect.click();
    await card.getByRole('alert').filter({ hasText: 'Не удалось выполнить действие в VK.' }).waitFor();
    assert(!(await card.innerText()).includes('internal diagnostic'));
    assert.equal(errors.filter(error => error === expected500).length, 1);
    errors.splice(errors.indexOf(expected500), 1);
    await page.unroute('**/api/settings/vk');

    await connect.click();
    await card.getByText('Ожидаем привязку диалога', { exact: true }).waitFor();
    assert.equal(await token.inputValue(), '');
    assert.match(await card.locator('.vk-binding-command').innerText(), /^\/start [a-f0-9]{48}$/);
    assert.equal(await card.getByRole('link', { name: 'Открыть диалог сообщества VK' }).getAttribute('href'), 'https://vk.me/club123');
    await card.scrollIntoViewIfNeeded();
    assert(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), 'Wide layout overflows');
    const sizes = await card.evaluate(element => ({
      input: getComputedStyle(element.querySelector('input')).fontSize,
      button: getComputedStyle(element.querySelector('button')).fontSize,
      body: getComputedStyle(element.querySelector('p')).fontSize,
      code: getComputedStyle(element.querySelector('code')).fontSize,
    }));
    assert.deepEqual(sizes, { input: '16px', button: '14px', body: '16px', code: '14px' });
    await page.screenshot({ path: path.join(screenshots, 'vk-binding-wide.png'), fullPage: true });

    // Keep viewport:null. Resize the real Chrome window through CDP, not a synthetic viewport.
    const cdp = await context.newCDPSession(page);
    const { windowId, bounds } = await cdp.send('Browser.getWindowForTarget');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 1000 } });
    await page.waitForFunction(() => innerWidth < 640);
    await card.scrollIntoViewIfNeeded();
    const geometry = await card.evaluate(element => {
      const command = element.querySelector('code');
      const form = element.querySelector('form');
      const rect = command.getBoundingClientRect();
      return { viewport: innerWidth, overflow: document.documentElement.scrollWidth > innerWidth,
        commandOverflow: command.scrollWidth > command.clientWidth, overlap: rect.bottom > form.getBoundingClientRect().top,
        input: getComputedStyle(element.querySelector('input')).fontSize };
    });
    assert(!geometry.overflow && !geometry.commandOverflow && !geometry.overlap, JSON.stringify(geometry));
    assert.equal(geometry.input, '16px');
    await page.screenshot({ path: path.join(screenshots, 'vk-binding-narrow.png'), fullPage: true });
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: bounds.windowState || 'maximized' } });

    assert((await page.request.get(`${url}/fixture/bind`)).ok());
    await card.getByText('Уведомления и ответы включены', { exact: true }).waitFor({ timeout: 15000 });
    assert.equal(await card.locator('.vk-binding-command').count(), 0);
    await card.getByRole('button', { name: 'Тестовое сообщение', exact: true }).click();
    await card.getByText('Тестовое сообщение отправлено в VK.', { exact: true }).waitFor();
    await page.reload();
    await card.getByText('Уведомления и ответы включены', { exact: true }).waitFor();
    assert.equal(await token.inputValue(), '');
    await page.getByText('Бот: @existing_bot · @existing', { exact: false }).waitFor();
    await card.getByRole('button', { name: 'Отключить', exact: true }).click();
    await card.getByText('VK отключён. Настройки Telegram не изменены.', { exact: true }).waitFor();
    assert.equal(await card.getByRole('button', { name: 'Тестовое сообщение', exact: true }).count(), 0);
    assert.deepEqual(errors, []);
    console.log(`PASS: visible maximized Google Chrome, real VK settings API, sanitized 502 token/permission/Long Poll explanations (no token leak), safe unknown-500 fallback, validation/binding/status/test/reload/disconnect, Telegram retained, wide/narrow real-window geometry and typography. Screenshots: ${screenshots}`);
  } catch (error) {
    console.error('Browser errors:', errors);
    if (page) console.error('Page:', await page.locator('body').innerText());
    throw error;
  } finally {
    if (browser) await browser.close();
    if (server.exitCode === null) { server.kill(); await once(server, 'exit').catch(() => {}); }
  }
})().catch(error => { console.error(error); process.exitCode = 1; });
