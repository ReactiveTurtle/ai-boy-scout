import assert from 'node:assert/strict';
import { saveAiProfile } from '../Fixtures/ai-profile-browser.mjs';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [address, projectId, folder] = process.argv.slice(2), base = address.replace(/\/+$/, ''), output = resolve(folder);
assert(output.startsWith(resolve('artifacts/plugin-workflow') + '\\'), 'Only the owned HTTP/Git fixture may be mutated');
await mkdir(output, { recursive: true });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const errors = [], posts = [], geometry = [], serverErrors = [];
let page;
try {
  const context = await browser.newContext({ viewport: null }); page = await context.newPage(); page.setDefaultTimeout(45000);
  page.on('pageerror', error => errors.push(error.message));
  page.on('request', request => { if (request.method() === 'POST') posts.push({ path: new URL(request.url()).pathname, body: request.postDataJSON() }); });
  page.on('response', response => { if (response.status() >= 500) serverErrors.push({ url: response.url(), status: response.status() }); });
  let releaseModels; const modelsGate = new Promise(resolve => releaseModels = resolve);
  await page.route('**/api/opencode/models', async route => { await modelsGate; await route.continue(); });
  await page.goto(`${base}/projects/${projectId}`);
  const widget = page.locator('tg-worktree-create');
  async function open() {
    await page.waitForFunction(() => { const node = document.querySelector('tg-worktree-create'); return node?.draftAddress === node?.draftKey && !!node?.shadowRoot?.querySelector('dialog'); });
    await widget.evaluate(node => node.updateComplete);
    if (!await widget.getByRole('dialog').isVisible()) await widget.getByRole('button', { name: 'Создать worktree', exact: true }).click();
    await widget.getByRole('dialog').waitFor();
  }
  await open();
  const dialog = widget.getByRole('dialog'), ai = dialog.locator('section[aria-label="Создание с ИИ"]');
  const status = ai.getByRole('status', { name: 'Загрузка моделей ИИ', exact: true });
  await status.waitFor(); assert.equal(await ai.getAttribute('aria-busy'), 'true');
  assert(await ai.getByRole('button', { name: 'Создать с ИИ', exact: true }).isDisabled());
  assert(await status.evaluate(node => getComputedStyle(node, '::before').animationName === 'plugin-loading'));
  await page.emulateMedia({ reducedMotion: 'reduce' }); assert.equal(await status.evaluate(node => getComputedStyle(node, '::before').animationName), 'none');
  await page.emulateMedia({ reducedMotion: 'no-preference' }); releaseModels();
  await status.waitFor({ state: 'hidden' });
  await ai.getByRole('combobox', { name: 'Модель создания worktree', exact: true }).selectOption('fixture/commit-message');
  await ai.getByRole('combobox', { name: 'Режим создания worktree', exact: true }).selectOption('careful');
  await saveAiProfile(ai);
  const description = 'browser-question. Новая задача зависит от родительского изменения: уточните непосредственную базу, не подменяйте её main. ' + 'Длинное русское описание требований и ограничений. '.repeat(10);
  await ai.getByRole('textbox', { name: 'Задача для нового worktree', exact: true }).fill(description);
  async function layout(name, scale = 1) {
    const result = await dialog.evaluate(node => {
      const rect = node.getBoundingClientRect(), controls = [...node.querySelectorAll('button,input,select,textarea')].filter(node => node.getClientRects().length);
      return { left: rect.left, right: rect.right, width: innerWidth, overflow: node.scrollWidth > node.clientWidth + 1,
        clippedButtons: controls.filter(node => node.matches('button') && (node.scrollWidth > node.clientWidth + 3 || node.scrollHeight > node.clientHeight + 3)).map(node => node.textContent),
        inputs: controls.filter(node => !node.matches('button')).map(node => getComputedStyle(node).fontSize), buttons: controls.filter(node => node.matches('button')).map(node => getComputedStyle(node).fontSize) };
    });
    assert(result.left >= 0 && result.right <= result.width + 1 && !result.overflow, name); assert.deepEqual(result.clippedButtons, [], name);
    assert(result.inputs.every(size => size === `${16 * scale}px`)); assert(result.buttons.every(size => parseFloat(size) >= 14 * scale));
    geometry.push({ name, ...result }); await page.screenshot({ path: join(output, `${name}.png`), fullPage: true });
  }
  await layout('worktree-ai-wide');
  await page.evaluate(() => document.documentElement.style.fontSize = '125%'); await layout('worktree-ai-125', 1.25);
  await page.evaluate(() => document.documentElement.style.fontSize = '');
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } });
  await page.waitForFunction(() => innerWidth <= 650); await layout('worktree-ai-narrow');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } }); await page.waitForFunction(() => innerWidth > 1000);
  let release, captured; const gate = new Promise(resolve => release = resolve), capture = new Promise(resolve => captured = resolve);
  await page.route('**/create-ai', async route => { captured(); await gate; await route.fetch(); await route.abort('failed'); });
  await ai.getByRole('button', { name: 'Создать с ИИ', exact: true }).click(); await capture;
  await ai.getByRole('status', { name: 'ИИ подготавливает worktree', exact: true }).waitFor();
  assert.equal(await ai.getAttribute('aria-busy'), 'true'); assert(await ai.getByRole('textbox').first().isDisabled());
  release(); await dialog.getByRole('button', { name: 'Проверить исходный запрос', exact: true }).waitFor();
  assert.equal(posts.filter(post => post.path.endsWith('/create-ai')).length, 1);
  const firstId = posts.find(post => post.path.endsWith('/create-ai')).body.requestId;
  await page.unroute('**/create-ai'); await page.reload(); await open();
  assert.equal(await ai.getByRole('textbox', { name: 'Задача для нового worktree', exact: true }).inputValue(), description);
  await dialog.getByRole('button', { name: 'Проверить исходный запрос', exact: true }).click();
  const answer = ai.getByRole('textbox', { name: 'Ответ на уточнение ИИ', exact: true }); await answer.waitFor();
  assert.equal(posts.filter(post => post.path.endsWith('/create-ai'))[1].body.requestId, firstId, 'Lost response must check exactly the original input');
  assert.equal(await ai.getByRole('combobox', { name: 'Режим создания worktree', exact: true }).inputValue(), 'careful');
  assert(await ai.getByRole('combobox', { name: 'Модель создания worktree', exact: true }).isDisabled());
  await page.reload(); await open(); await answer.waitFor(); await layout('worktree-ai-question');
  await answer.fill('Родитель feature/parent; browser task');
  await ai.getByRole('button', { name: 'Ответить и продолжить', exact: true }).click(); await dialog.waitFor({ state: 'hidden' });
  await widget.getByRole('link', { name: 'Открыть созданный worktree', exact: true }).waitFor();
  const aiPosts = posts.filter(post => post.path.endsWith('/create-ai'));
  assert.equal(aiPosts.length, 3); assert.equal(aiPosts[2].body.previousRequestId, firstId); assert.equal(aiPosts[2].body.variant, 'careful');
  const created = await (await page.request.get(`${base}/api/plugins/git-worktrees/projects/${projectId}/receipts/${aiPosts[2].body.requestId}`)).json();
  assert.equal(created.result.kind, 'Created'); assert.equal(created.result.baseRef, 'refs/heads/feature/parent'); assert.equal(created.result.branch, 'feature/ai-browser'); assert.equal(created.result.upstream, null);
  await open(); await ai.getByRole('textbox', { name: 'Задача для нового worktree', exact: true }).fill('browser-model-failure');
  await ai.getByRole('button', { name: 'Создать с ИИ', exact: true }).click();
  await dialog.getByRole('alert').filter({ hasText: 'Fixture model failure' }).waitFor();
  assert.equal(await ai.getAttribute('aria-busy'), 'false'); assert.equal(await ai.getByRole('textbox', { name: 'Задача для нового worktree', exact: true }).inputValue(), 'browser-model-failure');
  await layout('worktree-ai-error');
  await page.reload(); await open(); await dialog.getByRole('alert').filter({ hasText: 'Fixture model failure' }).waitFor();
  await ai.getByRole('textbox', { name: 'Задача для нового worktree', exact: true }).fill('browser-unknown: сохранить описание при неизвестном результате');
  await ai.getByRole('button', { name: 'Создать с ИИ', exact: true }).click();
  const uncertain = dialog.locator('.creation-uncertain'); await uncertain.waitFor();
  await uncertain.getByRole('heading', { name: 'Создание не подтверждено', exact: true }).waitFor();
  assert.equal(await widget.getByRole('button', { name: 'Проверить исходный запрос', exact: true }).count(), 1, 'One recovery entry, not duplicated outside the dialog');
  assert(await ai.getByRole('button', { name: 'Создать с ИИ', exact: true }).isDisabled());
  assert.equal(await ai.getByRole('textbox', { name: 'Задача для нового worktree', exact: true }).inputValue(), 'browser-unknown: сохранить описание при неизвестном результате');
  assert.equal(await uncertain.locator('details').getAttribute('open'), null, 'Technical repetition is collapsed by default');
  const uncertainId = posts.filter(post => post.path.endsWith('/create-ai')).at(-1).body.requestId;
  const beforeInspect = posts.length;
  await uncertain.getByRole('button', { name: 'Проверить исходный запрос', exact: true }).click();
  await page.waitForFunction(id => document.querySelector('tg-worktree-create')?.pending?.body?.requestId === id && !document.querySelector('tg-worktree-create')?.busy, uncertainId);
  assert.equal(posts.length, beforeInspect, 'Known Unknown inspection is GET-only, not another AI/native POST');
  await layout('worktree-ai-uncertain');
  await dialog.getByRole('button', { name: 'Закрыть', exact: true }).click();
  await widget.getByRole('button', { name: 'Открыть проверку', exact: true }).click(); await uncertain.waitFor();
  await page.reload(); await open(); await uncertain.waitFor();
  // Only this owned fixture had an injected pre-Git failure; explicitly acknowledge
  // that inspection. This clears browser waiting, never rewrites the server receipt.
  page.once('dialog', dialog => dialog.accept());
  await uncertain.getByRole('button', { name: 'Исход проверен вручную — закрыть ожидание', exact: true }).click();
  await uncertain.waitFor({ state: 'hidden' });
  await dialog.locator('details.manual > summary').click();
  await dialog.getByRole('textbox', { name: 'Имя новой ветки', exact: true }).fill('feature/browser-manual');
  await dialog.getByRole('textbox', { name: 'Имя папки worktree', exact: true }).fill('browser-manual');
  await dialog.getByRole('button', { name: 'Создать', exact: true }).click(); await dialog.waitFor({ state: 'hidden' });
  assert.equal(posts.filter(post => post.path.endsWith('/create')).length, 1, 'Manual fallback must stay usable');
  await open();
  if (!await dialog.getByRole('combobox', { name: 'Режим ручного создания worktree', exact: true }).isVisible()) await dialog.locator('details.manual > summary').click();
  await dialog.getByRole('combobox', { name: 'Режим ручного создания worktree', exact: true }).selectOption('existing');
  await dialog.getByRole('combobox', { name: 'База или существующая ветка', exact: true }).selectOption('refs/heads/feature/existing-free');
  await dialog.getByRole('textbox', { name: 'Имя папки worktree', exact: true }).fill('browser-existing');
  await dialog.getByRole('button', { name: 'Создать', exact: true }).click(); await dialog.waitFor({ state: 'hidden' });
  assert.equal(posts.filter(post => post.path.endsWith('/create')).length, 2, 'Existing local branch mode must stay usable');
  await page.screenshot({ path: join(output, 'worktree-ai-created.png'), fullPage: true });
  // A durable original intent and real branch were seeded by the owned HTTP fixture.
  // Inject only its persisted browser draft; all recovery requests go to the actual plugin/module.
  const seededRecovery = await page.request.post(`${base}/fixture/creation-recovery`); assert(seededRecovery.ok());
  const recovery = await seededRecovery.json();
  await writeFile(join(output, 'creation-recovery-fixture.json'), JSON.stringify(recovery, null, 2));
  const originalReceipt = await readFile(recovery.receipt, 'utf8');
  await widget.evaluate((node, fixture) => {
    sessionStorage.setItem(node.key, JSON.stringify({ path: node.url('create-ai'), body: fixture.body, outcome: 'Unknown' }));
    sessionStorage.setItem(node.draftKey, JSON.stringify({ description: fixture.body.description, answer: '', clarification: null, created: null, lastOutcome: null, dialogOpen: true }));
  }, recovery);
  await page.reload(); await open(); await uncertain.waitFor();
  await uncertain.getByRole('button', { name: 'Проверить исходный запрос', exact: true }).click();
  const recover = uncertain.getByRole('button', { name: 'Восстановить исходное создание', exact: true }); await recover.waitFor();
  await layout('worktree-recovery-wide');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } });
  await page.waitForFunction(() => innerWidth <= 650); await layout('worktree-recovery-narrow');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } }); await page.waitForFunction(() => innerWidth > 1000);
  page.once('dialog', dialog => dialog.dismiss()); await recover.click(); assert.equal(posts.filter(post => post.path.endsWith('/recover')).length, 0);
  page.once('dialog', dialog => dialog.accept()); await recover.click(); await dialog.waitFor({ state: 'hidden' });
  await widget.getByRole('link', { name: 'Открыть созданный worktree', exact: true }).waitFor();
  assert.equal(posts.filter(post => post.path.endsWith('/recover')).length, 1);
  assert.equal(posts.filter(post => post.path.endsWith('/create-ai') && post.body.requestId === recovery.requestId).length, 1, 'Only the exact historical AI replay follows explicit recovery');
  assert.equal(await readFile(recovery.receipt, 'utf8'), originalReceipt, 'Original Unknown receipt must stay unchanged');
  await page.reload(); await widget.getByRole('link', { name: 'Открыть созданный worktree', exact: true }).waitFor();
  await page.screenshot({ path: join(output, 'worktree-recovery-completed.png'), fullPage: true });
  assert.deepEqual(errors, []); assert.deepEqual(serverErrors, []);
  await writeFile(join(output, 'worktree-ai-browser-result.json'), JSON.stringify({ passed: true, posts, geometry, errors, serverErrors, spinner: true, reducedMotion: true, lostResponseExactReplay: true, clarificationRestored: true, created }, null, 2));
  console.log(`PASS visible Chrome AI worktree: question/reload/answer, lost-response exact replay, selected model/variant, parent creation, failure and manual new/existing fallback; ${output}`);
} catch (error) {
  await page?.screenshot({ path: join(output, 'worktree-ai-failure.png'), fullPage: true }).catch(() => {});
  const state = await page?.locator('tg-worktree-create').evaluate(node => ({ error: node.error, notice: node.notice, pending: node.pending,
    description: node.description, clarification: node.clarification, key: node.key, draftAddress: node.draftAddress,
    dialogOpen: node.shadowRoot.querySelector('dialog')?.open, connected: node.isConnected, lastOutcome: node.lastOutcome,
    draft: sessionStorage.getItem(node.draftKey), html: node.shadowRoot.innerHTML })).catch(() => null);
  await writeFile(join(output, 'worktree-ai-failure.json'), JSON.stringify({ error: error.message, state, posts, errors, serverErrors }, null, 2));
  throw error;
} finally { await browser.close(); }
