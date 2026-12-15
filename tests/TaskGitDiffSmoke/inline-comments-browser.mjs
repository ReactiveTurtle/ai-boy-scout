import assert from 'node:assert/strict';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, normalize, sep } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const url = new URL(process.argv[2]), output = resolve(process.argv[3]);
assert(['127.0.0.1', 'localhost'].includes(url.hostname));
assert(/artifacts[\\/]task-git-status[\\/][0-9a-f]{32}$/.test(output));
await mkdir(output, { recursive: true });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null }); const page = await context.newPage(); page.setDefaultTimeout(30000);
const api = url.origin + '/api' + url.pathname, commentsApi = api + '/git/comments';
const panel = page.locator('#task-diff-panel'), files = panel.locator('.file-list');
const form = panel.getByRole('form', { name: 'Комментарий к строке', exact: true });
const field = panel.getByRole('textbox', { name: 'Текст комментария', exact: true });
const article = path => panel.getByRole('article', { name: 'Diff файла ' + path, exact: true });
const entry = text => panel.locator('.comment-entry').filter({ has: page.getByText(text, { exact: true }) });
const errors = [], writes = [], posts = [], evidence = [], originals = new Map();
page.on('pageerror', error => errors.push(error.message));
page.on('request', request => { if (new URL(request.url()).pathname.startsWith('/api/') && request.method() !== 'GET') {
  writes.push(new URL(request.url()).pathname); if (request.url() === commentsApi) posts.push(request.postDataJSON());
} });
const get = async path => { const response = await page.request.get(path); assert(response.ok()); return response.json(); };
const workflow = run => JSON.stringify({ id: run.id, status: run.status, currentStageExecutionId: run.currentStageExecutionId, taskLog: run.taskLog, artifacts: run.artifacts });
const select = async path => {
  await panel.getByRole('navigation', { name: 'Просмотр Diff' }).getByRole('button', { name: 'Изменения', exact: true }).click();
  if (!await files.evaluate(node => node.open)) await files.locator(':scope > summary').click();
  const button = files.locator('button[data-file-path=' + JSON.stringify(path) + ']');
  await button.evaluate(node => { for (let parent = node.parentElement; parent; parent = parent.parentElement) if (parent instanceof HTMLDetailsElement) parent.open = true; });
  await button.click(); await article(path).waitFor();
};
const reread = async () => {
  const response = page.waitForResponse(response => response.url() === api + '/git/diff' && response.request().method() === 'GET');
  await panel.getByRole('button', { name: 'Перечитать рабочие изменения', exact: true }).click(); assert((await response).ok());
  await page.waitForFunction(() => document.querySelector('#task-diff-panel .diff-shell')?.getAttribute('aria-busy') === 'false');
};
const begin = async (path, side, number, keyboard = false) => {
  await select(path);
  const button = article(path).getByRole('button', { name: `Прокомментировать строку ${number} (${side === 'Old' ? 'Было' : 'Стало'}) файла ${path}`, exact: true });
  const text = await button.evaluate(node => node.closest('tr').querySelector('.code code').textContent);
  if (keyboard) { await button.focus(); await button.press('Enter'); } else await button.click();
  await form.waitFor(); assert.equal(await form.evaluate(node => node.closest('article')?.dataset.filePath), path);
  assert(await form.evaluate(node => !!(node.closest('article').querySelector('.file-body').compareDocumentPosition(node) & Node.DOCUMENT_POSITION_FOLLOWING)));
  assert.equal(await form.locator('.original-line').textContent(), text);
  assert.equal(await panel.locator('#task-file-comment-text').count(), 1);
  return text;
};
const save = async (text, side, number, source) => {
  await field.fill(text); await form.getByRole('button', { name: 'Сохранить комментарий', exact: true }).click();
  await entry(text).waitFor(); await form.waitFor({ state: 'detached' });
  assert.match(await entry(text).locator('.comment-line').innerText(), new RegExp(`${side === 'Old' ? 'Было' : 'Стало'} · строка ${number}`));
  assert.equal(await entry(text).locator('.original-line').textContent(), source);
  assert.deepEqual(posts.at(-1).line, { side, number }); assert.equal('text' in posts.at(-1).line, false);
  return entry(text).getAttribute('data-comment-id');
};
try {
  const git = await get(api + '/git'); const key = path => normalize(path).toUpperCase();
  assert(key(git.worktreePath).startsWith(key(output) + sep));
  for (const name of ['shared.txt', 'переименованный & файл.txt']) originals.set(resolve(git.worktreePath, name), await readFile(resolve(git.worktreePath, name)));
  const before = workflow(await get(api + '/process-run')), tag = 'INLINE-' + crypto.randomUUID().slice(0, 8);
  await page.goto(url.href); await files.waitFor();
  const oldSource = await begin('shared.txt', 'Old', 1), oldText = tag + ' old <img src=x onerror="globalThis.__inlineXss=1">';
  const oldId = await save(oldText, 'Old', 1, oldSource);
  const newSource = await begin('shared.txt', 'New', 1, true), newText = tag + ' new';
  const newId = await save(newText, 'New', 1, newSource); assert.notEqual(oldId, newId);
  assert.equal(await panel.locator('.diff-hunk .line-comment,.diff-note .line-comment').count(), 0);
  assert.equal(await panel.locator('.comment-entry img,.comment-entry script').count(), 0); assert.equal(await page.evaluate(() => globalThis.__inlineXss), undefined);
  await page.screenshot({ path: resolve(output, 'inline-old-new-below-file.png') });

  // A real renamed file with an unchanged context line provides both file-side coordinates.
  const renamed = resolve(git.worktreePath, 'переименованный & файл.txt');
  await writeFile(renamed, 'changed\nunchanged second line\n'); await reread();
  for (const side of ['Old', 'New']) {
    const source = await begin('переименованный & файл.txt', side, 2);
    assert.equal(source, 'unchanged second line'); await save(tag + ' context ' + side, side, 2, source);
  }
  await select('deleted.txt'); assert.equal(await article('deleted.txt').locator('[data-new-line] .line-comment').count(), 0);
  const deleted = await begin('deleted.txt', 'Old', 1); await save(tag + ' deleted', 'Old', 1, deleted);
  await select('no-newline.txt'); assert.equal(await article('no-newline.txt').locator('.diff-note .line-comment').count(), 0);
  await select('binary.bin'); assert.equal(await article('binary.bin').locator('.line-comment').count(), 0);
  evidence.push({ name: 'old-new-context-renamed-deleted-eof-safe-text', oldId, newId });

  await begin('shared.txt', 'New', 1); const staleText = tag + ' keep draft across explicit new line'; await field.fill(staleText);
  const shared = resolve(git.worktreePath, 'shared.txt'); await writeFile(shared, 'inserted first\n' + originals.get(shared).toString('utf8'));
  const rejected = page.waitForResponse(response => response.url() === commentsApi && response.status() === 409);
  await form.getByRole('button', { name: 'Сохранить комментарий', exact: true }).click(); await rejected;
  const rejectedPayload = posts.at(-1); await reread();
  assert.equal(await field.inputValue(), staleText); assert.equal(await form.getByRole('button', { name: 'Сохранить комментарий', exact: true }).isDisabled(), true);
  assert.equal(await form.getByRole('button', { name: 'Использовать показанную версию файла', exact: true }).count(), 0);
  const source2 = await begin('shared.txt', 'New', 2); assert.equal(await field.inputValue(), staleText);
  await save(staleText, 'New', 2, source2);
  assert.notEqual(posts.at(-1).requestId, rejectedPayload.requestId); assert.notEqual(posts.at(-1).expectedVersion.id, rejectedPayload.expectedVersion.id);
  assert.equal(await entry(newText).locator('.original-line').textContent(), newSource);
  assert.match(await entry(newText).locator('.comment-state').innerText(), /Другая версия/);
  evidence.push({ name: 'real-stale-explicit-reselection-preserves-text-not-old-coordinate', from: rejectedPayload.line, to: posts.at(-1).line });

  await begin('shared.txt', 'New', 2); const lostText = tag + ' exact inline lost-response recovery'; await field.fill(lostText);
  let dropped = false, committed;
  await page.route(commentsApi, async route => {
    if (route.request().method() === 'POST' && !dropped) { dropped = true; const response = await route.fetch(); assert(response.ok()); committed = await response.json(); await route.abort('failed'); }
    else await route.continue();
  });
  await form.getByRole('button', { name: 'Сохранить комментарий', exact: true }).click();
  await panel.getByRole('alert').filter({ hasText: 'Не удалось подтвердить сохранение' }).waitFor();
  const payload = posts.at(-1), count = posts.length;
  await page.reload(); await form.getByRole('button', { name: 'Проверить и повторить сохранение', exact: true }).waitFor();
  assert.equal(posts.length, count); assert.equal(await field.inputValue(), lostText); assert.equal(await field.isDisabled(), true);
  assert.match(await form.locator('.line-label').innerText(), /Стало · строка 2/); assert.equal(await panel.locator('#task-file-comment-text').count(), 1);
  await page.unroute(commentsApi); await form.getByRole('button', { name: 'Проверить и повторить сохранение', exact: true }).click();
  await entry(lostText).waitFor(); assert.deepEqual(posts.at(-1), payload); assert.equal(await entry(lostText).getAttribute('data-comment-id'), committed.id);
  evidence.push({ name: 'actual-inline-commit-lost-reply-reload-exact-payload-replay', id: committed.id, line: committed.target.line });

  await begin('shared.txt', 'New', 2, true); await field.fill('Длинное русское замечание к строке. '.repeat(12));
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 500, height: 900 } });
  await page.waitForFunction(() => innerWidth <= 650); await page.evaluate(() => document.documentElement.style.fontSize = '125%');
  await form.waitFor(); assert.equal(await field.evaluate(node => getComputedStyle(node).fontSize), '20px');
  assert.equal(await page.evaluate(() => document.documentElement.scrollWidth > innerWidth + 1), false);
  await field.scrollIntoViewIfNeeded();
  const narrow = await form.evaluate(root => {
    const buttons = [...root.querySelectorAll('button')], boxes = buttons.map(node => node.getBoundingClientRect());
    return { font: getComputedStyle(root.querySelector('textarea')).fontSize, buttons: buttons.map(node => getComputedStyle(node).fontSize),
      clipped: [...root.querySelectorAll('label,button,h3,.line-label,.target-version,.target-path')].filter(node => node.clientWidth && node.scrollWidth > node.clientWidth + 2).map(node => node.textContent),
      overlap: boxes.some((a, i) => boxes.slice(i + 1).some(b => Math.min(a.right, b.right) - Math.max(a.left, b.left) > 1 && Math.min(a.bottom, b.bottom) - Math.max(a.top, b.top) > 1)) };
  });
  assert.deepEqual(narrow.clipped, []); assert.equal(narrow.overlap, false); assert(narrow.buttons.every(size => size === '17.5px'));
  evidence.push({ name: 'visible-inline-composer-narrow125-font-wrapping-controls', ...narrow });
  await page.screenshot({ path: resolve(output, 'inline-narrow-enlarged.png') });
  await form.getByRole('button', { name: 'Отменить черновик', exact: true }).click();
  assert.equal(workflow(await get(api + '/process-run')), before);
  assert(writes.every(path => path.endsWith('/git/comments'))); assert.deepEqual(errors, []);
  await writeFile(resolve(output, 'inline-comments-browser-result.json'), JSON.stringify({ evidence, posts, writes, errors, unchangedWorkflow: true, browser: 'visible maximized Google Chrome, viewport:null; explicit narrow check' }, null, 2));
  console.log('PASS inline Chrome: file-side numbers, below-file editor/notes, keyboard, renamed context/deleted/EOF/binary, real stale+reselection and lost-reply+reload+exact replay, narrow125%, no agent actions: ' + output);
} catch (error) { await page.screenshot({ path: resolve(output, 'inline-comments-failure.png') }).catch(() => {}); console.error({ errors, posts: posts.length }); throw error; }
finally { for (const [path, bytes] of originals) await writeFile(path, bytes); await browser.close(); }
