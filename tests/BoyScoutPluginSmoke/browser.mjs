import assert from 'node:assert/strict';
import { writeFile } from 'node:fs/promises';
import { join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { normalChrome } from './chrome.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.PLAYWRIGHT_MODULE) throw new Error('Use invoke-verify.ps1 with PLAYWRIGHT_MODULE.');
const [base, first, second, output] = process.argv.slice(2);
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
const normal = process.env.BOY_SCOUT_NORMAL_CHROME === 'true' ? await normalChrome(chromium, output) : null;
const browser = normal?.browser ?? await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const errors = [], writes = [], checks = [], diagnostics = [];
try {
  const context = normal?.context ?? await browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  const page = normal?.page ?? await context.newPage(); page.setDefaultTimeout(20000); page.on('pageerror', error => errors.push(error.message));
  page.on('requestfailed', request => diagnostics.push({ url: request.url(), failure: request.failure() }));
  page.on('console', message => { if (message.type() === 'error') diagnostics.push({ console: message.text() }); });
  page.on('request', request => { if (!['GET', 'HEAD'].includes(request.method())) writes.push(new URL(request.url()).pathname); });
  const prefix = `${base}/api/plugins/boy-scout/projects/${first}`;
  let releaseProcessing; const processingGate = new Promise(resolve => releaseProcessing = resolve);
  await page.route(prefix + '/processing', async route => { if (route.request().method() === 'GET') await processingGate; await route.continue(); });
  // The deliberately held independent GET must not become a document-load barrier.
  await page.goto(base + '/extensions/boy-scout', { waitUntil: 'domcontentloaded' });
  const panel = page.locator('tg-boy-scout');
  await panel.locator('.row').first().waitFor();
  assert.equal(await panel.evaluate(node => node.processing), null, 'Reports waited for processing mega-operation');
  await panel.getByRole('status', { name: 'Загрузка состояния обработки', exact: true }).waitFor();
  await screenshot('processing-loading.png'); releaseProcessing(); await page.unroute(prefix + '/processing');
  await panel.getByRole('button', { name: 'Включить проверку', exact: true }).waitFor();
  await panel.locator('.row').filter({ hasText: 'Проверенное наблюдение с длинным русским названием' }).click();
  await panel.locator('.prose').filter({ hasText: '<script>alert(1)</script>' }).waitFor();
  assert.equal(await panel.locator('.detail script').count(), 0, 'Executable report content');
  await panel.getByRole('button', { name: 'История', exact: true }).click();
  await panel.getByRole('heading', { name: 'История статусов', exact: true }).waitFor();
  await panel.getByRole('button', { name: 'Наблюдение и проверка', exact: true }).click();
  await panel.getByRole('button', { name: 'Новое наблюдение', exact: true }).click();
  const title = 'Длинное русское наблюдение: проверить сохранение исходного текста и историю без запуска исправлений';
  await panel.getByRole('textbox', { name: 'Название', exact: true }).fill(title);
  await panel.getByRole('textbox', { name: 'Проверенное наблюдение', exact: true }).fill('Сохранить полный текст наблюдения.\nНичего не исправлять автоматически.');
  await panel.getByRole('textbox', { name: 'Место в коде', exact: true }).fill('sample.cs:1');
  let releaseWrite; const gate = new Promise(resolve => releaseWrite = resolve); let requestId;
  await page.route(prefix + '/reports', async route => {
    if (route.request().method() !== 'POST') return route.continue();
    requestId = JSON.parse(route.request().postData()).requestId; await gate;
    const response = await route.fetch(); assert.equal(response.status(), 200); await route.abort('failed');
  });
  const before = writes.length;
  await panel.evaluate(node => { const form = node.shadowRoot.querySelector('.detail form'); form.dispatchEvent(new Event('submit', { cancelable: true })); form.dispatchEvent(new Event('submit', { cancelable: true })); });
  await page.waitForFunction(() => !!document.querySelector('tg-boy-scout').pending && document.querySelector('tg-boy-scout').busy);
  assert.equal(writes.length - before, 1, 'Duplicate submit');
  assert(await panel.getByRole('combobox', { name: 'Проект Boy Scout', exact: true }).isEnabled(), 'Write blocked independent navigation');
  releaseWrite(); await panel.getByRole('alert').waitFor(); assert(requestId);
  await screenshot('write-unknown.png'); await page.unroute(prefix + '/reports');
  await page.reload(); await panel.locator('.row').filter({ hasText: title }).waitFor();
  await page.waitForFunction(() => !document.querySelector('tg-boy-scout').pending);
  assert.equal(writes.length - before, 1, 'Receipt recovery resent POST');
  await panel.locator('.row').filter({ hasText: title }).click(); await panel.getByRole('heading', { name: title, exact: true }).waitFor();
  await geometry('wide'); await screenshot('wide.png');
  const snapshot = await panel.evaluate(node => node.list.observedAt);
  await page.route(prefix + '/reports?*', route => route.fulfill({ status: 503, json: { error: 'Проверочная ошибка обновления' } }));
  await panel.locator('.reports').getByRole('button', { name: 'Обновить', exact: false }).click();
  await panel.getByRole('alert').filter({ hasText: 'Проверочная ошибка' }).waitFor();
  assert.equal(await panel.evaluate(node => node.list.observedAt), snapshot, 'Error changed freshness');
  assert(await panel.locator('.row').count(), 'Refresh failure hid last-good reports');
  await screenshot('refresh-error.png'); await page.unroute(prefix + '/reports?*');
  await panel.locator('.reports').getByRole('button', { name: 'Повторить чтение', exact: true }).click();
  await panel.getByRole('alert').filter({ hasText: 'Проверочная ошибка' }).waitFor({ state: 'hidden' });
  // Addressed request contents are visible even before AInbox publishes its ID.
  await page.route(prefix + '/processing', route => route.fulfill({ json: { enabled: true, revision: 3, queued: 1, running: 0, observedAt: new Date().toISOString(), error: 'Не выбран AI-профиль. Сохраните модель и продолжите.', decisionExternalId: 'owned-browser-fixture', decisionId: null, decisionStatus: 'Publishing' } }));
  await panel.evaluate(node => node.read('processing')); await panel.getByText('Фоновая проверка остановлена', { exact: true }).waitFor();
  await panel.getByText('Не выбран AI-профиль.', { exact: false }).waitFor();
  assert(await panel.getByRole('button', { name: 'Продолжить исходную проверку', exact: true }).isDisabled(), 'Pretended undelivered approval');
  await screenshot('decision-publishing.png'); await page.unroute(prefix + '/processing');
  await panel.evaluate(node => node.read('processing'));
  // Late old-project replies never replace a newly selected project's list.
  let releaseOld; const oldGate = new Promise(resolve => releaseOld = resolve); let completed; const oldDone = new Promise(resolve => completed = resolve);
  await page.route(prefix + '/reports?*', async route => { const response = await route.fetch(); await oldGate; await route.fulfill({ response }); completed(); });
  await panel.locator('.reports').getByRole('button', { name: 'Обновить', exact: false }).click();
  await panel.getByRole('combobox', { name: 'Проект Boy Scout', exact: true }).selectOption(second);
  await panel.getByRole('heading', { name: 'Отчётов пока нет', exact: true }).waitFor(); releaseOld(); await oldDone; await page.unroute(prefix + '/reports?*');
  assert.equal(await panel.evaluate(node => node.list.items.length), 0);
  await page.reload(); await panel.getByRole('heading', { name: 'Отчётов пока нет', exact: true }).waitFor();
  assert.equal(await panel.getByRole('combobox', { name: 'Проект Boy Scout', exact: true }).inputValue(), second);
  await panel.getByRole('combobox', { name: 'Проект Boy Scout', exact: true }).selectOption(first); await panel.locator('.row').filter({ hasText: title }).click();
  await panel.getByRole('heading', { name: title, exact: true }).waitFor();
  await panel.getByRole('button', { name: 'Импорт прежних данных', exact: false }).click(); await panel.getByLabel('Архив проекта', { exact: true }).waitFor();
  await screenshot('import.png'); await panel.getByRole('button', { name: 'Импорт прежних данных', exact: false }).click();
  const cdp = await context.newCDPSession(page); const { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } }); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } });
  await page.waitForFunction(() => innerWidth < 600); await geometry('narrow'); await screenshot('narrow.png');
  await panel.locator('.detail').scrollIntoViewIfNeeded(); await screenshot('narrow-detail.png', false);
  await page.addStyleTag({ content: 'html { font-size:125% !important; }' }); await geometry('narrow-large-text', 1.25);
  await page.addStyleTag({ content: 'html { font-size:100% !important; }' }); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } }); await cdp.detach();
  await page.waitForFunction(() => innerWidth > 900); await screenshot('final.png');
  assert.deepEqual(errors, []); await writeFile(join(output, 'browser-result.json'), JSON.stringify({ passed: true, errors, writes, checks, independentLoading: true, unknownReceiptRecovery: true, lateReplyGuard: true, uiReviewPending: true }, null, 2));
  console.log('PASS visible maximized Chrome, report/create/history/import/AI request, independent loading/error recovery, unknown receipt and wide/narrow.');
  async function screenshot(name, reset = true) { if (reset) await panel.evaluate(node => { for (let parent = node.parentElement; parent; parent = parent.parentElement) if (parent.scrollHeight > parent.clientHeight) parent.scrollTop = 0; }); await page.screenshot({ path: join(output, name), fullPage: false }); }
  async function geometry(label, scale = 1) {
    const result = await panel.evaluate(node => ({ width: innerWidth, overflow: document.documentElement.scrollWidth > innerWidth + 1, localOverflow: node.scrollWidth > node.clientWidth + 1,
      controls: [...node.shadowRoot.querySelectorAll('input,textarea,select')].map(item => parseFloat(getComputedStyle(item).fontSize)) }));
    assert(!result.overflow && !result.localOverflow, JSON.stringify({ label, result })); assert(result.controls.every(size => size >= 16 * scale), JSON.stringify({ label, result })); checks.push({ label, ...result });
  }
} catch (error) { await writeFile(join(output, 'browser-failure.json'), JSON.stringify({ message: error.message, errors, diagnostics, pages: browser.contexts().flatMap(item => item.pages()).map(page => page.url()) }, null, 2)); for (const page of browser.contexts().flatMap(item => item.pages())) await page.screenshot({ path: join(output, 'failure.png'), timeout: 5000 }).catch(() => {}); throw error; }
finally { await browser.close(); }
