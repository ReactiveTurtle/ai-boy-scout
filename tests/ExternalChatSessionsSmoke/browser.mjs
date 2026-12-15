import assert from 'node:assert/strict';
import { writeFile } from 'node:fs/promises';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchChrome } from './chrome.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [base, projectId, directory, output] = process.argv.slice(2);
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const root = await fetch(base); assert(root.ok, 'Fixture HTML is reachable before opening Chrome'); assert.match(await root.text(), /tg-development-chat/);
const browser = await launchChrome(chromium, output);
const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(25000); page.setDefaultNavigationTimeout(60000);
const errors = [], layouts = []; page.on('pageerror', error => errors.push(error.message));
const pendingRequests = new Set(), consoleMessages = [];
page.on('request', request => pendingRequests.add(request.url()));
page.on('requestfinished', request => pendingRequests.delete(request.url()));
page.on('requestfailed', request => pendingRequests.delete(request.url()));
page.on('console', message => consoleMessages.push(message.type() + ': ' + message.text()));
const parent = page.locator('tg-development-chat'), chat = parent.locator('tg-external-chat');
const button = name => chat.getByRole('button', { name, exact: true });
const input = () => chat.getByRole('textbox', { name: 'Сообщение в OpenCode', exact: true });
const fixture = async () => (await fetch(base + '/fixture')).json();
async function post(path) { const response = await fetch(base + path, { method: 'POST' }); assert(response.ok); }
async function layout(name) {
  await page.screenshot({ path: resolve(output, name + '.png'), timeout: 60000 });
  const geometry = await chat.evaluate(host => ({ overflow: document.documentElement.scrollWidth > innerWidth + 1,
    transcript: host.shadowRoot.querySelector('.transcript-wrap').getBoundingClientRect().height,
    composerBottom: host.shadowRoot.querySelector('.composer')?.getBoundingClientRect().bottom ?? 0,
    editing: host.editing,
    sizes: [...host.shadowRoot.querySelectorAll('input,textarea')].filter(node => node.getClientRects().length).map(node => getComputedStyle(node).fontSize) }));
  layouts.push({ name, ...geometry }); assert.equal(geometry.overflow, false, name); if (!geometry.editing) assert(geometry.transcript >= 70, name + ': history area'); assert(geometry.composerBottom <= await page.evaluate(() => innerHeight + 1), name);
  assert(geometry.sizes.every(size => size === '16px'), name + ': typography');
}
try {
  const connectionPattern = '**/external/connection?*';
  const failedConnection = route => route.fulfill({ status: 503, contentType: 'application/json', body: JSON.stringify({ error: 'Контролируемая ошибка чтения сохранённого подключения' }) });
  await page.route(connectionPattern, failedConnection);
  await page.goto(base, { waitUntil: 'domcontentloaded' });
  await chat.getByRole('alert').filter({ hasText: 'Контролируемая ошибка чтения сохранённого подключения' }).waitFor();
  assert.equal(await chat.getByRole('textbox', { name: 'Session ID OpenCode', exact: true }).count(), 0, 'Read failure must not look like unconfigured setup');
  const errorBox = await chat.getByRole('alert').evaluate(node => ({ width: node.getBoundingClientRect().width, height: node.getBoundingClientRect().height, windowWidth: innerWidth, windowHeight: innerHeight }));
  assert(errorBox.width > errorBox.windowWidth * .8 && errorBox.height < errorBox.windowHeight * .4, 'Connection alert must use the available width, not collapse into a vertical text column');
  await page.screenshot({ path: resolve(output, 'external-chat-connection-error.png'), timeout: 60000 });
  await page.unroute(connectionPattern, failedConnection);
  let releaseConnection, enteredConnection, finishedConnection;
  const connectionGate = new Promise(resolve => releaseConnection = resolve), connectionHeld = new Promise(resolve => enteredConnection = resolve), connectionFinished = new Promise(resolve => finishedConnection = resolve);
  const slowConnection = async route => { enteredConnection(); await connectionGate; try { await route.continue(); } finally { finishedConnection(); } };
  await page.route(connectionPattern, slowConnection);
  await button('Повторить чтение подключения').click(); await connectionHeld;
  try {
    assert.equal(await chat.getByRole('textbox', { name: 'Session ID OpenCode', exact: true }).count(), 0);
    assert.equal(await parent.getByRole('button', { name: 'История и процессы TodoGraph', exact: true }).isEnabled(), true, 'Independent navigation stays available');
    await chat.getByRole('button', { name: 'Читаем подключение', exact: true }).waitFor();
    assert.equal(await chat.getByRole('button', { name: 'Читаем подключение', exact: true }).isEnabled(), false, 'Duplicate read is guarded locally');
  } finally { releaseConnection(); await connectionFinished; await page.unroute(connectionPattern, slowConnection); }
  await chat.getByRole('textbox', { name: 'Session ID OpenCode', exact: true }).waitFor(); await layout('external-chat-initial');
  await chat.getByRole('textbox', { name: 'Session ID OpenCode', exact: true }).fill('ses_missing'); await button('Проверить ID').click();
  await chat.getByRole('alert').filter({ hasText: 'Сессия не найдена' }).waitFor(); await page.reload();
  assert.equal(await chat.getByRole('textbox', { name: 'Session ID OpenCode', exact: true }).inputValue(), 'ses_missing');
  await chat.getByRole('textbox', { name: 'Session ID OpenCode', exact: true }).fill('ses_foreign'); await button('Проверить ID').click();
  await chat.getByRole('alert').filter({ hasText: 'не подтверждён как доступный worktree выбранного проекта' }).waitFor(); assert.equal(await button('Подключить этот чат').count(), 0);
  await chat.getByRole('textbox', { name: 'Session ID OpenCode', exact: true }).fill('ses_ui'); await button('Проверить ID').click();
  await button('Подключить этот чат').waitFor(); const beforeAttach = await fixture();
  assert.notEqual(beforeAttach.nativeDirectory, directory, 'Fixture must use a main session in another worktree');
  assert.equal(await chat.locator('.preview [data-directory=worktree]').textContent(), directory);
  assert.equal(await chat.locator('.preview [data-directory=session]').textContent(), beforeAttach.nativeDirectory);
  await chat.getByText('Подключение не переносит сессию.', { exact: false }).waitFor();
  await page.screenshot({ path: resolve(output, 'external-chat-context-preview.png'), timeout: 60000 });
  await button('Подключить этот чат').click();
  await chat.getByRole('heading', { name: 'Сохранённый ответ', exact: true }).waitFor(); assert.equal((await fixture()).sends, beforeAttach.sends);
  assert.equal(await chat.locator('.session-context').count(), 0);
  await button('Настройки').click();
  assert.equal(await chat.locator('.connection-details [data-directory=worktree]').textContent(), directory);
  assert.equal(await chat.locator('.connection-details [data-directory=session]').textContent(), beforeAttach.nativeDirectory);
  await button('Вернуться к переписке').click();
  const toolSample = chat.locator('[data-native-message-id=msg_appearance_tools]');
  await toolSample.locator('.tool-name').filter({ hasText: /^read$/ }).waitFor();
  assert.deepEqual(await toolSample.locator('.tool-name').allTextContents(), ['read', 'legacy-tool', 'execute', 'future-tool']);
  assert.deepEqual(await toolSample.locator('.tool-state').allTextContents(), ['Завершено', 'Ожидает выполнения', 'Ошибка', 'future-state']);
  assert.equal(await toolSample.locator('.tool-target').innerText(), 'src/длинное-название-каталога/сохранённое-сообщение.md');
  await toolSample.getByRole('alert').filter({ hasText: 'Контролируемая ошибка инструмента' }).waitFor();
  const markdownSample = chat.locator('[data-native-message-id=msg_appearance_markdown]');
  assert.equal(await markdownSample.locator('pre code').innerText(), "const message = '<script>not executable</script>';");
  assert.equal(await markdownSample.locator('script').count(), 0);
  assert.equal(await markdownSample.locator('li').count(), 2);
  assert.equal(await markdownSample.locator('tbody td').count(), 2);
  const messageStyles = await chat.evaluate(host => {
    const root = host.shadowRoot, styles = node => { const css = getComputedStyle(node); return { background: css.backgroundColor, border: css.borderLeftWidth, size: css.fontSize }; };
    return { input: styles(root.querySelector('.message.input')), assistant: styles(root.querySelector('.message.assistant')),
      body: styles(root.querySelector('.message .markdown')), tool: styles(root.querySelector('.tool')), role: root.querySelector('.message.input .meta strong').textContent };
  });
  assert.equal(messageStyles.assistant.background, 'rgba(0, 0, 0, 0)');
  assert.equal(messageStyles.assistant.border, '0px'); assert.equal(messageStyles.input.border, '0px');
  assert.equal(messageStyles.body.size, '16px'); assert.equal(messageStyles.tool.size, '14px');
  assert.equal(messageStyles.role, 'Входное сообщение');
  await toolSample.scrollIntoViewIfNeeded();
  await page.screenshot({ path: resolve(output, 'external-chat-flat-tools.png'), timeout: 60000 });
  await markdownSample.scrollIntoViewIfNeeded();
  await page.screenshot({ path: resolve(output, 'external-chat-flat-markdown.png'), timeout: 60000 });
  const nativeLink = await chat.evaluate(host => host.link), linkRoute = base + `/api/plugins/development-chat/projects/${projectId}/external/links/${nativeLink.linkId}`;
  for (const [state, label] of [['Running', 'Агент работает'], ['Archived', 'Архив']]) {
    const routeState = route => route.fulfill({ json: { ...nativeLink, session: { ...nativeLink.session, state } } });
    await page.route(linkRoute, routeState); await button('Обновить чат OpenCode').click();
    await chat.locator('.session-heading .state').filter({ hasText: label }).waitFor();
    await page.unroute(linkRoute, routeState);
  }
  const historyRoute = linkRoute + '/messages*';
  const historyError = route => route.fulfill({ status: 503, json: { error: 'Контролируемая ошибка чтения истории' } });
  await page.route(historyRoute, historyError); await button('Обновить чат OpenCode').click();
  await chat.getByRole('alert').filter({ hasText: 'История не обновлена' }).waitFor();
  await page.waitForFunction(host => !host.reading, await chat.elementHandle());
  const lastGood = await chat.locator('.last-updated').getAttribute('datetime');
  await button('Обновить чат OpenCode').click(); await page.waitForFunction(host => !host.reading, await chat.elementHandle());
  assert.equal(await chat.locator('.last-updated').getAttribute('datetime'), lastGood);
  assert(await chat.locator('.message').count() >= 4, 'Read failure keeps the last successful history.');
  await page.screenshot({ path: resolve(output, 'external-chat-header-read-error.png'), timeout: 60000 });
  await page.unroute(historyRoute, historyError); await button('Обновить чат OpenCode').click();
  await page.waitForFunction(host => !host.reading && !host.readError, await chat.elementHandle());
  await input().fill('Несохранённое сообщение в прежний чат\n');
  await parent.getByRole('button', { name: 'История и процессы TodoGraph', exact: true }).click();
  await parent.getByRole('textbox', { name: 'Сообщение координатору', exact: true }).waitFor();
  await parent.getByRole('button', { name: 'Чат OpenCode', exact: true }).click(); await input().waitFor(); assert.equal(await input().inputValue(), 'Несохранённое сообщение в прежний чат\n');
  await page.reload(); await input().waitFor(); assert.equal(await input().inputValue(), 'Несохранённое сообщение в прежний чат\n');
  const before = await fixture(); await button('Отправить в OpenCode').click(); await chat.getByText('Сообщение принято OpenCode', { exact: true }).waitFor();
  await chat.getByText('Продолжение той же сессии: Несохранённое сообщение в прежний чат', { exact: true }).waitFor();
  assert.equal((await fixture()).sends, before.sends + 1); assert.equal((await fixture()).coordinatorSends, 0); assert.equal(await input().inputValue(), '');
  await post('/fixture/external-message'); await button('Обновить чат OpenCode').click();
  await chat.getByText('Сообщение из другого клиента OpenCode', { exact: true }).waitFor();
  const second = await browser.newContext({ viewport: null });
  try {
    const other = await second.newPage(); await other.goto(base, { waitUntil: 'domcontentloaded', timeout: 60000 });
    const otherChat = other.locator('tg-development-chat').locator('tg-external-chat');
    await otherChat.getByRole('textbox', { name: 'Сообщение в OpenCode', exact: true }).waitFor();
    await otherChat.getByText('Сообщение из другого клиента OpenCode', { exact: true }).waitFor();
    assert.equal(await otherChat.getByRole('textbox', { name: 'Session ID OpenCode', exact: true }).count(), 0, 'Completed setup must open the conversation in a fresh browser context');
  } finally { await second.close(); await page.bringToFront(); }
  await layout('external-chat-wide');
  // Lost HTTP response after the server queues a prompt: original journal is reconciled, never a new message.
  await page.route('**/external/links/*/sends', async route => { const response = await route.fetch(); await response.dispose(); await route.abort('failed'); }, { times: 1 });
  await input().fill('Сообщение с потерянной HTTP-квитанцией'); const lostBefore = await fixture(); await button('Отправить в OpenCode').click();
  await button('Проверить исходную отправку').waitFor(); await button('Проверить исходную отправку').click();
  await chat.getByText('Сообщение принято OpenCode', { exact: true }).waitFor();
  await page.waitForFunction(() => !document.querySelector('tg-development-chat')?.shadowRoot.querySelector('tg-external-chat')?.pending);
  assert.equal((await fixture()).sends, lostBefore.sends + 1);
  // Recoverable rejection before native admission: content and address of AInbox decision visible at the operation.
  await post('/fixture/fail-next'); await input().fill('Повтор после решения через AInbox'); await button('Отправить в OpenCode').click();
  await chat.getByText('Нужно решение об отправке', { exact: true }).waitFor(); await button('Проверить и повторить').waitFor();
  assert.match(await chat.locator('.receipt').innerText(), /Это может запустить агента/); await layout('external-chat-waiting');
  await button('Проверить и повторить').click(); await chat.getByText('Сообщение принято OpenCode', { exact: true }).waitFor();
  // Actual addressed permission view/reply goes through the host capability to the AInbox fixture.
  await post('/fixture/permission'); await button('Обновить чат OpenCode').click();
  await chat.getByRole('region', { name: 'Запрос разрешения OpenCode', exact: true }).waitFor();
  assert.match(await chat.locator('.permission').innerText(), /Отказ отклонит все текущие запросы/);
  await layout('external-chat-permission'); await button('Разрешить один раз').click();
  await chat.getByRole('region', { name: 'Запрос разрешения OpenCode', exact: true }).waitFor({ state: 'hidden' });
  assert.equal((await (await fetch(base + '/fixture/permission')).json()).decision, 'once');
  await input().fill('Черновик переживает медленное чтение');
  let release; const gate = new Promise(resolve => release = resolve); let heldResolve; const held = new Promise(resolve => heldResolve = resolve);
  const slow = async route => { heldResolve(); await gate; await route.continue(); };
  await page.route('**/external/links/*/messages', slow); await button('Обновить чат OpenCode').click(); await held;
  try {
    assert.equal(await input().isEnabled(), true); await input().fill('Ввод доступен во время фонового чтения');
    assert(await chat.getByText('Начало разговора в OpenCode', { exact: true }).count());
    assert.equal(await chat.locator('.transcript [role=status]').count(), 0);
  } finally { release(); await page.unrouteAll({ behavior: 'wait' }); }
  await page.waitForFunction(() => !document.querySelector('tg-development-chat').shadowRoot.querySelector('tg-external-chat').reading);
  const errorRoute = route => route.fulfill({ status: 503, contentType: 'application/json', body: JSON.stringify({ error: 'Контролируемая ошибка истории' }) });
  await page.route('**/external/links/*/messages', errorRoute); await button('Обновить чат OpenCode').click();
  await chat.getByRole('alert').filter({ hasText: 'Контролируемая ошибка истории' }).waitFor();
  assert.equal(await input().inputValue(), 'Ввод доступен во время фонового чтения'); assert(await chat.getByText('Начало разговора в OpenCode', { exact: true }).count());
  await page.unroute('**/external/links/*/messages', errorRoute); await button('Повторить чтение истории').click();
  await chat.getByRole('alert').filter({ hasText: 'Контролируемая ошибка истории' }).waitFor({ state: 'hidden' });
  await button('Настройки').click(); await layout('external-chat-settings');
  assert(await button('Проверить ID').isVisible(), 'The main connection action is visible without a hidden settings section');
  await button('Вернуться к переписке').click();
  await button('Настройки').click(); await chat.getByRole('textbox', { name: 'Session ID OpenCode', exact: true }).fill('ses_existing'); await button('Проверить ID').click(); await button('Подключить этот чат').click();
  await chat.locator('.session-heading h2').filter({ hasText: 'ses_existing' }).waitFor(); await chat.getByText('Продолжить прежний разговор', { exact: true }).waitFor();
  await page.waitForFunction(() => { const host = document.querySelector('tg-development-chat').shadowRoot.querySelector('tg-external-chat'); return host.transcript !== null && !host.reading; });
  await layout('external-chat-final');
  assert.deepEqual(errors, []); await writeFile(resolve(output, 'browser-result.json'), JSON.stringify({ passed: true, layouts, errors, ...await fixture() }, null, 2));
  console.log('PASS visible maximized Chrome external chat: attach/native history/send, external-client history, durable selection/new browser context, loss recovery without duplicate, addressed decision/permission, independent background reads, errors/drafts/mode/reload. ' + output);
} catch (error) {
  await writeFile(resolve(output, 'browser-failure.json'), JSON.stringify({ error: error.stack, url: page.url(), pendingRequests: [...pendingRequests], consoleMessages, errors }, null, 2));
  try { await page.screenshot({ path: resolve(output, 'browser-failure.png'), fullPage: true, timeout: 5000 }); } catch { /* Preserve diagnostics even when a hung document cannot paint. */ }
  throw error;
} finally { await browser.close(); }
