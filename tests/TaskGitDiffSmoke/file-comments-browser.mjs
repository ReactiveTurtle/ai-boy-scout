import assert from 'node:assert/strict';
import { readFile, writeFile, mkdir } from 'node:fs/promises';
import { resolve, sep, normalize } from 'node:path';
import { pathToFileURL } from 'node:url';
import { checkLocalFontBrowser } from '../LocalMaterialSymbolsSmoke/check.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const url = new URL(process.argv[2]);
assert(['127.0.0.1', 'localhost'].includes(url.hostname), 'Isolated localhost fixture only');
const output = resolve(process.argv[3]); await mkdir(output, { recursive: true });
assert(/artifacts[\\/]task-git-status[\\/][0-9a-f]{32}$/.test(output), 'Refuse file mutations outside a unique owned Git fixture');
const api = url.origin + '/api' + url.pathname + '/git';
const commentsApi = api + '/comments';
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA,
  'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null });
const page = await context.newPage(); page.setDefaultTimeout(30000);
const errors = [], writes = [], external = [], posts = [], evidence = [];
page.on('pageerror', error => errors.push(error.message));
page.on('request', request => {
  const requestUrl = new URL(request.url());
  if (requestUrl.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) {
    writes.push(requestUrl.pathname);
    if (request.url() === commentsApi) posts.push(request.postDataJSON());
  }
});
await context.route('**/*', route => {
  const target = new URL(route.request().url());
  if (['http:', 'https:'].includes(target.protocol) && !['127.0.0.1', 'localhost', '[::1]'].includes(target.hostname)) {
    external.push(target.href); return route.abort();
  }
  return route.continue();
});
const get = async path => { const response = await page.request.get(path); assert(response.ok(), path); return response.json(); };
const workflow = run => JSON.stringify({ id: run.id, status: run.status, currentStageExecutionId: run.currentStageExecutionId,
  currentArtifactId: run.currentArtifactId, currentUserPrompt: run.currentUserPrompt, pendingUserResponse: run.pendingUserResponse,
  taskLog: run.taskLog, artifacts: run.artifacts.map(item => ({ id: item.id, kind: item.kind, content: item.content, documentType: item.documentType })) });
