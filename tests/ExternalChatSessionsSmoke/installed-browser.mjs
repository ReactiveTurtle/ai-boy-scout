import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchChrome } from './chrome.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const sessionId = process.argv[2];
if (!/^ses_[A-Za-z0-9_]+$/.test(sessionId ?? '')) throw new Error('Pass the exact session ID for read-only preview. This script never attaches or sends.');
const base = 'http://127.0.0.1:5207', output = resolve('artifacts/external-chat/installed-native-' + Date.now()); await mkdir(output, { recursive: true });
async function read(path) { const response = await fetch(base + path, { signal: AbortSignal.timeout(60000) }); assert(response.ok, path + ': ' + response.status); return response.json(); }
const packageVersion = '1.3.4';
const catalog = await read('/api/plugins'); assert(catalog.plugins.some(item => item.id === 'development-chat' && item.version === packageVersion));
const projects = await read('/api/projects');
const selected = projects.find(project => process.env.TODOGRAPH_PROJECT_ID ? project.id === process.env.TODOGRAPH_PROJECT_ID : project.fullPath.toLowerCase().replaceAll('\\', '/') === process.cwd().toLowerCase().replaceAll('\\', '/'));
assert(selected, 'Current repository must already be registered; do not register/enable projects in this check.');
const directory = process.env.TODOGRAPH_WORKTREE ?? selected.fullPath;
const preview = await read(`/api/plugins/development-chat/projects/${selected.id}/external/preview?` + new URLSearchParams({ directory, sessionId }));
assert(preview.nativeDirectory, 'Installed host must explicitly provide the native session directory');
const differentDirectories = preview.nativeDirectory !== directory;
const settings = await read(`/api/plugins/projects/${selected.id}`); assert(settings.plugins.some(item => item.id === 'development-chat' && item.enabled));
if (process.argv.includes('--expect-different-directories')) assert(differentDirectories, 'This check requires distinct native and presentation worktree roots');
const apiPreview = { passed: true, packageVersion, projectId: selected.id, directory, nativeDirectory: preview.nativeDirectory, differentDirectories, sourceSessionId: sessionId, title: preview.title, model: preview.model, state: preview.state, readOnlyNativePreview: true, noAttachOrPrompts: true, observedAt: new Date().toISOString() };
await writeFile(resolve(output, 'api-preview.json'), JSON.stringify(apiPreview, null, 2));
if (process.argv.includes('--api-only')) { console.log('PASS installed read-only API preview, distinct same-project contexts; no browser, attach or prompt. ' + output); process.exit(0); }
const module = process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/workshop-images-browser-itr048-dc8cee/node_modules/playwright/index.mjs');
const { chromium } = await import(pathToFileURL(module));
if (process.argv.includes('--normal-chrome')) process.env.EXTERNAL_CHAT_CHROME_MODE = 'normal';
const browser = await launchChrome(chromium, output);
const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(45000);
page.setDefaultNavigationTimeout(60000);
const errors = [], writes = [], layouts = []; page.on('pageerror', error => errors.push(error.message));
page.on('request', request => { if (new URL(request.url()).pathname.startsWith('/api/') && request.method() !== 'GET') writes.push(request.method() + ' ' + request.url()); });
await page.route('**/api/**', route => ['GET', 'HEAD', 'OPTIONS'].includes(route.request().method()) ? route.continue() : route.abort('blockedbyclient'));
const parent = page.locator('tg-development-chat').filter({ visible: true }), chat = parent.locator('tg-external-chat');
async function layout(name) {
  await page.bringToFront();
  await page.screenshot({ path: resolve(output, name + '.png'), timeout: 60000 });
  const result = await chat.evaluate(host => ({ overflow: document.documentElement.scrollWidth > innerWidth + 1,
    inputSize: getComputedStyle(host.shadowRoot.querySelector('input')).fontSize,
    factLabelSize: getComputedStyle(host.shadowRoot.querySelector('.session-facts dt')).fontSize,
    factValueSize: getComputedStyle(host.shadowRoot.querySelector('.session-facts dd')).fontSize,
    actionSize: getComputedStyle(host.shadowRoot.querySelector('.preview button.primary')).fontSize,
    factsOverflow: [...host.shadowRoot.querySelectorAll('.session-facts, .session-facts dd')].some(node => node.scrollWidth > node.clientWidth + 1),
    confirm: (() => { const node = host.shadowRoot.querySelector('.preview button.primary'); const box = node.getBoundingClientRect(); return { top: box.top, bottom: box.bottom, visible: box.width > 0 }; })() }));
  layouts.push({ name, ...result }); assert.equal(result.overflow, false, name); assert.equal(result.factsOverflow, false, name + ': labelled facts fit'); assert.equal(result.inputSize, '16px'); assert(result.confirm.visible);
  assert.equal(result.factLabelSize, '14px', name + ': semantic small labels');
  assert.equal(result.factValueSize, '16px', name + ': body-sized values');
  assert.equal(result.actionSize, '14px', name + ': primary action text');
}
try {
  await page.goto(base + `/projects/${selected.id}/worktree?` + new URLSearchParams({ directory }), { waitUntil: 'domcontentloaded' });
  const work = page.getByRole('button', { name: /^Работа и процессы/ }); if (await work.count()) await work.click();
  await chat.locator('.session-heading').waitFor();
  const settingsButton = chat.getByRole('button', { name: 'Настройки', exact: true });
  // Saved connection, if any, is read only. Never replace or attach it here.
  const initial = await read(`/api/plugins/development-chat/projects/${selected.id}/external/connection?` + new URLSearchParams({ directory }));
  if (initial.linkId) { await settingsButton.waitFor(); await settingsButton.click(); }
  const field = chat.getByRole('textbox', { name: 'Session ID OpenCode', exact: true }); await field.fill(sessionId);
  await chat.getByRole('button', { name: 'Проверить ID', exact: true }).click();
  await chat.getByRole('button', { name: 'Подключить этот чат', exact: true }).waitFor();
  assert.deepEqual((await chat.locator('.preview .session-facts dt').allTextContents()).map(text => text.replace(/^(chat|folder|terminal|smart_toy)/, '').trim()), differentDirectories ? ['Сессия', 'Открытый worktree', 'Каталог сессии OpenCode', 'Модель'] : ['Сессия', 'Worktree', 'Модель']);
  assert.equal(await chat.locator('.preview [data-directory=worktree]').textContent(), directory);
  if (differentDirectories) assert.equal(await chat.locator('.preview [data-directory=session]').textContent(), preview.nativeDirectory);
  assert.deepEqual(await chat.locator('.preview button.primary').evaluate(node => ({ background: getComputedStyle(node).backgroundColor, foreground: getComputedStyle(node).color })), { background: 'rgb(36, 107, 69)', foreground: 'rgb(255, 255, 255)' });
  assert.equal(await chat.locator('.preview code').innerText(), sessionId); await layout('installed-preview-wide');
  const confirm = chat.getByRole('button', { name: 'Подключить этот чат', exact: true });
  const confirmationEnabled = await confirm.isEnabled();
  await page.bringToFront();
  await confirm.scrollIntoViewIfNeeded(); if (confirmationEnabled) await confirm.focus();
  await layout('installed-preview-confirm');
  const confirmation = layouts.at(-1).confirm;
  assert(confirmation.top >= 0 && confirmation.bottom <= await page.evaluate(() => innerHeight + 1), 'Confirmation is reachable by normal local scrolling and keyboard focus in the maximized window.');
  if (confirmationEnabled) assert(await confirm.evaluate(node => node.matches(':focus-visible') || node === node.getRootNode().activeElement), 'Keyboard focus reaches the confirmation action without clicking/attaching.');
  assert.deepEqual(writes, []); assert.deepEqual(errors, []);
  await writeFile(resolve(output, 'result.json'), JSON.stringify({ passed: true, packageVersion, projectId: selected.id, directory, nativeDirectory: preview.nativeDirectory, differentDirectories, sourceSessionId: sessionId, readOnlyNativePreview: true, noAttachOrPrompts: true, confirmationEnabled, keyboardFocusTarget: confirmationEnabled ? 'confirmation' : 'session-id-with-explicit-busy-reason', layouts, errors, writes }, null, 2));
  console.log('PASS installed actual host/plugin/native preview in visible maximized Chrome; no attach, prompts or other API writes. ' + output);
} catch (error) {
  await writeFile(resolve(output, 'failure.json'), JSON.stringify({ error: error.stack, errors, writes }, null, 2));
  try { await page.screenshot({ path: resolve(output, 'failure.png'), fullPage: true, timeout: 5000 }); } catch { }
  throw error;
} finally { await browser.close(); }
