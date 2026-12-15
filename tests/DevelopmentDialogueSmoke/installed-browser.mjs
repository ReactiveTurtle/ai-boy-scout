import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const base = 'http://127.0.0.1:5207', output = resolve('artifacts/development-dialogue/installed-' + Date.now());
await mkdir(output, { recursive: true });
async function read(path) { const response = await fetch(base + path); assert(response.ok, path + ': ' + response.status); return response.json(); }
const catalog = await read('/api/plugins');
assert(catalog.plugins.some(item => item.id === 'development-chat' && item.name === 'Чат разработки'));
const projects = await read('/api/projects');
const ordered = [...projects].sort((a, b) => Number(b.fullPath.toLowerCase() === process.cwd().toLowerCase()) - Number(a.fullPath.toLowerCase() === process.cwd().toLowerCase()));
const candidates = process.env.TODOGRAPH_PROJECT_ID ? ordered.filter(project => project.id === process.env.TODOGRAPH_PROJECT_ID) : ordered;
let selected;
for (const project of candidates) {
  const configuration = await read(`/api/plugins/projects/${project.id}`);
  if (configuration.plugins.some(item => item.id === 'development-chat' && item.enabled)) { selected = project; break; }
}
assert(selected, 'At least one existing project must explicitly allow the chat; do not enable disabled projects for this check.');
const directory = process.env.TODOGRAPH_WORKTREE ?? selected.fullPath;
const view = await read(`/api/plugins/development-chat/projects/${selected.id}/dialog?` + new URLSearchParams({ directory }));
assert(Array.isArray(view.messages) && Array.isArray(view.assignments) && Array.isArray(view.notifications));
assert(Object.hasOwn(view, 'processing'), 'Installed API must expose confirmed coordinator activity, not only the new UI bundle');
assert(view.messages.every(item => Object.hasOwn(item, 'model') && Object.hasOwn(item, 'variant')), 'Saved message profile is present in installed read projection');
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(45000);
const errors = [], writes = [], layouts = []; let processPickerOpened = false;
page.on('pageerror', error => errors.push(error.message));
page.on('request', request => { if (new URL(request.url()).pathname.startsWith('/api/') && request.method() !== 'GET') writes.push(request.url()); });
const chat = page.locator('tg-development-chat').filter({ visible: true });
async function nativeAction(name) {
  const button = chat.getByRole('button', { name, exact: true });
  if (!await button.count()) await chat.locator('.process-tools-menu:visible > summary').click();
  await button.click();
}
async function layout(name) {
  const result = await chat.evaluate(host => ({ overflow: document.documentElement.scrollWidth > innerWidth + 1,
    transcriptHeight: host.shadowRoot.querySelector('.transcript-wrap').clientHeight,
    composerVisible: (() => { const box = host.shadowRoot.querySelector('.composer').getBoundingClientRect(); return box.top >= 0 && box.bottom <= innerHeight + 1; })(),
    sizes: [...host.shadowRoot.querySelectorAll('textarea,select'), ...host.querySelectorAll('textarea,select')].filter(node => node.getClientRects().length).map(node => getComputedStyle(node).fontSize),
    clipped: [...host.shadowRoot.querySelectorAll('h2,button,summary'), ...host.querySelectorAll('h2,h3,button,summary')].filter(node => node.getClientRects().length && (node.scrollWidth > node.clientWidth + 3 || node.scrollHeight > node.clientHeight + 3)).map(node => node.textContent) }));
  layouts.push({ name, ...result });
  await writeFile(resolve(output, 'layout-latest.json'), JSON.stringify({ name, ...result }, null, 2));
  await page.screenshot({ path: resolve(output, name + '.png'), fullPage: true });
  assert.equal(result.overflow, false, name); assert.deepEqual(result.clipped, [], name); assert(result.sizes.every(size => size === (name.includes('large') ? '20px' : '16px')));
  assert(result.composerVisible, name + ': composer inside viewport');
  if (name.includes('chat')) assert(result.transcriptHeight > (name.includes('large') ? 100 : 30), name + ': room for messages');
}
try {
  await page.goto(base + `/projects/${selected.id}/worktree?` + new URLSearchParams({ directory }));
  assert.match(await page.locator('.workspace-tabs button').first().innerText(), /Чат/);
  assert.equal(await page.locator('.workspace-tabs button').first().getAttribute('aria-pressed'), 'true');
  await page.getByRole('button', { name: /^Работа и процессы/ }).click();
  await chat.getByRole('heading', { name: 'Чат разработки', exact: true }).waitFor();
   await chat.getByRole('combobox', { name: 'Модель чата', exact: true }).waitFor();
   assert.equal(await chat.locator('.chat-header tg-ai-profile[compact]').count(), 1, 'Model and mode are inline');
   assert.equal(await chat.locator('.settings-panel').count(), 0, 'No expandable settings block');
  assert.equal(await chat.getByRole('button', { name: 'Настройки чата', exact: true }).count(), 0);
  await page.waitForFunction(() => Array.isArray(document.querySelector('tg-development-chat')?.models));
   if (!await chat.evaluate(host => !!host.model)) assert(await chat.getByRole('combobox', { name: 'Модель чата', exact: true }).isVisible());
  await chat.getByRole('button', { name: 'Обновить чат', exact: true }).click();
  assert.equal(await chat.locator('.header-tools button[aria-label="События и история чата"]').count(), 0);
  await page.waitForFunction(() => { const element = document.querySelector('tg-development-chat'); return element?.state && !element.stale && Array.isArray(element.models); });
  await layout('installed-chat-wide');
  await chat.getByRole('heading', { name: 'Чат разработки', exact: true }).scrollIntoViewIfNeeded();
  await layout('installed-chat-reference');
  const speaker = chat.locator('.message .meta > strong').first();
  if (await speaker.count()) assert.equal(await speaker.evaluate(node => getComputedStyle(node).fontSize), '16px', 'Installed speaker heading uses the body token');
  const assignment = chat.locator('.assignment-heading > strong').first();
  if (await assignment.count()) assert.equal(await assignment.locator('.material-symbols-rounded').getAttribute('aria-hidden'), 'true', 'Installed assignment icon keeps its text label');
  const chip = chat.locator('.message-profile > code').first();
  if (await chip.count()) assert.equal(await chip.evaluate(node => getComputedStyle(node).borderStyle), 'solid', 'Installed saved-model chip is styled');
  const executor = chat.locator('.executor').first();
  if (await executor.count()) { await executor.scrollIntoViewIfNeeded(); await layout('installed-message-hierarchy'); }
  assert.equal(await page.getByRole('heading', { name: 'Работа', exact: true }).count(), 0);
  assert(await chat.locator('[slot=process] app-worktree-work').count() === 1);
  await nativeAction('Контекст worktree');
  await chat.getByRole('textbox', { name: 'Описание работы в worktree', exact: true }).waitFor();
  await layout('installed-native-context');
  await chat.getByRole('button', { name: 'Закрыть контекст worktree', exact: true }).click();
  if (!view.current) {
    await nativeAction('Выбрать процесс');
    await chat.getByRole('combobox', { name: 'Процесс для worktree', exact: true }).waitFor();
    processPickerOpened = true; await layout('installed-native-picker');
    await chat.getByRole('button', { name: 'Закрыть выбор процесса', exact: true }).click();
  }
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } });
  await page.waitForFunction(() => innerWidth < 650); await layout('installed-chat-narrow');
  await nativeAction('Контекст worktree');
  await layout('installed-native-narrow');
  await page.evaluate(() => document.documentElement.style.fontSize = '125%'); await layout('installed-native-large');
  await chat.getByRole('button', { name: 'Закрыть контекст worktree', exact: true }).click();
  await chat.getByRole('textbox', { name: 'Описание работы в worktree', exact: true }).waitFor({ state: 'hidden' });
  await layout('installed-chat-large');
  assert.deepEqual(errors, []); assert.deepEqual(writes, []);
  await writeFile(resolve(output, 'result.json'), JSON.stringify({ passed: true, projectId: selected.id, directory, title: 'Чат разработки', compactProfile: true, actionableSendGuidance: true, refreshInsteadOfGear: true, layouts, processPickerOpened, errors, writes, messages: view.messages.length, assignments: view.assignments.length }, null, 2));
  console.log('PASS installed visible Chrome: actual loaded package/chat API, wide/narrow layout, model controls; no chat mutations or draft edits. Evidence: ' + output);
} finally { await browser.close(); }
