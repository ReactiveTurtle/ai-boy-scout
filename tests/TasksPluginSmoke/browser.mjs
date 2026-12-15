import assert from 'node:assert/strict';
import { writeFile } from 'node:fs/promises';
import { join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchTasksChrome } from './chrome.mjs';
import { verifySource } from './source-browser.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.PLAYWRIGHT_MODULE) throw new Error(`Use invoke-verify.ps1 and PLAYWRIGHT_MODULE (verify=${!!process.env.BOY_SCOUT_VERIFY_SESSION}, playwright=${!!process.env.PLAYWRIGHT_MODULE}).`);
const [base, first, second, jiraUrl, output] = process.argv.slice(2);
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
const chrome = await launchTasksChrome(chromium, output, 'tasks-browser'); const browser = chrome.browser;
const errors = [], writes = [], checks = [];
const secret = 'owned-fixture-token-not-a-real-credential-7d3e61bf';
try {
  const context = await browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  await context.route('**/*', route => {
    const request = route.request(), url = new URL(request.url());
    if (url.origin !== base) return route.abort();
    if (request.method() !== 'GET') {
      assert(url.pathname.startsWith('/api/plugins/tasks/projects/'), 'Unexpected browser write ' + url.pathname);
    }
    return route.continue();
  });
  const page = await context.newPage(); page.setDefaultTimeout(20000); page.on('pageerror', error => errors.push(error.message));
  page.on('request', request => { if (request.method() !== 'GET') writes.push({ path: new URL(request.url()).pathname }); });
  const prefix = `${base}/api/plugins/tasks/projects/${first}`;
  let releaseJira; const jiraGate = new Promise(resolve => releaseJira = resolve);
  await page.route(prefix + '/jira', async route => { if (route.request().method() === 'GET') await jiraGate; await route.continue(); });
  await page.goto(base + '/extensions/tasks');
  const panel = page.locator('tg-tasks');
  await page.getByRole('link', { name: 'Задачи', exact: true }).waitFor();
  assert.equal(await page.getByRole('heading', { name: 'Задачи', exact: true }).count(), 1, 'Host and plugin duplicate the page heading');
  assert.equal(await panel.evaluate(node => node.view), 'initial', 'Entry must wait for actual setup state, not infer completion');
  await panel.getByRole('button', { name: 'Задачи', exact: true }).click();
  await panel.locator('.task-row').first().waitFor();
  assert.equal(await panel.evaluate(node => node.jira), null, 'Tasks waited for Jira mega-operation');
  await panel.getByRole('button', { name: 'Настройки', exact: true }).click();
  await panel.getByRole('status', { name: 'Загрузка настроек Jira', exact: true }).waitFor();
  await screenshot('jira-loading.png'); releaseJira(); await panel.getByRole('textbox', { name: 'JIRA_BASE_URL', exact: true }).waitFor(); await page.unroute(prefix + '/jira');
  await panel.getByRole('button', { name: 'Задачи', exact: true }).click();
  await panel.locator('.task-row').filter({ hasText: 'Задача без worktree' }).click();
  await panel.locator('.description').filter({ hasText: '<img src=x onerror=alert(1)>' }).waitFor();
  assert.equal(await panel.locator('.description img').count(), 0, 'Description is executable HTML');
  await panel.getByRole('button', { name: 'Новая задача', exact: true }).first().click();
  const title = 'Длинное русское название задачи: независимое исследование требований без создания рабочей копии';
  await panel.getByRole('textbox', { name: 'Название задачи', exact: true }).fill(title);
  await panel.getByRole('textbox', { name: 'Описание задачи', exact: true }).fill('Сохранить задачу отдельно от worktree.\nПроверить длинный текст и доступность действий.');
  // Dispatch two immediate submits before SHA-256 resolves: only one HTTP mutation is allowed.
  let releaseCreate; const createGate = new Promise(resolve => releaseCreate = resolve);
  await page.route(prefix + '/tasks', async route => { if (route.request().method() === 'POST') await createGate; await route.continue(); });
  const before = writes.length;
  const submitted = page.waitForRequest(request => request.method() === 'POST' && request.url() === prefix + '/tasks');
  await panel.evaluate(node => { const form = node.shadowRoot.querySelector('form'); form.dispatchEvent(new Event('submit', { cancelable: true })); form.dispatchEvent(new Event('submit', { cancelable: true })); });
  await page.waitForFunction(() => document.querySelector('tg-tasks').actions.tasks && !!document.querySelector('tg-tasks').pendingActions.tasks);
  await submitted;
  assert.equal(writes.length - before, 1, 'Double submit created duplicate POST');
  assert(await panel.getByRole('combobox', { name: 'Проект задач', exact: true }).isEnabled(), 'Mutation blocked independent project navigation');
  releaseCreate(); await panel.locator('.task-detail h2').filter({ hasText: title }).waitFor(); await page.unroute(prefix + '/tasks');
  await panel.getByRole('combobox', { name: 'Worktree задачи', exact: true }).selectOption({ index: 1 });
  await panel.getByRole('button', { name: 'Сохранить связь', exact: true }).click();
  await panel.getByRole('link', { name: 'Открыть worktree', exact: false }).waitFor();
  const linkedDirectory = await panel.evaluate(node => node.linkDraft);
  assert.equal(await panel.getByRole('combobox', { name: 'Worktree задачи', exact: true }).inputValue(), linkedDirectory);
  await panel.locator('.worktree-path').waitFor();
  await geometry('wide-tasks'); await screenshot('wide-tasks.png');
  await page.route(prefix + '/worktrees', route => route.fulfill({ json: { loaded: false, pluginId: null, items: [], observedAt: null, error: 'Источник worktree отключён. Проверьте плагины проекта.' } }));
  await panel.getByRole('button', { name: 'Обновить каталог worktree', exact: true }).click();
  await panel.getByText('Источник worktree отключён.', { exact: false }).waitFor();
  assert.equal(await panel.getByRole('combobox', { name: 'Worktree задачи', exact: true }).inputValue(), linkedDirectory, 'Missing optional source erased selected link');
  assert.equal(await panel.locator('.task-row').count(), 3, 'Optional source failure hid tasks');
  await screenshot('worktree-source-unavailable.png'); await page.unroute(prefix + '/worktrees');
  await panel.getByRole('button', { name: 'Обновить каталог worktree', exact: true }).click();
  await page.waitForFunction(() => document.querySelector('tg-tasks').catalog?.loaded);
  assert.equal(await panel.getByRole('combobox', { name: 'Worktree задачи', exact: true }).inputValue(), linkedDirectory, 'Options refresh reset native selection');
  const snapshot = await panel.evaluate(node => node.observedAt);
  const failure = route => route.fulfill({ status: 503, json: { error: 'Проверочная ошибка чтения' } });
  await page.route(prefix + '/tasks', failure);
  await panel.getByRole('searchbox').fill('Длинное');
  await panel.locator('.task-list').getByRole('button', { name: 'Обновить', exact: false }).click();
  await panel.getByRole('alert').waitFor(); assert.equal(await panel.getByRole('searchbox').inputValue(), 'Длинное');
  assert.equal(await panel.evaluate(node => node.observedAt), snapshot, 'Error changed freshness timestamp');
  assert(await panel.locator('.task-row').count(), 'Refresh failure erased list');
  await screenshot('tasks-refresh-error.png'); await page.unroute(prefix + '/tasks');
  await panel.locator('.task-list').getByRole('button', { name: 'Обновить', exact: false }).click(); await panel.getByRole('alert').waitFor({ state: 'hidden' });
  await panel.getByRole('searchbox').fill('');
  // Complete an old project read only after the new project has loaded.
  let releaseOld; const oldGate = new Promise(resolve => releaseOld = resolve); let oldHandled; const oldDone = new Promise(resolve => oldHandled = resolve);
  await page.route(prefix + '/tasks', async route => { const response = await route.fetch(); await oldGate; await route.fulfill({ response }); oldHandled(); });
  await panel.locator('.task-list').getByRole('button', { name: 'Обновить', exact: false }).click();
  await panel.getByRole('combobox', { name: 'Проект задач', exact: true }).selectOption(second);
  await panel.getByRole('button', { name: 'Задачи', exact: true }).click();
  await panel.getByText('Задач пока нет', { exact: true }).waitFor(); releaseOld(); await oldDone; await page.unroute(prefix + '/tasks');
  assert.equal(await panel.evaluate(node => node.items.length), 0, 'Old project response overwrote new project');
  await page.reload(); await panel.getByRole('button', { name: 'Задачи', exact: true }).click(); await panel.getByText('Задач пока нет', { exact: true }).waitFor();
  assert.equal(await panel.getByRole('combobox', { name: 'Проект задач', exact: true }).inputValue(), second, 'Restored project differs from native select');
  await panel.getByRole('combobox', { name: 'Проект задач', exact: true }).selectOption(first); await panel.getByRole('button', { name: 'Задачи', exact: true }).click(); await panel.locator('.task-row').first().waitFor();
  await panel.getByRole('button', { name: 'Настройки', exact: true }).click();
  const url = panel.getByRole('textbox', { name: 'JIRA_BASE_URL', exact: true }); await url.waitFor();
  await url.fill(jiraUrl); await panel.getByLabel('JIRA_TOKEN', { exact: true }).fill(secret);
  assert(await panel.getByRole('button', { name: 'Проверить подключение', exact: false }).isDisabled());
  // The host commits, but the browser receives no response. Reconcile after navigation/reload, never resend.
  let lostRequest;
  await page.route(prefix + '/jira', async route => {
    if (route.request().method() !== 'POST') return route.continue();
    lostRequest = JSON.parse(route.request().postData()).requestId; const response = await route.fetch(); assert.equal(response.status(), 200); await route.abort('failed');
  });
  await panel.getByRole('button', { name: 'Сохранить настройки', exact: false }).click();
  await panel.getByRole('alert').waitFor(); assert(lostRequest);
  const saved = await panel.evaluate(node => sessionStorage.getItem(node.storage() + ':pending'));
  assert(saved.includes(lostRequest) && !saved.includes(secret), 'Pending stored plaintext credential');
  assert(!(await page.evaluate(() => JSON.stringify({ ...sessionStorage, ...localStorage }))).includes(secret), 'Secret in browser storage');
  await screenshot('jira-unknown.png'); await page.unroute(prefix + '/jira');
  const count = writes.filter(row => row.path.endsWith('/jira')).length;
  await page.reload(); await panel.getByRole('button', { name: 'Задачи', exact: true }).click(); await panel.locator('.task-row').first().waitFor();
  await page.waitForFunction(() => !document.querySelector('tg-tasks').pendingActions.jira);
  assert.equal(writes.filter(row => row.path.endsWith('/jira')).length, count, 'Unknown mutation was resent');
  await panel.getByRole('button', { name: 'Настройки', exact: true }).click(); await url.waitFor();
  assert.equal(await panel.getByLabel('JIRA_TOKEN', { exact: true }).inputValue(), '', 'Recovered secret not cleared');
  await panel.getByRole('button', { name: 'Проверить подключение', exact: false }).click();
  await panel.getByText('Доступ подтверждён', { exact: true }).waitFor(); await geometry('wide-jira'); await screenshot('wide-jira.png');
  await page.route(prefix + '/jira/check', async route => route.fulfill({ json: { connected: false, message: 'Jira отклонила Bearer-токен. Проверьте персональный токен и его доступ.', revision: await panel.evaluate(node => node.jira.revision) } }));
  await panel.getByRole('button', { name: 'Проверить подключение', exact: false }).click();
  await panel.getByText('Нужно проверить подключение', { exact: true }).waitFor(); await screenshot('jira-auth-error.png');
  await page.unroute(prefix + '/jira/check'); await panel.getByRole('button', { name: 'Проверить подключение', exact: false }).click(); await panel.getByText('Доступ подтверждён', { exact: true }).waitFor();
  await panel.getByLabel('JIRA_TOKEN', { exact: true }).focus(); await page.keyboard.press('Tab');
  assert(await panel.evaluate(node => node.shadowRoot.activeElement?.matches(':focus-visible')), 'No visible keyboard focus');
  await resize(false); await geometry('narrow-jira'); await screenshot('narrow-jira.png');
  await panel.locator('.connection').scrollIntoViewIfNeeded(); await screenshot('narrow-jira-result.png', false);
  await panel.getByRole('button', { name: 'Задачи', exact: true }).click(); await panel.locator('.task-row').filter({ hasText: title }).click();
  await geometry('narrow-tasks'); await screenshot('narrow-tasks.png');
  await panel.locator('.task-detail').scrollIntoViewIfNeeded(); await screenshot('narrow-task-detail.png', false);
  await page.addStyleTag({ content: 'html { font-size:125% !important; }' }); await geometry('narrow-large-text', 1.25); await screenshot('narrow-large-text.png');
  await page.addStyleTag({ content: 'html { font-size:100% !important; }' }); await resize(true); await screenshot('final.png');
  assert.deepEqual(errors, []);
  // Only test-owned fake credentials may appear in captured request evidence; omit all bodies from output.
  await writeFile(join(output, 'browser-result.json'), JSON.stringify({ passed: true, errors, writes: writes.map(row => row.path), checks, independentLoading: true, duplicateSubmit: true, errorRecovery: true, lateProjectRead: true, unknownReceiptRecovery: true, noSecretStorage: true }, null, 2));
  console.log('PASS visible Chrome Tasks menu/create/link/Jira, independent delay/error/recovery, no secret storage, wide/narrow. ' + output);
  await verifySource(browser, { base, first, second, jiraUrl, output });
  async function screenshot(name, reset = true) {
    if (reset) await panel.evaluate(node => { for (let parent = node.parentElement; parent; parent = parent.parentElement) if (parent.scrollHeight > parent.clientHeight) parent.scrollTop = 0; });
    await page.screenshot({ path: join(output, name), fullPage: false });
  }
  async function geometry(label, scale = 1) {
    const result = await panel.evaluate(node => ({ width: innerWidth, overflow: document.documentElement.scrollWidth > innerWidth + 1,
      localOverflow: node.scrollWidth > node.clientWidth + 1,
      controls: [...node.shadowRoot.querySelectorAll('input,textarea,select')].map(item => parseFloat(getComputedStyle(item).fontSize)) }));
    assert(!result.overflow && !result.localOverflow, JSON.stringify({ label, result })); assert(result.controls.every(size => size === 16 * scale), JSON.stringify({ label, result })); checks.push({ label, ...result });
  }
  async function resize(maximize) {
    const cdp = await context.newCDPSession(page); const { windowId } = await cdp.send('Browser.getWindowForTarget');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: maximize ? 'maximized' : 'normal' } });
    if (!maximize) await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } });
    await cdp.detach(); await page.waitForFunction(wide => wide ? innerWidth > 900 : innerWidth < 600, maximize);
  }
} catch (error) {
  for (const page of browser.contexts().flatMap(context => context.pages())) await page.screenshot({ path: join(output, 'failure.png') }).catch(() => {});
  throw error;
} finally { await chrome.close(); }
