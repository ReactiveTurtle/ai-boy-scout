import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [base, first, second, output] = process.argv.slice(2);
await mkdir(output, { recursive: true });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const errors = [], writes = [], checks = [];
const defaults = `/api/projects/${first}/ai/defaults`;
async function get(path) { const response = await fetch(base + path); assert(response.ok, `${path}: ${response.status}`); return response.json(); }
async function put(path, profile) { const current = await get(path); const response = await fetch(base + path, { method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ profile, expectedRevision: current.revision }) }); assert(response.ok, await response.text()); }
try {
  const context = await browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  await context.route('**/*', route => {
    const request = route.request(), url = new URL(request.url());
    if (!['GET', 'HEAD', 'OPTIONS'].includes(request.method())) {
      writes.push({ method: request.method(), path: url.pathname, body: request.postDataJSON() });
      if (request.method() !== 'PUT' || !url.pathname.includes('/ai/defaults') && !url.pathname.includes('/ai-profiles/')) return route.abort();
    }
    return route.continue();
  });
  const page = await context.newPage(); page.setDefaultTimeout(20000); page.on('pageerror', error => errors.push(error.message));
  let release; const gate = new Promise(resolve => release = resolve);
  await page.route(base + defaults, async route => { await gate; await route.continue(); });
  await page.goto(`${base}/projects/${first}/settings`);
  const panel = page.locator('app-project-ai-defaults');
  await panel.getByRole('status', { name: 'Загрузка AI-профиля', exact: true }).waitFor();
  assert.equal(await panel.getByRole('combobox').count(), 0, 'No fake empty default during initial loading');
  assert.equal(await panel.locator('.spinner').evaluate(node => getComputedStyle(node).animationName), 'none');
  await page.screenshot({ path: join(output, 'settings-loading.png') });
  release(); await panel.getByRole('combobox', { name: 'Модель проекта', exact: true }).waitFor(); await page.unroute(base + defaults);
  const model = panel.getByRole('combobox', { name: 'Модель проекта', exact: true });
  const variant = panel.getByRole('combobox', { name: 'Вариант размышлений проекта', exact: true });
  assert.equal(await model.inputValue(), 'fixture/deep'); assert.equal(await variant.inputValue(), 'high'); assert.equal(writes.length, 0);
  await model.selectOption('fixture/fast'); await variant.selectOption('low');
  await panel.getByRole('button', { name: 'Сохранить профиль', exact: true }).click();
  await panel.getByText('Профиль сохранён. Начатые запросы не изменены.', { exact: true }).waitFor();
  assert.deepEqual((await get(defaults)).profile, { model: 'fixture/fast', variant: 'low' });
  await page.reload(); await model.waitFor(); assert.equal(await variant.inputValue(), 'low');

  // Correctable save error must leave both fields intact, with explicit retry.
  await model.selectOption('fixture/deep'); await variant.selectOption('high');
  await page.route(base + defaults, route => route.request().method() === 'PUT' ? route.fulfill({ status: 503, json: { error: 'Изолированная ошибка сохранения' } }) : route.continue());
  await panel.getByRole('button', { name: 'Сохранить профиль', exact: true }).click();
  await panel.getByRole('alert').filter({ hasText: 'Изолированная ошибка' }).waitFor();
  assert.equal(await model.inputValue(), 'fixture/deep'); assert.equal(await variant.inputValue(), 'high');
  await page.screenshot({ path: join(output, 'settings-save-error.png') }); await page.unroute(base + defaults);
  await panel.getByRole('button', { name: 'Сохранить профиль', exact: true }).click();
  await panel.getByText('Профиль сохранён. Начатые запросы не изменены.', { exact: true }).waitFor();

  // A stale tab must reconcile, not overwrite the other tab on its first attempt.
  await model.selectOption('fixture/fast'); await variant.selectOption('low');
  await put(defaults, { model: 'fixture/fast', variant: '' });
  await panel.getByRole('button', { name: 'Сохранить профиль', exact: true }).click();
  await panel.getByRole('alert').filter({ hasText: 'другой вкладке' }).waitFor();
  assert.equal(await variant.inputValue(), 'low');
  await panel.getByRole('button', { name: 'Перечитать', exact: true }).click();
  await panel.getByText('Сохранённый профиль перечитан.', { exact: false }).waitFor();
  assert.equal(await variant.inputValue(), 'low');
  await panel.getByRole('button', { name: 'Сохранить профиль', exact: true }).click();
  await panel.getByText('Профиль сохранён. Начатые запросы не изменены.', { exact: true }).waitFor();
  await geometry(page, panel, 'wide');
  await page.screenshot({ path: join(output, 'settings-wide.png') });
  await bounds(page, { windowState: 'normal' }); await bounds(page, { width: 520, height: 950 });
  await page.waitForFunction(() => innerWidth < 600); await geometry(page, panel, 'narrow');
  await panel.scrollIntoViewIfNeeded(); await page.screenshot({ path: join(output, 'settings-narrow.png') });
  await page.addStyleTag({ content: 'html {font-size:125% !important}' }); await geometry(page, panel, 'narrow-large-text', 20);
  await page.screenshot({ path: join(output, 'settings-narrow-large-text.png') });
  await bounds(page, { windowState: 'maximized' });

  const settingsTab = await context.newPage(); settingsTab.on('pageerror', error => errors.push(error.message));
  await settingsTab.goto(`${base}/projects/${second}/settings`);
  const emptyPanel = settingsTab.locator('app-project-ai-defaults');
  await emptyPanel.getByText('Дефолт не задан:', { exact: false }).waitFor();
  assert.equal(await emptyPanel.getByRole('combobox', { name: 'Модель проекта', exact: true }).inputValue(), '');
  await settingsTab.screenshot({ path: join(output, 'settings-unset.png') });
  // A temporarily missing catalog entry is displayed, never replaced or erased.
  await page.route('**/api/opencode/models', route => route.fulfill({ json: [] })); await page.reload();
  await panel.getByRole('alert').filter({ hasText: 'Выбранная модель недоступна' }).waitFor();
  assert.equal(await model.inputValue(), 'fixture/fast'); assert.equal(await variant.inputValue(), 'low');
  assert(await panel.getByRole('button', { name: 'Сохранить профиль', exact: true }).isDisabled());
  await page.screenshot({ path: join(output, 'settings-model-unavailable.png') });
  await page.unroute('**/api/opencode/models');
  await page.route('**/api/opencode/models', route => route.fulfill({ json: [{ id: 'fixture/fast', variants: [] }] })); await page.reload();
  await panel.getByRole('alert').filter({ hasText: 'вариант размышлений недоступен' }).waitFor();
  assert(await variant.isEnabled(), 'An obsolete variant must remain clearable when the model no longer advertises variants');
  await variant.selectOption(''); assert(await panel.getByRole('button', { name: 'Сохранить профиль', exact: true }).isEnabled());
  await page.unroute('**/api/opencode/models'); await page.reload(); await model.waitFor();

  // Actual shared Lit selector + real guarded preferences endpoints, no AI/Git/network actions.
  const pickerPage = await context.newPage(); pickerPage.on('pageerror', error => errors.push(error.message));
  await pickerPage.goto(base + '/fixture/pickers');
  const directory = resolve(output, 'browser-worktree');
  await pickerPage.evaluate(async ({ first, directory }) => {
    await import('/fixture/git-commit.js');
    for (const [id, pluginId, purpose] of [['one', 'first-plugin', 'review'], ['two', 'second-plugin', 'review'], ['case', 'first-plugin', 'commit']]) {
      const section = document.createElement('section'); section.innerHTML = `<h2>${pluginId} · ${purpose}</h2>`;
      const picker = document.createElement('tg-ai-profile'); picker.id = id; picker.address = { projectId: first, pluginId, purpose, directory };
      section.append(picker); document.getElementById('pickers').append(section);
    }
  }, { first, directory });
  const one = pickerPage.locator('#one'), two = pickerPage.locator('#two'), otherCase = pickerPage.locator('#case');
  await one.getByText('Из настроек проекта', { exact: true }).waitFor();
  assert.equal(await one.getByRole('combobox', { name: 'Модель ИИ', exact: true }).inputValue(), 'fixture/fast');
  assert.equal(await one.getByRole('combobox', { name: 'Вариант размышлений', exact: true }).inputValue(), 'low', 'Inherited variant must be restored in the native select after async options');
  await one.getByRole('combobox', { name: 'Модель ИИ', exact: true }).selectOption('fixture/deep');
  await one.getByRole('combobox', { name: 'Вариант размышлений', exact: true }).selectOption('high');
  await one.getByRole('button', { name: 'Сохранить для сценария', exact: true }).click();
  await one.getByText('Переопределено для этого worktree', { exact: true }).waitFor();
  assert.equal(await two.getByRole('combobox', { name: 'Модель ИИ', exact: true }).inputValue(), 'fixture/fast');
  assert.equal(await otherCase.getByRole('combobox', { name: 'Модель ИИ', exact: true }).inputValue(), 'fixture/fast');
  assert.equal(await two.getByRole('combobox', { name: 'Вариант размышлений', exact: true }).inputValue(), 'low');
  assert.equal(await otherCase.getByRole('combobox', { name: 'Вариант размышлений', exact: true }).inputValue(), 'low');
  // Actual cross-tab broadcast updates inherited choices but keeps an explicit worktree override.
  await settingsTab.goto(`${base}/projects/${first}/settings`);
  const sharedPanel = settingsTab.locator('app-project-ai-defaults');
  const sharedModel = sharedPanel.getByRole('combobox', { name: 'Модель проекта', exact: true });
  const sharedVariant = sharedPanel.getByRole('combobox', { name: 'Вариант размышлений проекта', exact: true });
  await sharedModel.selectOption('fixture/deep'); await sharedVariant.selectOption('high');
  await sharedPanel.getByRole('button', { name: 'Сохранить профиль', exact: true }).click();
  await pickerPage.waitForFunction(() => document.querySelector('#two')?.state?.model === 'fixture/deep' && !document.querySelector('#two')?.state?.loading);
  assert.equal(await two.getByRole('combobox', { name: 'Вариант размышлений', exact: true }).inputValue(), 'high');
  await one.getByText('Переопределено для этого worktree', { exact: true }).waitFor();
  await sharedModel.selectOption('fixture/fast'); await sharedVariant.selectOption('low');
  await sharedPanel.getByRole('button', { name: 'Сохранить профиль', exact: true }).click();
  await pickerPage.waitForFunction(() => document.querySelector('#two')?.state?.model === 'fixture/fast' && !document.querySelector('#two')?.state?.loading);
  assert.equal(await two.getByRole('combobox', { name: 'Вариант размышлений', exact: true }).inputValue(), 'low');
  assert.equal(await one.getByRole('combobox', { name: 'Модель ИИ', exact: true }).inputValue(), 'fixture/deep');
  await pickerPage.screenshot({ path: join(output, 'plugin-overrides.png') });
  await pickerPage.reload();
  await pickerPage.evaluate(async ({ first, directory }) => {
    await import('/fixture/git-commit.js');
    const picker = document.createElement('tg-ai-profile'); picker.id = 'one'; picker.address = { projectId: first, pluginId: 'first-plugin', purpose: 'review', directory };
    document.getElementById('pickers').append(picker);
  }, { first, directory });
  await one.getByText('Переопределено для этого worktree', { exact: true }).waitFor();
  await one.getByRole('button', { name: 'Использовать наследуемый профиль', exact: true }).click();
  await one.getByText('Из настроек проекта', { exact: true }).waitFor();

  // Verify the real commit consumer passes the selected profile and replays the ORIGINAL pending pair.
  const consumer = await pickerPage.evaluate(async ({ first, directory }) => {
    const element = document.createElement('tg-git-commit'); element.context = { projectId: first, directory }; element.expanded = true;
    element.request = async () => ({ token: 'fixture-token', allToken: 'fixture-all', staged: { state: 'Ready', files: [{ path: 'one.txt' }] }, unstaged: { state: 'Ready', files: [] } });
    document.getElementById('consumer').append(element); await element.updateComplete;
    return true;
  }, { first, directory });
  assert(consumer);
  const commit = pickerPage.locator('tg-git-commit'); await commit.getByText('Из настроек проекта', { exact: true }).waitFor();
  await pickerPage.waitForFunction(() => document.querySelector('tg-git-commit').model === 'fixture/fast');
  assert.equal(await commit.getByRole('combobox', { name: 'Режим модели сообщения', exact: true }).inputValue(), 'low');
  assert.deepEqual(await commit.evaluate(async element => { let sent; element.mutate = async (path, body) => { sent = { path, body }; return null; }; await element.commitAll(); return { path: sent.path, model: sent.body.model, variant: sent.body.variant }; }), { path: 'commit-all', model: 'fixture/fast', variant: 'low' });
  const pendingPair = await commit.evaluate(async element => {
    const pending = { requestId: crypto.randomUUID(), directory: element.directory, expectedToken: 'fixture-token', model: 'fixture/deep', variant: 'high' };
    element.aiPending = pending; element.request = async (path, init) => { const body = JSON.parse(init.body); element.seenReplay = body; return { requestId: body.requestId, token: body.expectedToken, proposalOnly: true, message: 'fixture proposal' }; };
    await element.suggest(); return { model: element.seenReplay.model, variant: element.seenReplay.variant, requestId: element.seenReplay.requestId, original: pending.requestId };
  });
  assert.equal(pendingPair.model, 'fixture/deep'); assert.equal(pendingPair.variant, 'high'); assert.equal(pendingPair.requestId, pendingPair.original);
  await pickerPage.screenshot({ path: join(output, 'commit-consumer.png') });
  await commit.evaluate(element => element.closeEditor());
  await pickerPage.evaluate(async ({ first, directory }) => {
    for (const plugin of ['development-chat', 'git-worktrees', 'gitlab-comments']) await import(`/fixture/${plugin}.js`);
    const chat = document.createElement('tg-development-chat'); chat.context = { projectId: first, directory };
    chat.request = async () => ({ messages: [], assignments: [], notifications: [], observations: [], canSend: true, current: null, runId: null });
    const chatSection = document.createElement('section'); chatSection.style.height = '700px'; chatSection.append(chat); document.getElementById('consumer').append(chatSection);
    const worktree = document.createElement('tg-worktree-create'); worktree.context = { projectId: first, repositoryPath: directory };
    worktree.request = async () => []; document.getElementById('consumer').append(worktree);
    const gitlab = document.createElement('tg-gitlab-comments'); gitlab.context = { projectId: first, directory, active: true };
    gitlab.initialize = async () => { gitlab.projects = [{ id: first, name: 'Fixture' }]; gitlab.connection = { configured: false, canSave: false };
      gitlab.worktree = { directory, branch: 'fixture', isCurrent: true }; gitlab.subscriptions = [{ id: 'fixture-mr', url: 'https://example.invalid/mr/1', enabled: true,
        snapshot: { iid: 1, title: 'Изолированный UI fixture', sourceBranch: 'fixture', targetBranch: 'main', state: 'opened', discussions: [] }, historyCount: 0, marks: {}, reviews: [], replies: [] }]; };
    gitlab.load = async () => {}; document.getElementById('consumer').append(gitlab);
  }, { first, directory });
  // Consumer bindings, not a real chat/worktree/review execution. The shared picker calls the real API.
  await pickerPage.waitForFunction(() => ['tg-development-chat', 'tg-worktree-create', 'tg-gitlab-comments'].every(name => {
    const element = document.querySelector(name); return element?.model === 'fixture/fast' && element.variant === 'low';
  }));
  await pickerPage.locator('tg-development-chat').scrollIntoViewIfNeeded(); await pickerPage.screenshot({ path: join(output, 'chat-consumer.png') });
  checks.push({ consumerBindings: ['git-commit', 'development-chat', 'git-worktrees', 'gitlab-comments'], model: 'fixture/fast', variant: 'low', noAiActions: true });
  // Leave a baseline for the restart assertion; never touch the installed user DB.
  await put(defaults, { model: 'fixture/deep', variant: 'high' });
  assert.deepEqual(errors, []);
  assert(writes.every(item => item.method === 'PUT' && (item.path.includes('/ai/defaults') || item.path.includes('/ai-profiles/'))));
  await writeFile(join(output, 'browser-result.json'), JSON.stringify({ passed: true, visibleChrome: true, checks, writes, errors, loading: true, unset: true, unavailableModelPreserved: true, crossTabInheritance: true, saveReload: true, failedSaveDraftPreserved: true, conflict: true, pluginPurposeWorktreeIsolation: true, reset: true, commitProfilePayload: true, originalPendingProfile: true, noAiOrGitActions: true }, null, 2));
  console.log('PASS visible Chrome project AI defaults, saves/errors/conflicts, wide/narrow/large text, durable plugin overrides/reset, real commit consumer and pinned replay. ' + output);

  async function bounds(page, bounds) { const cdp = await page.context().newCDPSession(page); const { windowId } = await cdp.send('Browser.getWindowForTarget'); await cdp.send('Browser.setWindowBounds', { windowId, bounds }); await cdp.detach(); }
  async function geometry(page, panel, label, expected = 16) {
    const result = await panel.evaluate(root => ({ overflow: document.documentElement.scrollWidth > innerWidth + 1, inputs: [...root.querySelectorAll('select')].map(item => parseFloat(getComputedStyle(item).fontSize)), outside: [...root.querySelectorAll('select, button')].some(item => item.getBoundingClientRect().right > innerWidth + 1), columns: getComputedStyle(document.querySelector('.settings-grid')).gridTemplateColumns }));
    assert(!result.overflow && !result.outside, JSON.stringify({ label, result })); assert(result.inputs.every(size => size === expected)); checks.push({ label, ...result });
  }
} catch (error) {
  for (const [index, page] of browser.contexts().flatMap(context => context.pages()).entries()) await page.screenshot({ path: join(output, `failure-${index}.png`) }).catch(() => {});
  throw error;
} finally { await browser.close(); }
