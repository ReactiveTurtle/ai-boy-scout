import assert from 'node:assert/strict';
import { writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [base, selected, output] = process.argv.slice(2);
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const errors = [], writes = [], checks = [];
try {
  const context = await browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  await context.route('**/*', route => {
    const request = route.request(), url = new URL(request.url());
    if (url.origin !== base) return route.abort();
    if (url.pathname.startsWith('/api/') && request.method() !== 'GET') { writes.push(url.pathname); return route.abort(); }
    return route.continue();
  });
  const page = await context.newPage(); page.setDefaultTimeout(20000); page.on('pageerror', error => errors.push(error.message));
  let release; const gate = new Promise(resolve => release = resolve);
  const listPattern = base + '/api/plugins/session-manager/chats?*';
  const delayed = async route => { await gate; await route.continue(); };
  await page.route(listPattern, delayed);
  await page.goto(base + '/extensions/session-manager');
  const panel = page.locator('tg-session-manager');
  await panel.getByRole('status', { name: 'Загрузка сессий', exact: true }).waitFor();
  assert.equal(await panel.locator('.session-row').count(), 0);
  assert.equal(await panel.getByText('Зарегистрированных сессий пока нет', { exact: true }).count(), 0);
  assert.equal(await panel.locator('.preloader').evaluate(node => getComputedStyle(node, '::before').animationName), 'none');
  await screenshot('loading.png'); release();
  await panel.locator('.session-row').first().waitFor(); await page.unroute(listPattern, delayed);
  await panel.getByRole('button', { name: 'Загрузить ещё сессии', exact: true }).click();
  await page.waitForFunction(() => document.querySelector('tg-session-manager').shadowRoot.querySelectorAll('.session-row').length === 23);
  const row = panel.locator(`[data-chat-id="${selected}"]`);
  await row.click(); await panel.locator('.message').first().waitFor();
  await panel.getByText('Синтетическое сообщение', { exact: true }).waitFor();
  assert.equal(await panel.locator('.message img').count(), 0, 'Native text inserted as executable HTML');
  assert.equal(await panel.locator('.message.input-message').count(), 1, 'Synthetic/system event rendered as input');
  await panel.getByText('Входное сообщение', { exact: true }).waitFor();
  await panel.getByText('Инструмент · read', { exact: true }).click(); await panel.getByText('Технические данные', { exact: false }).first().waitFor();
  await geometry('wide'); await screenshot('wide.png');
  const search = panel.getByRole('searchbox');
  await search.fill('точно-нет-совпадений'); await panel.getByText('Нет совпадений', { exact: true }).waitFor();
  await panel.getByRole('button', { name: 'Сбросить поиск', exact: true }).click();
  const failed = async route => route.fulfill({ status: 503, json: { detail: 'Проверочная ошибка чтения' } });
  await page.route(listPattern, failed); await search.fill('Сессия'); await panel.getByRole('button', { name: 'Обновить список', exact: true }).click();
  await panel.getByRole('alert').waitFor(); assert.equal(await search.inputValue(), 'Сессия');
  assert.equal(await panel.evaluate(node => node.items.length), 23, 'Refresh failure erased previous data');
  await screenshot('list-error.png'); await page.unroute(listPattern, failed);
  await panel.getByRole('button', { name: 'Повторить чтение списка', exact: true }).click();
  await panel.getByRole('alert').waitFor({ state: 'hidden' }); assert.equal(await search.inputValue(), 'Сессия');
  await search.fill('');
  const messagesPattern = base + '/api/plugins/session-manager/chats/' + selected + '/messages?*';
  await page.route(messagesPattern, failed); await panel.getByRole('button', { name: 'Обновить переписку', exact: true }).click();
  await panel.getByRole('alert').waitFor(); assert.equal(await panel.locator('.message').count(), 3, 'Error erased existing transcript');
  await screenshot('messages-error.png'); await page.unroute(messagesPattern, failed);
  await panel.getByRole('button', { name: 'Повторить чтение переписки', exact: true }).click(); await panel.getByRole('alert').waitFor({ state: 'hidden' });
  // A late response from the previously selected chat cannot overwrite the new selection.
  let finish; const delayedMessages = new Promise(resolve => finish = resolve);
  let oldFinished; const oldDone = new Promise(resolve => oldFinished = resolve);
  await page.route(messagesPattern, async route => { await delayedMessages; await route.continue(); oldFinished(); });
  await panel.getByRole('button', { name: 'Обновить переписку', exact: true }).click();
  await panel.getByRole('status', { name: 'Загрузка переписки', exact: true }).waitFor(); await screenshot('messages-loading.png');
  const alternative = panel.locator('.session-row').filter({ has: page.locator('.state.Completed') }).first();
  const other = await alternative.getAttribute('data-chat-id'); await alternative.click();
  await page.waitForFunction(id => document.querySelector('tg-session-manager').selected?.chatId === id && !document.querySelector('tg-session-manager').messagesLoading, other);
  finish(); await oldDone; await page.unroute(messagesPattern);
  await panel.getByRole('button', { name: 'Обновить переписку', exact: true }).click();
  await panel.locator('.message').first().waitFor();
  assert.equal(await panel.evaluate(node => node.selected.chatId), other);
  await narrow(); await geometry('narrow'); await screenshot('narrow.png');
  await panel.getByRole('button', { name: 'К списку', exact: true }).click(); await search.waitFor({ state: 'visible' });
  await geometry('narrow-list'); await screenshot('narrow-list.png');
  await search.focus(); await search.press('Tab');
  assert(await page.evaluate(() => { const root = document.querySelector('tg-session-manager').shadowRoot; return root.activeElement?.matches(':focus-visible'); }), 'Keyboard focus not visible');
  await page.addStyleTag({ content: 'html { font-size:125% !important; }' }); await geometry('narrow-large-text', 1.25); await screenshot('narrow-large-text.png');
  await page.addStyleTag({ content: 'html { font-size:100% !important; }' }); await maximize();
  if (await panel.getByRole('button', { name: 'Загрузить ещё сессии', exact: true }).count()) {
    await panel.getByRole('button', { name: 'Загрузить ещё сессии', exact: true }).click();
    await page.waitForFunction(() => document.querySelector('tg-session-manager').items.length === 23);
  }
  await panel.locator('.session-row').filter({ has: page.locator('.state.Missing') }).first().click();
  await panel.locator('.conversation').getByText('Сессия не найдена в OpenCode. Регистрация сохранена.', { exact: true }).waitFor(); await screenshot('missing.png');
  // Empty registry display fixture is not persisted or represented as native proof.
  await page.route(listPattern, route => route.fulfill({ json: { items: [], nextOffset: null, observedAt: new Date().toISOString() } }));
  await panel.getByRole('button', { name: 'Обновить список', exact: true }).click(); await panel.getByText('Зарегистрированных сессий пока нет', { exact: true }).waitFor(); await screenshot('empty.png');
  await page.unroute(listPattern); await panel.getByRole('button', { name: 'Обновить список', exact: true }).click();
  await panel.locator('.session-row').filter({ has: page.locator('.state.Running') }).first().click();
  await panel.locator('.message').first().waitFor(); await screenshot('final.png');
  assert.deepEqual(errors, []); assert.deepEqual(writes, []);
  await writeFile(join(output, 'browser-result.json'), JSON.stringify({ passed: true, errors, writes, checks, loading: true, errorRecovery: true, staleResponseGuard: true, safeText: true, sourceLabels: true }, null, 2));
  console.log('PASS visible Chrome read-only session plugin, wide/narrow, loading/error/recovery, safe transcript. ' + output);
  async function screenshot(name) {
    await panel.evaluate(node => { for (let parent = node.parentElement; parent; parent = parent.parentElement) if (parent.scrollHeight > parent.clientHeight) parent.scrollTop = 0; });
    await page.screenshot({ path: join(output, name) });
  }
  async function geometry(label, scale = 1) {
    const result = await panel.evaluate(node => ({ overflow: document.documentElement.scrollWidth > innerWidth + 1,
      input: parseFloat(getComputedStyle(node.shadowRoot.querySelector('input')).fontSize),
      body: [...node.shadowRoot.querySelectorAll('.message-text')].map(item => parseFloat(getComputedStyle(item).fontSize)),
      row: [...node.shadowRoot.querySelectorAll('.session-row strong')].map(item => parseFloat(getComputedStyle(item).fontSize)) }));
    assert(!result.overflow, JSON.stringify({ label, result })); assert.equal(result.input, 16 * scale); assert(result.body.every(size => size === 16 * scale)); assert(result.row.every(size => size === 16 * scale)); checks.push({ label, ...result });
  }
  async function narrow() {
    const cdp = await context.newCDPSession(page); const { windowId } = await cdp.send('Browser.getWindowForTarget');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } }); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } }); await cdp.detach(); await page.waitForFunction(() => innerWidth < 600);
  }
  async function maximize() {
    const cdp = await context.newCDPSession(page); const { windowId } = await cdp.send('Browser.getWindowForTarget');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } }); await cdp.detach(); await page.waitForFunction(() => innerWidth > 900);
  }
} catch (error) {
  for (const page of browser.contexts().flatMap(context => context.pages())) await page.screenshot({ path: join(output, 'failure.png') }).catch(() => {});
  throw error;
} finally { await browser.close(); }
