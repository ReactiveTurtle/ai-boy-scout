import assert from 'node:assert/strict';
import { writeFile } from 'node:fs/promises';
import { join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchTasksChrome } from './chrome.mjs';
export async function verifySource(browser, { base, first, second, jiraUrl, output }) {
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const errors = [], writes = [], checks = [], setupWrites = [];
let context;
try {
  context = await browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  await context.route('**/*', route => {
    const request = route.request(); if (new URL(request.url()).origin !== base) return route.abort();
    if (request.method() === 'POST' && request.url() === base + `/api/plugins/tasks/projects/${first}/jira/setup`) return route.continue();
    if (request.method() !== 'GET' && !(request.method() === 'POST' && /\/jira\/check$/.test(new URL(request.url()).pathname))) { writes.push(request.url()); return route.abort(); }
    return route.continue();
  });
  const page = await context.newPage(); page.setDefaultTimeout(20000); page.on('pageerror', error => errors.push(error.message));
  page.on('request', request => { if (request.method() === 'POST' && request.url() === base + `/api/plugins/tasks/projects/${first}/jira/setup`) setupWrites.push(request.url()); });
  await page.goto(base + '/extensions/tasks');
  const main = page.locator('tg-tasks'), panel = page.locator('tg-jira-source');
  await resize(true);
  await page.waitForFunction(() => !!document.querySelector('tg-tasks')?.jira);
  assert.equal(await main.getByRole('button', { name: 'Задачи', exact: true }).locator('.material-symbols-rounded').textContent(), 'assignment');
  assert.equal(await main.evaluate(node => node.view), 'jira');
  assert(await main.getByRole('button', { name: 'Источник спринта', exact: false }).isDisabled(), 'Unverified connection unlocked step 2');
  const jiraPattern = base + `/api/plugins/tasks/projects/${first}/jira`;
  await page.route(jiraPattern, async route => { const response = await route.fetch(); const settings = await response.json(); await route.fulfill({ json: { ...settings, tokenConfigured: false, tokenSource: 'unset', baseUrl: '', urlSource: 'unset' } }); });
  await main.getByRole('button', { name: 'Обновить настройки Jira', exact: true }).click();
  await page.waitForFunction(() => document.querySelector('tg-tasks')?.jira?.tokenConfigured === false);
  assert.equal(await main.getByLabel('JIRA_BASE_URL', { exact: true }).inputValue(), '');
  assert(await main.getByRole('button', { name: 'Продолжить', exact: false }).isDisabled());
  await screenshot('setup-empty-wide.png'); await resize(false); await geometryMain('setup-empty-narrow'); await screenshot('setup-empty-narrow.png'); await resize(true);
  await page.unroute(jiraPattern); await main.getByRole('button', { name: 'Обновить настройки Jira', exact: true }).click();
  await page.waitForFunction(() => document.querySelector('tg-tasks')?.jira?.tokenConfigured === true);
  await screenshot('setup-configured-wide.png');
  await openSource();
  const input = panel.getByRole('textbox', { name: 'Ссылка на доску Jira с быстрым фильтром', exact: true });
  const source = jiraUrl + '/secure/RapidBoard.jspa?rapidView=58&quickFilter=3451';
  await input.fill(jiraUrl + '/secure/RapidBoard.jspa?quickFilter=3451&rapidView=58');
  const filterPattern = base + `/api/plugins/tasks/projects/${first}/jira/source/filter?*`;
  const sprintPattern = base + `/api/plugins/tasks/projects/${first}/jira/source/sprints?*`;
  let release; const gate = new Promise(resolve => release = resolve);
  await page.route(sprintPattern, async route => { await gate; await route.continue(); });
  await panel.getByRole('button', { name: 'Проверить источник', exact: false }).click();
  await panel.locator('.source-jql').waitFor(); await panel.getByRole('status', { name: 'Чтение активных спринтов', exact: true }).waitFor();
  assert((await panel.locator('.source-jql').textContent()).includes('person-b'), 'UI silently substituted currentUser filter');
  assert.equal(await input.inputValue(), source, 'Source URL did not canonicalize');
  assert(!await panel.getByRole('button', { name: 'Проверить источник', exact: false }).isDisabled(), 'Canonicalization left the filter permanently loading');
  assert.equal(await panel.getByText('На доске нет активных спринтов.', { exact: true }).count(), 0, 'Unknown sprints rendered as empty');
  await screenshot('source-partial-loading.png'); release();
  await panel.locator('.sprint-list li').first().waitFor(); await page.unroute(sprintPattern);
  await geometry('source-wide'); await screenshot('source-wide.png');
  const old = await panel.evaluate(node => ({ filterAt: node.filter.observedAt, sprintAt: node.sprints.observedAt, count: node.sprints.items.length }));
  const failFilter = route => route.fulfill({ status: 502, json: { code: 'JiraAccessOrTransport', error: 'Проверочная ошибка доступа к настройкам доски. Данные не изменены.' } });
  await page.route(filterPattern, failFilter);
  await panel.getByRole('button', { name: 'Проверить источник', exact: false }).click(); await panel.getByRole('alert').waitFor();
  assert.equal(await panel.evaluate(node => node.filter.observedAt), old.filterAt); assert.equal(await panel.evaluate(node => node.sprints.items.length), old.count);
  await screenshot('source-filter-error.png'); await page.unroute(filterPattern, failFilter);
  await panel.getByRole('button', { name: 'Повторить чтение фильтра', exact: true }).click(); await panel.getByRole('alert').waitFor({ state: 'hidden' });
  await page.waitForFunction(() => { const node = document.querySelector('tg-tasks')?.shadowRoot?.querySelector('tg-jira-source'); return !!node && !node.loading.filter && !node.loading.sprints && !!node.sprints; });
  const recoveredSprintAt = await panel.evaluate(node => node.sprints.observedAt);
  const failSprint = route => route.fulfill({ status: 503, json: { error: 'Проверочная ошибка чтения спринтов.' } });
  await page.route(sprintPattern, failSprint); await panel.getByRole('button', { name: 'Обновить спринты', exact: false }).click(); await panel.getByRole('alert').waitFor();
  assert.equal(await panel.evaluate(node => node.sprints.observedAt), recoveredSprintAt); assert.equal(await panel.evaluate(node => node.sprints.items.length), old.count);
  await screenshot('source-sprints-error.png'); await page.unroute(sprintPattern, failSprint);
  await panel.getByRole('button', { name: 'Обновить спринты', exact: false }).click(); await panel.getByRole('alert').waitFor({ state: 'hidden' });
  await input.fill('https://foreign.invalid/secure/RapidBoard.jspa?rapidView=58&quickFilter=3451');
  await panel.getByRole('button', { name: 'Проверить источник', exact: false }).click(); await panel.getByRole('alert').waitFor();
  assert.equal(await panel.getByRole('link', { name: 'Открыть источник в Jira', exact: false }).getAttribute('href'), source, 'Unvalidated input replaced the last-good link');
  await screenshot('source-invalid-origin.png'); await input.fill(source);
  await panel.getByRole('button', { name: 'Проверить источник', exact: false }).click(); await panel.getByRole('alert').waitFor({ state: 'hidden' });
  await page.waitForFunction(() => { const node = document.querySelector('tg-tasks')?.shadowRoot?.querySelector('tg-jira-source'); return !!node && !node.loading.filter && !node.loading.sprints && !!node.sprints; });
  await input.focus(); await page.keyboard.press('Tab'); assert(await panel.evaluate(node => node.shadowRoot.activeElement?.matches(':focus-visible')), 'Source keyboard focus invisible');
  await resize(false); await geometry('source-narrow'); await screenshot('source-narrow.png');
  await page.addStyleTag({ content: 'html { font-size:125% !important; }' }); await geometry('source-narrow-large-text', 1.25); await screenshot('source-narrow-large-text.png');
  await page.addStyleTag({ content: 'html { font-size:100% !important; }' }); await resize(true);
  // A read already dispatched by the old project is cancelled/ignored on a scope switch.
  let releaseOld; const oldGate = new Promise(resolve => releaseOld = resolve); let handled; const done = new Promise(resolve => handled = resolve);
  await page.route(filterPattern, async route => { try { const response = await route.fetch(); await oldGate; await route.fulfill({ response }); } catch { /* The component intentionally aborts its old-scope request. */ } finally { handled(); } });
  await panel.getByRole('button', { name: 'Проверить источник', exact: false }).click();
  await page.waitForFunction(() => document.querySelector('tg-tasks')?.shadowRoot?.querySelector('tg-jira-source')?.loading.filter);
  await main.getByRole('combobox', { name: 'Проект задач', exact: true }).selectOption(second);
  await page.waitForFunction(id => { const node = document.querySelector('tg-tasks')?.shadowRoot?.querySelector('tg-jira-source'); return node?.projectId === id && !!node.connection; }, second);
  releaseOld(); await done; await page.unroute(filterPattern);
  await openSource();
  assert.equal(await panel.evaluate(node => node.filter), null); assert.equal(await input.inputValue(), '', 'Old project draft leaked into another scope');
  await main.getByRole('combobox', { name: 'Проект задач', exact: true }).selectOption(first);
  await page.waitForFunction(id => { const node = document.querySelector('tg-tasks')?.shadowRoot?.querySelector('tg-jira-source'); return node?.projectId === id && !!node.connection; }, first);
  await openSource();
  assert.equal(await input.inputValue(), source, 'In-memory project draft lost');
  await panel.getByRole('button', { name: 'Проверить источник', exact: false }).click(); await panel.locator('.sprint-list li').first().waitFor();
  await main.getByRole('button', { name: 'Задачи', exact: true }).click(); await main.locator('.task-list').waitFor();
  await openSource(); await panel.locator('.source-jql').waitFor();
  await screenshot('source-final.png');
  // Commit completion once, lose only its ACK, then recover by receipt after reload.
  await page.route(base + `/api/plugins/tasks/projects/${first}/jira/setup`, async route => { const response = await route.fetch(); assert.equal(response.status(), 200); await route.abort('failed'); });
  await panel.getByRole('button', { name: 'Завершить настройку', exact: false }).click();
  await main.getByRole('alert').waitFor(); assert.equal(setupWrites.length, 1);
  await screenshot('setup-completion-unknown.png');
  await page.reload();
  await page.waitForFunction(() => { const node = document.querySelector('tg-tasks'); return node?.jira?.setupCompleted && node.view === 'tasks' && !node.pendingActions.setup; });
  assert.equal(setupWrites.length, 1, 'Reload repeated setup POST instead of reading the receipt');
  await main.locator('.task-list').waitFor(); assert.equal(await main.locator('.setup-steps').count(), 0);
  await screenshot('configured-default-tasks.png');
  await main.getByRole('button', { name: 'Настройки', exact: true }).click();
  await main.getByLabel('JIRA_BASE_URL', { exact: true }).waitFor(); await input.waitFor();
  assert.equal(await main.locator('.setup-steps').count(), 0, 'Returning settings must not be a wizard');
  assert.equal(await input.inputValue(), source, 'Canonical source was not restored from the server');
  await screenshot('configured-settings-wide.png'); await resize(false); await geometryMain('configured-settings-narrow'); await screenshot('configured-settings-narrow.png'); await resize(true);
  assert.deepEqual(errors, []); assert.deepEqual(writes, []);
  await writeFile(join(output, 'source-browser-result.json'), JSON.stringify({ passed: true, checks, errors, writes, setupWrites: setupWrites.length, firstRunOnly: true, completionReceiptRecovery: true, configuredDefaultTasks: true, separateSettings: true, sourcePersisted: true, partialResults: true, lastGoodOnError: true, sourceValidation: true, canonicalization: true, projectCancellation: true, localIcon: 'assignment', menuIcon: 'extension' }, null, 2));
  console.log('PASS source preview visible Chrome: exact JQL, partial/error/recovery, cancelled scope, wide/narrow, no Jira writes. ' + output);
  async function openSource() {
    await main.getByRole('button', { name: 'Настройки', exact: true }).click();
    await main.getByRole('button', { name: 'Продолжить', exact: false }).click();
    await panel.getByRole('textbox', { name: 'Ссылка на доску Jira с быстрым фильтром', exact: true }).waitFor();
  }
  async function screenshot(name) { await main.evaluate(node => { for (let p = node.parentElement; p; p = p.parentElement) if (p.scrollHeight > p.clientHeight) p.scrollTop = 0; }); await page.screenshot({ path: join(output, name) }); }
  async function geometry(label, scale = 1) {
    const result = await panel.evaluate(node => ({ width: innerWidth, overflow: document.documentElement.scrollWidth > innerWidth + 1 || node.scrollWidth > node.clientWidth + 1, input: parseFloat(getComputedStyle(node.shadowRoot.querySelector('input')).fontSize) }));
    assert(!result.overflow && result.input === 16 * scale, JSON.stringify({ label, result })); checks.push({ label, ...result });
  }
  async function geometryMain(label) {
    const result = await main.evaluate(node => ({ width: innerWidth, overflow: document.documentElement.scrollWidth > innerWidth + 1 || node.scrollWidth > node.clientWidth + 1, inputs: [...node.shadowRoot.querySelectorAll('input')].map(input => parseFloat(getComputedStyle(input).fontSize)) }));
    assert(!result.overflow && result.inputs.every(size => size === 16), JSON.stringify({ label, result })); checks.push({ label, ...result });
  }
  async function resize(wide) { const cdp = await context.newCDPSession(page); const { windowId } = await cdp.send('Browser.getWindowForTarget'); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: wide ? 'maximized' : 'normal' } }); if (!wide) await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } }); await cdp.detach(); await page.waitForFunction(value => value ? innerWidth > 900 : innerWidth < 600, wide); }
} catch (error) {
  for (const page of context?.pages() ?? []) await page.screenshot({ path: join(output, 'source-failure.png') }).catch(() => {});
  throw error;
} finally { await context?.close(); }
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  if (!process.env.PLAYWRIGHT_MODULE) throw new Error('Set PLAYWRIGHT_MODULE.');
  const [base, first, second, jiraUrl, output] = process.argv.slice(2);
  const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
  const chrome = await launchTasksChrome(chromium, output, 'source-browser');
  try { await verifySource(chrome.browser, { base, first, second, jiraUrl, output }); } finally { await chrome.close(); }
}