const panel = page.locator('#task-diff-panel');
const notes = panel.getByRole('region', { name: 'Файловые комментарии', exact: true });
const form = panel.getByRole('form', { name: 'Комментарий ко всему файлу', exact: true });
const field = panel.getByRole('textbox', { name: 'Текст комментария', exact: true });
const history = notes.locator('.comment-history');
const files = panel.locator('.file-list');
const article = path => panel.getByRole('article', { name: 'Diff файла ' + path, exact: true });
const entry = text => panel.locator('.comment-entry').filter({ has: page.getByText(text, { exact: true }) });
const readDiff = async () => {
  const response = page.waitForResponse(r => r.url() === api + '/diff' && r.request().method() === 'GET');
  await panel.getByRole('button', { name: 'Перечитать рабочие изменения', exact: true }).click();
  assert((await response).ok());
  await page.waitForFunction(() => document.querySelector('#task-diff-panel .diff-shell')?.getAttribute('aria-busy') === 'false');
};
const select = async path => {
  await panel.getByRole('navigation', { name: 'Просмотр Diff' }).getByRole('button', { name: 'Изменения', exact: true }).click();
  if (!await files.evaluate(el => el.open)) await files.locator(':scope > summary').click();
  const button = files.locator(`button[data-file-path=${JSON.stringify(path)}]`);
  await button.evaluate(node => { for (let parent = node.parentElement; parent; parent = parent.parentElement) if (parent instanceof HTMLDetailsElement) parent.open = true; });
  await button.click(); await article(path).waitFor();
};
const begin = async path => {
  await select(path); await article(path).getByRole('button', { name: 'Прокомментировать файл ' + path, exact: true }).click(); await form.waitFor();
  assert.equal(await form.evaluate(node => node.closest('article')?.dataset.filePath), path, 'The editor belongs to the requested file');
  assert(await form.evaluate(node => !!(node.closest('article').querySelector('.file-body').compareDocumentPosition(node) & Node.DOCUMENT_POSITION_FOLLOWING)), 'The editor follows the file Diff, not the toolbar');
  assert.equal(await panel.locator('#task-file-comment-text').count(), 1, 'One shared draft has exactly one editor');
};
const save = async text => {
  await field.fill(text);
  await form.getByRole('button', { name: 'Сохранить комментарий', exact: true }).click();
  await entry(text).waitFor(); await form.waitFor({ state: 'detached' });
  return await entry(text).getAttribute('data-comment-id');
};
const check = async (name, scale = 1) => {
  const layout = await panel.evaluate(root => {
    const visible = node => !!node.getClientRects().length;
    const nodes = [...root.querySelectorAll('.comment-composer p,.comment-composer button,.comment-composer label,.comment-composer h3,.comment-history p,.comment-history button,.comment-history summary,.comment-entry p,.comment-entry button')].filter(visible);
    const actions = [...root.querySelectorAll('.composer-actions button')].filter(visible).map(node => node.getBoundingClientRect());
    return { width: innerWidth, height: innerHeight, overflow: document.documentElement.scrollWidth > innerWidth + 1,
      clipped: nodes.filter(node => node.clientWidth && (node.scrollWidth > node.clientWidth + 2 || node.scrollHeight > node.clientHeight + 2)).map(node => node.textContent?.slice(0, 120)),
      overlap: actions.some((a, index) => actions.slice(index + 1).some(b => Math.min(a.right, b.right) - Math.max(a.left, b.left) > 1 && Math.min(a.bottom, b.bottom) - Math.max(a.top, b.top) > 1)),
      textareaSizes: [...root.querySelectorAll('textarea')].filter(visible).map(node => getComputedStyle(node).fontSize),
      bodySizes: [...root.querySelectorAll('.comment-text')].filter(visible).map(node => getComputedStyle(node).fontSize),
      buttonSizes: [...root.querySelectorAll('button')].filter(visible).map(node => getComputedStyle(node).fontSize),
      timeSizes: [...root.querySelectorAll('time')].filter(visible).map(node => getComputedStyle(node).fontSize) };
  });
  assert.equal(layout.overflow, false, name); assert.deepEqual(layout.clipped, [], name); assert.equal(layout.overlap, false, name);
  assert(layout.textareaSizes.every(value => value === `${16 * scale}px`)); assert(layout.bodySizes.every(value => value === `${16 * scale}px`));
  assert(layout.buttonSizes.every(value => value === `${14 * scale}px`)); assert(layout.timeSizes.every(value => value === `${12 * scale}px`));
  evidence.push({ name, ...layout });
  await page.screenshot({ path: resolve(output, name + '.png'), fullPage: true });
};
let restorePath, originalBytes;
try {
  const git = await get(api);
  const key = value => process.platform === 'win32' ? normalize(value).toUpperCase() : normalize(value);
  assert(key(git.worktreePath).startsWith(key(output) + sep), 'Only mutate this fixture worktree');
  restorePath = resolve(git.worktreePath, 'новый & файл.txt'); originalBytes = await readFile(restorePath);
  const before = workflow(await get(url.origin + '/api' + url.pathname + '/process-run'));
  const taskId = url.pathname.split('/').at(-1), projectId = url.pathname.split('/')[2];
  const outboxKey = `todograph:file-comment-pending:v1:${projectId}:${taskId}`;
  const tag = 'UI-' + crypto.randomUUID().slice(0, 8);
  await page.goto(url.href);
  await page.getByRole('tab', { name: 'Сейчас', exact: true }).waitFor();
  assert.equal(await page.locator('.comment-entry').count(), 0, 'Task opening does not eagerly load comment history');
  await page.getByRole('tab', { name: 'Diff', exact: true }).click();
  await panel.getByRole('navigation', { name: 'Файлы Diff' }).waitFor();
  await notes.locator('.history-count').filter({ hasText: 'Загружено:' }).waitFor({ state: 'attached' });
  assert.equal(await history.evaluate(el => el.open), false, 'Details do not overwhelm the initial code view');
  assert.equal(await history.isVisible(), false, 'History has a compact separate entry, not an always-expanded block above code');
  await panel.getByRole('navigation', { name: 'Просмотр Diff' }).getByRole('button', { name: /^Комментарии/ }).click();
  await panel.locator('.workspace').waitFor({ state: 'hidden' });
  assert.equal(await panel.locator('.workspace').isVisible(), false, 'Comments view replaces the code pane, not the editor/recovery state');
  await notes.getByRole('button', { name: 'Загрузить прежние комментарии', exact: true }).click();
  await page.waitForFunction(() => document.querySelectorAll('#task-diff-panel .comment-entry').length > 50);
  const initialIds = await notes.locator('.comment-entry').evaluateAll(nodes => nodes.map(node => node.dataset.commentId));
  assert.equal(new Set(initialIds).size, initialIds.length, 'History pages have no duplicates');
  evidence.push({ name: 'actual-paged-task-history', count: initialIds.length });

  const firstText = tag + ' · Замечание ко всему файлу\n<img src=x onerror="globalThis.__commentXss=1">';
  await begin('новый & файл.txt'); await field.fill(firstText);
  await page.getByRole('tab', { name: 'Задача', exact: true }).click(); await page.getByRole('tab', { name: 'Diff', exact: true }).click();
  assert.equal(await field.inputValue(), firstText, 'Draft survives tab changes');
  await check('file-comment-composer-wide');
  const firstId = await save(firstText);
  assert.equal(await panel.locator('.comment-entry img').count(), 0); assert.equal(await page.evaluate(() => globalThis.__commentXss), undefined);
  assert.equal(await panel.getByRole('navigation', { name: 'Просмотр Diff' }).getByRole('button', { name: 'Изменения', exact: true }).getAttribute('aria-pressed'), 'true', 'Saving stays beneath the file, not the global history');
  assert.equal(await entry(firstText).evaluate(node => node.closest('article')?.dataset.filePath), 'новый & файл.txt');
  await entry(firstText).getByRole('button', { name: 'Исходная версия и Diff', exact: true }).click();
  assert.match(await entry(firstText).locator('.original-patch').innerText(), /<img src=x onerror=/);
  await check('file-comment-saved-history');

  await begin('новый & файл.txt');
  const revisedText = tag + ' · Черновик прежней редакции, который нельзя молча перепривязать';
  await field.fill(revisedText);
  await writeFile(restorePath, 'Изменённое содержимое для настоящего stale conflict\n');
  const rejected = page.waitForResponse(r => r.url() === commentsApi && r.request().method() === 'POST' && r.status() === 409);
  await form.getByRole('button', { name: 'Сохранить комментарий', exact: true }).click(); await rejected;
  await panel.getByRole('alert').filter({ hasText: 'Версия файла' }).waitFor();
  assert.equal(await field.inputValue(), revisedText);
  assert.equal(await form.getByRole('button', { name: 'Сохранить комментарий', exact: true }).isDisabled(), true);
  const rejectedRequest = posts.at(-1);
  await readDiff();
  assert.equal(await field.inputValue(), revisedText, 'Reread does not rewrite the draft or target');
  assert.equal(await form.getByRole('button', { name: 'Сохранить комментарий', exact: true }).isDisabled(), true);
  assert.match(await entry(firstText).locator('.comment-state').innerText(), /Другая версия/);
  await form.getByRole('button', { name: 'Использовать показанную версию файла', exact: true }).click();
  const revisedId = await save(revisedText);
  assert.notEqual(posts.at(-1).requestId, rejectedRequest.requestId);
  assert.notEqual(posts.at(-1).expectedVersion.id, rejectedRequest.expectedVersion.id);
  assert.match(await entry(firstText).locator('.original-patch').innerText(), /<img src=x onerror=/, 'Old patch was not rewritten');
  await check('file-comment-explicit-rebind');

  await (await import('node:fs/promises')).unlink(restorePath);
  await readDiff();
  await panel.getByRole('navigation', { name: 'Просмотр Diff' }).getByRole('button', { name: /^Комментарии/ }).click();
  assert.equal(await files.locator('button[data-file-path="новый & файл.txt"]').count(), 0);
  assert.match(await entry(revisedText).locator('.comment-state').innerText(), /Файла нет в текущем Diff/);
  await entry(revisedText).getByRole('button', { name: 'Исходная версия и Diff', exact: true }).click();
  assert.match(await entry(revisedText).locator('.original-patch').innerText(), /Изменённое содержимое/);
  evidence.push({ name: 'history-after-file-leaves-real-diff', firstId, revisedId });

  for (const path of ['binary.bin', 'большой.txt', 'пустой.txt']) {
    await begin(path);
    if (path === 'большой.txt') await form.getByText(/комментарий сохранит наблюдение метаданных/).waitFor();
    const text = tag + ' · Заметка: ' + path;
    await save(text);
    if (path === 'большой.txt') assert.match(await entry(text).locator('.comment-state').innerText(), /Содержимое не подтверждено/);
  }

  await begin('task.txt');
  const lostText = tag + ' · Отправка с потерянным ответом';
  await field.fill(lostText);
  let dropped = false, committed;
  await page.route(commentsApi, async route => {
    if (route.request().method() === 'POST' && !dropped) {
      dropped = true; const response = await route.fetch(); assert(response.ok()); committed = await response.json(); await route.abort('failed');
    } else await route.continue();
  });
  await form.getByRole('button', { name: 'Сохранить комментарий', exact: true }).click();
  await panel.getByRole('alert').filter({ hasText: 'Не удалось подтвердить сохранение' }).waitFor();
  assert.equal(await field.isDisabled(), true);
  await page.getByRole('tab', { name: 'Сейчас', exact: true }).click();
  assert.equal(await page.locator('#task-diff-tab .attention-dot').count(), 1, 'Unknown send remains visible from another task panel');
  assert.match(await page.locator('#task-diff-tab').getAttribute('aria-description'), /требует проверки/);
  await page.getByRole('tab', { name: 'Diff', exact: true }).click();
  const lostRequest = posts.at(-1);
  const stored = await page.evaluate(key => JSON.parse(sessionStorage.getItem(key)), outboxKey);
  assert.deepEqual(stored.request, lostRequest);
  const postCount = posts.length;
  await page.reload();
  await form.getByRole('button', { name: 'Проверить и повторить сохранение', exact: true }).waitFor();
  assert.equal(await field.inputValue(), lostText); assert.equal(await field.isDisabled(), true);
  assert.equal(posts.length, postCount, 'Reload never automatically POSTs or generates a new send');
  await page.unroute(commentsApi);
  await form.getByRole('button', { name: 'Проверить и повторить сохранение', exact: true }).click();
  await entry(lostText).waitFor(); await form.waitFor({ state: 'detached' });
  assert.deepEqual(posts.at(-1), lostRequest, 'Recovery reuses the exact original payload/RequestId');
  assert.equal(await entry(lostText).getAttribute('data-comment-id'), committed.id);
  assert.equal(await entry(lostText).count(), 1);
  assert.equal(await page.evaluate(key => sessionStorage.getItem(key), outboxKey), null);
  assert.equal(await page.locator('#task-diff-tab .attention-dot').count(), 0, 'Confirmed outcome clears the global task-panel attention cue');
  evidence.push({ name: 'actual-commit-lost-http-response-reload-replay', commentId: committed.id, requestId: lostRequest.requestId });

  // A reload drops the detail cache: original patch is fetched only when explicitly opened.
  await panel.getByRole('navigation', { name: 'Просмотр Diff' }).getByRole('button', { name: /^Комментарии/ }).click();
  let detailReads = 0;
  page.on('request', request => { if (request.url() === commentsApi + '/' + committed.id) detailReads++; });
  assert.equal(detailReads, 0);
  await entry(lostText).getByRole('button', { name: 'Исходная версия и Diff', exact: true }).click();
  await page.reload();
  await panel.getByRole('navigation', { name: 'Файлы Diff' }).waitFor();
  await panel.getByRole('navigation', { name: 'Просмотр Diff' }).getByRole('button', { name: /^Комментарии/ }).click();
  await entry(lostText).waitFor();
  assert.equal(detailReads, 0, 'Neither reload nor history metadata eagerly fetches a patch');
  await entry(lostText).getByRole('button', { name: 'Исходная версия и Diff', exact: true }).click();
  await entry(lostText).locator('.original-patch').waitFor(); assert.equal(detailReads, 1);

  await begin('очень-длинное-русское-имя-файла-проверки.txt');
  await field.fill(tag + ' · Длинное русское замечание для проверки переноса текста и кнопок без уменьшения шрифта.\n' + 'Проверить доступность формы. '.repeat(12));
  await check('file-comment-long-russian-wide');
  const cdp = await context.newCDPSession(page); const { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 500, height: 900 } });
  await page.waitForFunction(() => innerWidth <= 650);
  await check('file-comment-narrow');
  await page.evaluate(() => document.documentElement.style.fontSize = '125%');
  await check('file-comment-enlarged-font', 1.25);
  await page.evaluate(() => document.documentElement.style.fontSize = '');
  const beforeQuota = posts.length;
  await page.evaluate(() => {
    window.__storageSetItem = Storage.prototype.setItem;
    Storage.prototype.setItem = function(key, value) { if (key.startsWith('todograph:file-comment-pending:')) throw new DOMException('Fixture storage full', 'QuotaExceededError'); return window.__storageSetItem.call(this, key, value); };
  });
  await form.getByRole('button', { name: 'Сохранить комментарий', exact: true }).click();
  await panel.getByRole('alert').filter({ hasText: 'Запрос не отправлен' }).waitFor();
  assert.equal(posts.length, beforeQuota); assert.equal(await field.isDisabled(), false);
  await check('file-comment-storage-error-narrow');
  await page.evaluate(() => Storage.prototype.setItem = window.__storageSetItem);
  await form.getByRole('button', { name: 'Отменить черновик', exact: true }).click();
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });

  await page.evaluate(key => sessionStorage.setItem(key, '{broken'), outboxKey);
  const beforeCorrupt = posts.length; await page.reload();
  await panel.getByRole('button', { name: 'Проверил историю — сбросить повреждённую отправку', exact: true }).waitFor();
  await panel.getByRole('button', { name: 'Открыть историю для проверки', exact: true }).click();
  await entry(lostText).waitFor();
  assert.equal(posts.length, beforeCorrupt);
  await panel.getByRole('button', { name: 'Проверил историю — сбросить повреждённую отправку', exact: true }).click();
  assert.equal(await page.evaluate(key => sessionStorage.getItem(key), outboxKey), null);
  assert.equal(posts.length, beforeCorrupt, 'Acknowledging corrupt local recovery does not create or replay any comment');

  const actualSnapshot = await get(api + '/diff');
  await page.route(api + '/diff', route => route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify({ ...actualSnapshot, files: [] }) }));
  await readDiff();
  await panel.getByText('Изменений относительно origin базы нет.', { exact: true }).waitFor();
  await entry(lostText).waitFor();
  evidence.push({ name: 'controlled-empty-diff-ui-state-history-visible', actualGitEmptyNotClaimed: true });
  await page.unroute(api + '/diff');
  assert.equal(workflow(await get(url.origin + '/api' + url.pathname + '/process-run')), before, 'UI notes never submit agent work or alter the run');
  assert(writes.every(path => path.endsWith('/git/comments')), JSON.stringify(writes));
  assert.deepEqual(errors, []); assert.deepEqual(external, []);
  const localFont = await checkLocalFontBrowser(page);
  await writeFile(resolve(output, 'file-comments-browser-result.json'), JSON.stringify({ evidence, posts, writes, errors, external, localFont,
    passiveWorkflowUnchanged: true, ownFixtureFilesOnly: true, viewport: null, browser: 'visible Google Chrome --start-maximized' }, null, 2));
  console.log(`PASS actual Git/HTTP/SQLite whole-file comment UI: save/history/paging/old patch, draft/stale/rebind, actual lost reply+reload+same-ID recovery, weak/binary/empty notes, storage failure/corruption, typography/layout and no agent actions; ${output}`);
} catch (error) {
  await page.screenshot({ path: resolve(output, 'file-comments-browser-failure.png'), fullPage: true }).catch(() => {});
  console.error({ historyVisible: await history.isVisible().catch(() => false), composerVisible: await form.isVisible().catch(() => false),
    errors: await panel.getByRole('alert').allTextContents().catch(() => []), posts: posts.length }); throw error;
} finally {
  if (restorePath && originalBytes) await writeFile(restorePath, originalBytes);
  await browser.close();
}
