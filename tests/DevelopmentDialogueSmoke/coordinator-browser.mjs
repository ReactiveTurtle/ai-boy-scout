import assert from 'node:assert/strict';
import { writeFile } from 'node:fs/promises';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchChrome } from '../ExternalChatSessionsSmoke/chrome.mjs';
import { saveAiProfile } from '../Fixtures/ai-profile-browser.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [base, output] = process.argv.slice(2);
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/workshop-images-browser-itr048-dc8cee/node_modules/playwright/index.mjs')));
const browser = await launchChrome(chromium, output), context = await browser.newContext({ viewport: null }), page = await context.newPage();
page.setDefaultTimeout(30000);
page.setDefaultNavigationTimeout(60000);
const chat = page.locator('tg-development-chat'), connect = chat.locator('tg-coordinator-connection');
const input = () => chat.getByRole('textbox', { name: 'Сообщение координатору', exact: true });
const errors = [], writes = [], layouts = [], screenshots = [], screenshotErrors = [];
const pendingRequests = new Set(), consoleMessages = [];
const milestones = [], responses = [];
const milestone = async name => { milestones.push({ name, at: new Date().toISOString(), url: page.url() }); await writeFile(resolve(output, 'coordinator-browser-progress.json'), JSON.stringify({ milestones, pendingRequests: [...pendingRequests], responses, errors }, null, 2)); console.log('Chrome coordinator:', name, page.url()); };
page.on('request', request => pendingRequests.add(request.url()));
page.on('requestfinished', request => pendingRequests.delete(request.url()));
page.on('requestfailed', request => pendingRequests.delete(request.url()));
page.on('console', message => consoleMessages.push(message.type() + ': ' + message.text()));
page.on('response', response => responses.push({ url: response.url(), status: response.status() }));
page.on('pageerror', error => errors.push(error.message));
page.on('request', request => { if (request.method() !== 'GET' && request.url().includes('/api/')) writes.push({ path: new URL(request.url()).pathname, body: request.postData() }); });
const fixture = async () => (await fetch(base + '/_fixture/coordinator-state')).json();
async function screenshot(name, timeout = 60000) {
  try { await page.bringToFront(); await page.screenshot({ path: resolve(output, name + '.png'), fullPage: true, timeout }); screenshots.push(name); }
  catch (error) { screenshotErrors.push({ name, error: error.message }); console.error('Screenshot evidence failed:', name, error.message); }
}
async function layout(name, connecting = false) {
  const value = await chat.evaluate((host, connecting) => {
    const root = host.shadowRoot, composer = root.querySelector('.composer').getBoundingClientRect();
    const form = root.querySelector('tg-coordinator-connection')?.shadowRoot;
    return { connecting, overflow: document.documentElement.scrollWidth > innerWidth + 1, composerBottom: composer.bottom, height: innerHeight, textareaSize: getComputedStyle(root.querySelector('textarea')).fontSize,
      factsOverflow: form ? [...form.querySelectorAll('.session-facts, .session-facts dd, .role-warning')].some(node => node.scrollWidth > node.clientWidth + 1) : false };
  }, connecting);
  assert.equal(value.overflow, false, name); if (!connecting) assert(value.composerBottom <= value.height + 1, name);
  assert.equal(value.factsOverflow, false, name + ': connection facts and warning fit without clipping');
  assert.equal(value.textareaSize, name.includes('large') ? '20px' : '16px', name); layouts.push({ name, ...value }); await screenshot(name);
}
try {
  const html = await fetch(base + '/_fixture/coordinator-ui'); assert(html.ok); assert.match(await html.text(), /tg-development-chat/);
  const asset = await fetch(base + '/api/plugins/development-chat/assets/ui/main.js'); assert(asset.ok); assert((await asset.text()).length > 1000);
  await milestone('fixture-http-and-plugin-asset-readable');
  await page.goto(base + '/_fixture/chrome-simple', { waitUntil: 'domcontentloaded' }); await milestone('simple-aspnet-document-loaded');
  await page.goto(base + '/_fixture/coordinator-ui', { waitUntil: 'commit' }); await milestone('coordinator-document-committed');
  await page.waitForLoadState('domcontentloaded'); await milestone('coordinator-domcontentloaded'); await input().waitFor();
  await chat.getByRole('combobox', { name: 'Модель чата', exact: true }).selectOption('fixture/model'); await saveAiProfile(chat);
  const keptDraft = 'Продолжим прежнее обсуждение — это сообщение координатору', oldDraft = 'Сохранённый черновик прежнего режима';
  await input().fill(keptDraft);
  await chat.evaluate((host, oldDraft) => { const link = '11111111-2222-4333-8444-555555555555'; localStorage.setItem(host.storage + ':external:link', link); localStorage.setItem(host.storage + ':external:draft:' + link, oldDraft); }, oldDraft);
  await chat.getByRole('button', { name: 'Подключить чат OpenCode', exact: true }).click();
  assert.equal(await connect.getByRole('textbox', { name: 'Сохранённый черновик OpenCode', exact: true }).inputValue(), oldDraft);
  await connect.getByRole('button', { name: 'Добавить в черновик координатора', exact: true }).click();
  await connect.getByRole('button', { name: 'Добавить в черновик координатора', exact: true }).click();
  await connect.getByRole('button', { name: 'Закрыть подключение', exact: true }).click();
  assert.equal(await input().inputValue(), keptDraft + '\n\n' + oldDraft, 'Legacy draft is accessible and explicitly appended once without overwriting the product draft or sending it');
  const draft = keptDraft + '\n\n' + oldDraft;
  await chat.getByRole('button', { name: 'Подключить чат OpenCode', exact: true }).click();
  await connect.getByRole('textbox', { name: 'Session ID OpenCode', exact: true }).fill('ses_missing');
  await connect.getByRole('button', { name: 'Проверить ID', exact: true }).click(); await connect.getByRole('alert').waitFor();
  await connect.getByRole('textbox', { name: 'Session ID OpenCode', exact: true }).fill('ses_ui_coordinator');
  const before = await fixture();
  await page.route('**/external/preview?*', async route => {
    const response = await route.fetch(); const data = await response.json();
    await route.fulfill({ response, json: { ...data, state: 'Running', title: 'Очень длинное название существующего разговора для проверки сохранения полного текста и доступности подтверждения', model: 'fixture/очень-длинное-название-модели-и-профиля-обработки-без-сокрытия-значения' } });
  }, { times: 1 });
  await connect.getByRole('button', { name: 'Проверить ID', exact: true }).click();
  const unavailableConfirm = connect.getByRole('button', { name: 'Сделать чатом координатора', exact: true });
  await unavailableConfirm.waitFor(); assert(await unavailableConfirm.isDisabled(), 'Busy preview cannot adopt a session despite the stronger primary action.');
  await connect.getByText('Завершите текущую работу или восстановите сессию из архива в OpenCode, затем повторите проверку ID.', { exact: true }).waitFor();
  await layout('coordinator-connect-busy', true);
  assert.deepEqual(await fixture(), before, 'Busy preview and layout checks do not change policy or call model');
  await connect.getByRole('button', { name: 'Проверить ID', exact: true }).click();
  const confirm = connect.getByRole('button', { name: 'Сделать чатом координатора', exact: true }); await confirm.waitFor();
  await connect.getByText('Продолжить прежний разговор', { exact: true }).waitFor();
  assert.match(await connect.locator('.role-warning').innerText(), /в том числе при открытии из OpenCode/);
  assert.equal(await connect.locator('.role-warning > .material-symbols-rounded').textContent(), 'warning');
  assert.equal(await connect.locator('.role-warning > .material-symbols-rounded').getAttribute('aria-hidden'), 'true');
  assert.deepEqual(await connect.locator('.session-facts dt > span:not(.material-symbols-rounded)').allTextContents(), ['Сессия', 'Worktree', 'Модель']);
  assert.deepEqual(await connect.locator('.session-facts dd').allTextContents(), ['ses_ui_coordinator', await chat.evaluate(host => host.directory), 'fixture/model']);
  const primary = await confirm.evaluate(node => ({ background: getComputedStyle(node).backgroundColor, foreground: getComputedStyle(node).color }));
  assert.deepEqual(primary, { background: 'rgb(36, 107, 69)', foreground: 'rgb(255, 255, 255)' }, 'Primary action uses the established high-contrast accent, not a premature success state.');
  assert.deepEqual(await fixture(), before, 'Preview does not change policy, create sessions or call model'); await layout('coordinator-connect-wide', true);
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } }); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } });
  await page.waitForFunction(() => innerWidth < 650); await page.evaluate(() => document.documentElement.style.fontSize = '125%');
  await page.bringToFront();
  await confirm.scrollIntoViewIfNeeded(); await confirm.focus();
  const bounds = await confirm.boundingBox(); assert(bounds.y >= 0 && bounds.y + bounds.height <= await page.evaluate(() => innerHeight + 1));
  await layout('coordinator-connect-large', true);
  await page.evaluate(() => document.documentElement.style.fontSize = '100%'); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  await page.bringToFront();
  let releaseHistory;
  const historyReady = new Promise(resolve => { releaseHistory = resolve; });
  const delayFirstHistory = async route => { await historyReady; await route.continue(); };
  await page.route('**/coordinator/history?*', delayFirstHistory, { times: 1 });
  await page.route('**/coordinator/connection', async route => { const response = await route.fetch(); await response.dispose(); await route.abort('failed'); }, { times: 1 });
  await confirm.click(); await connect.getByRole('button', { name: 'Проверить исходное подключение', exact: true }).click();
  await input().waitFor({ state: 'visible' });
  assert.equal(await input().inputValue(), draft);
  assert(await input().isEnabled(), 'Composer becomes usable before the independent native history response.');
  await chat.locator('tg-coordinator-history').getByRole('status', { name: 'Загрузка контекста подключённого чата', exact: true }).waitFor();
  releaseHistory();
  await chat.getByText('Прежний контекст разговора', { exact: true }).waitFor();
  assert.equal(await chat.locator('#external-message').count(), 0);
  assert.equal(await chat.getByRole('button', { name: 'Отправить в OpenCode', exact: true }).count(), 0);
  const adopted = await fixture(); assert.equal(adopted.policyPatches, before.policyPatches + 1); assert.equal(adopted.sends, before.sends); assert.equal(adopted.nativeSessions, before.nativeSessions);
  await chat.getByRole('button', { name: 'Отправить', exact: true }).click();
  await chat.getByRole('article', { name: 'Ответ координатора', exact: true }).waitFor();
  assert.equal((await fixture()).lastSession, 'ses_ui_coordinator'); assert.equal((await fixture()).sends, before.sends + 1);
  assert.equal(writes.filter(item => /\/external\/links\/.*\/sends/.test(item.path)).length, 0, 'No direct-send bypass');
  await layout('coordinator-connected-wide');
  await input().fill('Черновик переживает перезагрузку'); await page.reload(); await input().waitFor();
  assert.equal(await input().inputValue(), 'Черновик переживает перезагрузку'); await chat.getByText('Прежний контекст разговора', { exact: true }).waitFor();
  assert.equal((await fixture()).sends, before.sends + 1, 'Reload does not resubmit');
  const failedHistory = route => route.fulfill({ status: 503, contentType: 'application/json', body: JSON.stringify({ error: 'История временно недоступна' }) });
  await page.route('**/coordinator/history?*', failedHistory); await chat.getByRole('button', { name: 'Обновить историю', exact: true }).click();
  await chat.getByRole('alert').filter({ hasText: 'История временно недоступна' }).waitFor(); assert(await input().isEnabled());
  await input().fill('Ввод доступен при ошибке истории'); await page.unroute('**/coordinator/history?*', failedHistory);
  await chat.getByRole('button', { name: 'Повторить чтение истории', exact: true }).click();
  await chat.getByRole('alert').filter({ hasText: 'История временно недоступна' }).waitFor({ state: 'hidden' });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } }); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } });
  await page.waitForFunction(() => innerWidth < 650); await layout('coordinator-connected-narrow'); await page.evaluate(() => document.documentElement.style.fontSize = '125%'); await layout('coordinator-connected-large');
  assert.deepEqual(errors, []);
  assert.deepEqual(screenshotErrors, [], 'Every required visual state must be captured; screenshot failures do not skip independent functional checks or count as PASS.');
  await writeFile(resolve(output, 'coordinator-browser-result.json'), JSON.stringify({ passed: true, independentHistoryDelay: true, layouts, screenshots, errors, writes, actual: await fixture() }, null, 2));
  console.log('PASS visible Chrome: existing session becomes coordinator, explicit role consent, shared history, same-session product processing, one composer, exact loss recovery, draft/reload/history error, wide/narrow/125%. ' + output);
} catch (error) {
  await writeFile(resolve(output, 'coordinator-browser-failure.json'), JSON.stringify({ error: error.stack, url: page.url(), milestones, layouts, screenshots, screenshotErrors, responses, pendingRequests: [...pendingRequests], consoleMessages, errors, writes }, null, 2));
  try { await screenshot('coordinator-browser-failure', 5000); } catch { }
  throw error;
} finally { await browser.close(); }
