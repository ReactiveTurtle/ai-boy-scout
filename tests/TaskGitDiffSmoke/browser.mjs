import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
import { promisify } from 'node:util';
import { execFile } from 'node:child_process';
import { checkLocalFontBrowser } from '../LocalMaterialSymbolsSmoke/check.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const live = process.argv.includes('--live');
const output = live ? resolve('artifacts/task-git-diff/live') : resolve(process.argv[3] ?? 'artifacts/task-git-diff/browser');
await mkdir(output, { recursive: true });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA,
  'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null });
const page = await context.newPage(); page.setDefaultTimeout(30000);
const errors = [], writes = [], external = [], evidence = [];
page.on('pageerror', error => errors.push(error.message));
page.on('request', request => { if (new URL(request.url()).pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) writes.push(new URL(request.url()).pathname); });
await context.route('**/*', route => {
  const url = new URL(route.request().url());
  if (['http:', 'https:'].includes(url.protocol) && !['127.0.0.1', 'localhost', '[::1]'].includes(url.hostname)) { external.push(url.href); return route.abort(); }
  if (live && url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(route.request().method())) return route.abort();
  return route.continue();
});
const panel = page.locator('#task-diff-panel');
const tab = page.getByRole('tab', { name: 'Diff', exact: true });
const files = panel.locator('.file-list');
const readButton = panel.getByRole('button', { name: 'Перечитать рабочие изменения', exact: true });
const refreshButton = panel.getByRole('button', { name: 'Обновить Diff из origin', exact: true });
const article = path => panel.getByRole('article', { name: 'Diff файла ' + path, exact: true });
const filter = panel.getByRole('searchbox', { name: 'Фильтр файлов', exact: true });
const showChanges = () => panel.getByRole('navigation', { name: 'Просмотр Diff' }).getByRole('button', { name: 'Изменения', exact: true }).click();
const showComments = () => panel.getByRole('navigation', { name: 'Просмотр Diff' }).getByRole('button', { name: /^Комментарии/ }).click();
const openFiles = async () => { await showChanges(); if (!await files.evaluate(el => el.open)) await files.locator(':scope > summary').click(); };
const countIs = async (locator, count, message) => {
  if (count) await locator.nth(count - 1).waitFor({ state: 'attached' });
  await locator.nth(count).waitFor({ state: 'detached' });
  assert.equal(await locator.count(), count, message);
};
const select = async path => {
  await openFiles();
  const target = files.locator(`button[data-file-path=${JSON.stringify(path)}]`);
  await target.evaluate(node => { for (let parent = node.parentElement; parent; parent = parent.parentElement) if (parent instanceof HTMLDetailsElement) parent.open = true; });
  await target.click();
  await page.waitForFunction(path => document.querySelector('#task-diff-panel article')?.getAttribute('data-file-path') === path, path);
  await article(path).getByRole('heading', { name: path.split('/').at(-1), exact: true }).waitFor();
};
const check = async (name, scale = 1) => {
  const layout = await panel.evaluate(el => {
    const visible = node => !!node.getClientRects().length;
    const nodes = [...el.querySelectorAll('h2,h3,button,td,th,.base,summary')].filter(visible);
    const controls = [...el.querySelectorAll('header button')].filter(visible).map(node => node.getBoundingClientRect());
    return { width: innerWidth, overflow: document.documentElement.scrollWidth > innerWidth + 1,
      clipped: nodes.filter(node => node.clientWidth && (node.scrollWidth > node.clientWidth + 2 || node.scrollHeight > node.clientHeight + 2)).map(node => node.textContent?.slice(0, 100)),
      codeSizes: [...el.querySelectorAll('.code code')].filter(visible).map(node => getComputedStyle(node).fontSize).slice(0, 10),
      numberSizes: [...el.querySelectorAll('.line-number')].filter(visible).map(node => getComputedStyle(node).fontSize).slice(0, 10),
      controlSizes: [...el.querySelectorAll('button')].filter(visible).map(node => getComputedStyle(node).fontSize),
      inputSizes: [...el.querySelectorAll('input')].filter(visible).map(node => getComputedStyle(node).fontSize),
      overlap: controls.some((a, i) => controls.slice(i + 1).some(b => Math.min(a.right, b.right) - Math.max(a.left, b.left) > 1 && Math.min(a.bottom, b.bottom) - Math.max(a.top, b.top) > 1)),
    };
  });
  assert.equal(layout.overflow, false, name); assert.deepEqual(layout.clipped, [], name); assert.equal(layout.overlap, false, name);
  assert(layout.codeSizes.every(size => size === `${14 * scale}px`)); assert(layout.numberSizes.every(size => size === `${12 * scale}px`));
  assert(layout.controlSizes.every(size => size === `${14 * scale}px`));
  assert(layout.inputSizes.every(size => size === `${16 * scale}px`));
  evidence.push({ name, ...layout });
  await page.screenshot({ path: resolve(output, name + '.png'), fullPage: true });
};
const cdp = await context.newCDPSession(page);
const { windowId } = await cdp.send('Browser.getWindowForTarget');
const checkDiffIcons = async () => {
  await openFiles();
  await page.evaluate(() => document.fonts.ready);
  await cdp.send('DOM.enable'); await cdp.send('CSS.enable');
  const { root } = await cdp.send('DOM.getDocument');
  const icons = [];
  for (const selector of ['.file-title .file-kind-icon', '.file-meta .change-icon', '.tree-file .file-kind-icon', '.tree-file .change-icon', ...(!live ? ['.folder-icon'] : [])]) {
    const { nodeId } = await cdp.send('DOM.querySelector', { nodeId: root.nodeId, selector: '#task-diff-panel ' + selector + ' .material-symbols-rounded' });
    assert(nodeId, selector);
    const { fonts } = await cdp.send('CSS.getPlatformFontsForNode', { nodeId });
    assert(fonts.some(font => font.isCustomFont && /Material Symbols Rounded/.test(font.familyName) && font.glyphCount === 1), JSON.stringify({ selector, fonts }));
    icons.push({ selector, fonts });
  }
  evidence.push({ name: 'diff-type-status-folder-icons', icons });
};
const narrow = async () => {
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 500, height: 900 } });
  await page.waitForFunction(() => innerWidth <= 650);
};

try {
  let url = process.argv[2];
  if (live) {
    const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
    const projects = await (await page.request.get(base + '/api/projects')).json();
    for (const project of projects) {
      const tasks = await (await page.request.get(`${base}/api/projects/${project.id}/tasks`)).json();
      for (const task of tasks.filter(task => !task.isArchived)) {
        const response = await page.request.get(`${base}/api/projects/${project.id}/tasks/${task.id}/git/diff`);
        if (response.ok() && (await response.json()).state === 'Ready') { url = `${base}/projects/${project.id}/tasks/${task.id}?panel=diff`; break; }
      }
      if (url !== '--live') break;
    }
    assert(url !== '--live', 'A readable task Diff is required for the installed check');
  }
  assert(url?.startsWith('http'));
  const api = new URL('/api' + new URL(url).pathname + '/git/diff', url).href;
  const response = await page.request.get(api); assert(response.ok());
  const snapshot = await response.json(); assert.equal(snapshot.state, 'Ready', JSON.stringify(snapshot));
  const isVersion = version => version && /^v1:[0-9A-F]{64}$/.test(version.id) && ['ContentFingerprint', 'MetadataOnly'].includes(version.kind);
  assert(isVersion(snapshot.version), 'Ready Diff includes explicit version evidence');
  assert(snapshot.files.every(file => isVersion(file.version)), 'Each displayed file includes version evidence');
  assert.equal(new Set(snapshot.files.map(file => file.path)).size, snapshot.files.length, 'One net file per path, without tracked/untracked duplication');
  assert.equal(snapshot.version.kind, snapshot.files.some(file => file.version.kind === 'MetadataOnly') ? 'MetadataOnly' : 'ContentFingerprint');
  evidence.push({ name: 'server-diff-version', version: snapshot.version, files: snapshot.files.map(file => ({ path: file.path, version: file.version })) });
  if (live) {
    const status = await (await page.request.get(api.replace(/\/diff$/, ''))).json();
    const { stdout } = await promisify(execFile)('git.exe', ['-C', status.worktreePath, 'rev-parse', '--verify', 'refs/remotes/' + snapshot.baseRef], { windowsHide: true });
    assert.equal(snapshot.baseCommit, stdout.trim(), 'Actual remote-tracking base, not HEAD or merge-base');
  }
  let diffRequests = 0;
  page.on('request', request => { if (request.url() === api) diffRequests++; });
  await page.goto(url);
  if (!live) {
    await page.getByRole('tab', { name: 'Сейчас', exact: true }).waitFor();
    assert.equal(diffRequests, 0, 'Diff is lazy: normal task opening does not read code or fetch origin');
    await tab.click();
  }
  await panel.getByRole('navigation', { name: 'Файлы Diff' }).waitFor();
  assert.equal(await tab.getAttribute('aria-selected'), 'true');
  assert.equal(await page.getByRole('tab').count(), 7);
  assert.equal(await page.getByRole('tabpanel').count(), 1);
  assert.equal(await panel.locator('.base code').innerText(), snapshot.baseRef);
  await countIs(panel.locator('article'), Math.min(5, snapshot.files.length), 'Initial continuous batch');
  await panel.locator('.diff-toolbar').scrollIntoViewIfNeeded();
  await check(live ? 'deployed-overview' : 'continuous-feed-overview');
  if (snapshot.files.length > 5) {
    await panel.getByRole('button', { name: 'Следующие файлы', exact: true }).click();
    await countIs(panel.locator('article'), Math.min(10, snapshot.files.length), 'Append next batch');
  }
  if (!live) {
    await openFiles();
    const folder = files.locator('.tree-folder[data-folder-path="docs/changes/длинная-папка"]');
    assert.equal(await folder.count(), 1, 'Shared path is grouped once');
    assert.equal(await folder.locator(':scope > summary .folder-name').innerText(), 'docs / changes / длинная-папка');
    await folder.locator(':scope > summary').click();
    assert.equal(await folder.evaluate(el => el.open), false);
    assert.equal(await folder.locator('button').first().isVisible(), false);
    await select('docs/changes/длинная-папка/proposal.md');
    assert.equal(await folder.evaluate(el => el.open), true, 'Navigation reopens ancestors');
    const nestedCard = article('docs/changes/длинная-папка/proposal.md');
    await nestedCard.getByRole('button', { name: /^Свернуть Diff файла/ }).click();
    await nestedCard.locator('.file-body').waitFor({ state: 'hidden' });
    assert.equal(await nestedCard.locator('.file-body').isVisible(), false);
    await nestedCard.getByRole('button', { name: /^Развернуть Diff файла/ }).click();
    await nestedCard.locator('.file-body').waitFor({ state: 'visible' });
    assert.equal(await nestedCard.locator('.file-body').isVisible(), true);
    await panel.getByRole('button', { name: 'Предыдущие файлы', exact: true }).click();
    await openFiles(); await filter.fill('длинная-папка');
    await countIs(panel.locator('article'), 3);
    await countIs(files.locator('button[data-file-path]'), 3);
    await nestedCard.getByRole('button', { name: /^Свернуть Diff файла/ }).click();
    await nestedCard.locator('.file-body').waitFor({ state: 'hidden' });
    await folder.locator(':scope > summary').click();
    await page.getByRole('tab', { name: 'Задача', exact: true }).click(); await tab.click();
    await panel.getByRole('button', { name: 'Сбросить', exact: true }).waitFor();
    assert.equal(await filter.inputValue(), 'длинная-папка', 'Filter survives tab changes');
    assert.equal(await nestedCard.locator('.file-body').isVisible(), false, 'Card folding survives tab changes');
    assert.equal(await folder.evaluate(el => el.open), false, 'Folder folding survives tab changes');
    await nestedCard.getByRole('button', { name: /^Развернуть Diff файла/ }).click();
    await filter.fill('несуществующий-файл-679');
    await panel.getByText('По этому фильтру файлы не найдены.', { exact: true }).waitFor();
    await panel.getByRole('button', { name: 'Показать все файлы', exact: true }).click();
    await page.waitForFunction(() => document.querySelector('#task-diff-file-filter')?.value === '');
    assert.equal(await filter.inputValue(), '');
    await select('docs/changes/длинная-папка/proposal.md');
    await panel.locator('.diff-toolbar').scrollIntoViewIfNeeded();
    await check('tree-and-continuous-feed');
  }
  const text = live ? snapshot.files.find(file => file.kind === 'Text' && file.patch?.includes('@@'))?.path : 'shared.txt';
  assert(text, 'A text patch is required for code/line runtime verification');
  await select(text);
  await article(text).getByRole('table', { name: 'Строки изменений' }).waitFor();
  if (live) {
    const fileCount = await files.locator('button[data-file-path]').count();
    await files.getByRole('button', { name: 'Список', exact: true }).click();
    await files.locator('.tree-folder').first().waitFor({ state: 'detached' });
    assert.equal(await files.locator('button[data-file-path]').count(), fileCount);
    assert.equal(await files.locator('button[data-file-path][aria-pressed="true"]').getAttribute('data-file-path'), text);
    await files.getByRole('button', { name: 'Дерево', exact: true }).click();
    await page.waitForFunction(() => document.querySelector('#task-diff-panel .file-views button')?.getAttribute('aria-pressed') === 'true');
    assert.equal(await files.locator('button[data-file-path]').count(), fileCount);
    assert.match(await panel.locator('.stat-added').innerText(), /^\+\d+$/);
    evidence.push({ name: 'installed-reference-tree-list-preserves-files-and-selection', fileCount });
    const separator = panel.getByRole('separator'); await separator.waitFor();
    const width = await panel.locator('.tree-pane').evaluate(el => el.getBoundingClientRect().width);
    await separator.focus(); await separator.press('ArrowRight');
    await page.waitForFunction(before => document.querySelector('#task-diff-panel .tree-pane').getBoundingClientRect().width > before + 10, width);
    const resized = await panel.locator('.tree-pane').evaluate(el => el.getBoundingClientRect().width);
    assert.equal(await panel.getByRole('button', { name: 'Сбросить ширины', exact: true }).count(), 0);
    await page.waitForFunction(() => Number(localStorage.getItem('todograph:diff-layout:v1')) > 0);
    const height = await panel.locator('.workspace').evaluate(el => ({ frame: el.clientHeight, available: el.closest('.page-host').clientHeight,
      treeOverflow: getComputedStyle(el.querySelector('.tree-pane')).overflowY, codeOverflow: getComputedStyle(el.querySelector('.diff-feed')).overflowY }));
    assert(height.frame <= height.available && height.frame >= height.available - 30);
    assert.equal(height.treeOverflow, 'auto'); assert.equal(height.codeOverflow, 'auto');
    evidence.push({ name: 'installed-keyboard-resize-saved-without-reset-control-and-independent-pane-overflow', width, resized, height });
    const known = snapshot.files.find(file => file.kind === 'Text' && file.patch?.includes('@@') && /\.(ts|tsx|js|cs|xml|html|resx|json|scss|css|yaml|yml|md|ps1|sql)$/i.test(file.path));
    if (known) {
      await select(known.path);
      await article(known.path).locator('.syntax-language').waitFor();
      const count = await article(known.path).locator('.code span').count(); assert(count > 0);
      evidence.push({ name: 'installed-syntax-token-spans', path: known.path, tokenSpans: count, language: await article(known.path).locator('.syntax-language').innerText() });
      await select(text);
    } else evidence.push({ name: 'installed-syntax-unverified-no-known-language-in-live-diff' });
  }
  assert(await article(text).locator('[data-old-line]').count() > 0 || await article(text).locator('[data-new-line]').count() > 0);
  await checkDiffIcons();
  await check(live ? 'deployed-code-wide' : 'real-code-wide');
  if (!live) {
    assert.match(await article(text).innerText(), /common/);
    assert.match(await panel.locator('.freshness-pill').getAttribute('title'), /актуальность не проверена/);
    await refreshButton.click(); await panel.locator('.freshness-pill:not(.unverified)').waitFor();
    assert.match(await article(text).innerText(), /remote change/);
    await select('task.txt'); assert.match(await article('task.txt').locator('.diff-added').innerText(), /final worktree/);
    assert(!(await article('task.txt').innerText()).includes('staged input'));
    await select('новый & файл.txt');
    assert((await article('новый & файл.txt').locator('.code').allTextContents()).some(line => line.includes('<img src=x onerror=')));
    assert.equal(await panel.locator('article img').count(), 0); assert.equal(await page.evaluate(() => globalThis.__diffXss), undefined);
    await check('escaped-code');
    await select('переименованный & файл.txt'); assert.match(await article('переименованный & файл.txt').innerText(), /rename\.txt/);
    assert.equal(await article('переименованный & файл.txt').locator('table').count(), 0);
    await select('deleted.txt'); assert(await article('deleted.txt').locator('.diff-deleted [data-old-line]').count() > 0); assert.equal(await article('deleted.txt').locator('.diff-added').count(), 0);
    const recreatedPath = '-восстановленный & файл.txt';
    const recreatedFile = snapshot.files.find(file => file.path === recreatedPath);
    assert.equal(recreatedFile?.status, 'Modified'); assert.equal(recreatedFile?.source, 'Untracked');
    await select(recreatedPath);
    assert.equal(await article(recreatedPath).count(), 1);
    assert.match(await article(recreatedPath).innerText(), /Не в индексе/);
    assert.match(await article(recreatedPath).locator('.diff-deleted').innerText(), /original restored-path content/);
    assert.match(await article(recreatedPath).locator('.diff-added').innerText(), /restored final content/);
    await check('recreated-file-net-diff');
    for (const [path, message] of [['binary.bin', /Бинарный/], ['большой.txt', /лимит/], ['legacy.txt', /UTF-8|Бинарный/], ['пустой.txt', /пустой файл/]]) {
      await select(path); assert.match(await article(path).locator('.file-message').innerText(), message);
    }
    await select('no-newline.txt'); assert.match(await article('no-newline.txt').locator('.diff-note').innerText(), /No newline/);
    await select('много-строк.txt'); const many = article('много-строк.txt');
    assert.equal(await many.locator('tbody tr').count(), 80);
    for (const count of [480, 880, 951]) {
      await many.getByRole('button', { name: 'Показать ещё 400 строк', exact: true }).click();
      await countIs(many.locator('tbody tr'), count);
    }
    assert.match(await many.locator('.code').last().innerText(), /строка 950/);
    await readButton.click(); await readButton.waitFor({ state: 'visible' });
    await page.waitForFunction(() => document.querySelector('#task-diff-panel section')?.getAttribute('aria-busy') === 'false');
    assert.equal(await many.locator('tbody tr').count(), 951, 'Expanded rows survive reread');
    await select('очень-длинное-русское-имя-файла-проверки.txt');
    const reread = page.waitForResponse(r => r.url() === api && r.request().method() === 'GET');
    await page.getByRole('region', { name: 'Git задачи', exact: true }).getByRole('button', { name: 'Обновить origin базы', exact: true }).click();
    assert((await reread).ok(), 'Origin refresh in Git overview invalidates the Diff snapshot without another fetch');
  }
  const selectedPath = await files.locator('button[data-file-path][aria-pressed="true"]').getAttribute('data-file-path');
  const headings = await panel.locator('h3').allTextContents();
  await page.getByRole('tab', { name: 'Задача', exact: true }).click(); await tab.click();
  assert.deepEqual(await panel.locator('h3').allTextContents(), headings, 'Continuous feed survives tab changes');
  assert.equal(await files.locator('button[data-file-path][aria-pressed="true"]').getAttribute('data-file-path'), selectedPath);
  await narrow();
  await openFiles(); await files.scrollIntoViewIfNeeded();
  await check(live ? 'deployed-tree-narrow' : 'tree-narrow');
  await select(selectedPath);
  await page.waitForFunction(() => !document.querySelector('#task-diff-panel .file-list')?.open);
  await article(selectedPath).scrollIntoViewIfNeeded();
  await check(live ? 'deployed-code-narrow' : 'long-code-narrow');
  await page.evaluate(() => document.documentElement.style.fontSize = '125%');
  await check(live ? 'deployed-enlarged-font' : 'long-code-enlarged-font', 1.25);
  await page.evaluate(() => document.documentElement.style.fontSize = '');
  if (live) {
    const notes = panel.getByRole('region', { name: 'Файловые комментарии', exact: true });
    const history = notes.locator('.comment-history');
    await showComments();
    await panel.locator('.workspace').waitFor({ state: 'hidden' });
    assert.equal(await panel.locator('.workspace').isVisible(), false);
    if (!await history.evaluate(node => node.open)) await history.locator(':scope > summary').click();
    await notes.locator('.history-count').filter({ hasText: 'Загружено:' }).waitFor();
    await select(text);
    await article(text).getByRole('button', { name: 'Прокомментировать файл ' + text, exact: true }).click();
    const field = panel.getByRole('textbox', { name: 'Текст комментария', exact: true });
    await field.fill('Проверка установленной формы без сохранения и без передачи агенту.');
    assert.equal(await field.evaluate(node => getComputedStyle(node).fontSize), '16px');
    assert.equal(await panel.getByRole('button', { name: 'Сохранить комментарий', exact: true }).isEnabled(), true);
    assert.equal(await field.evaluate(node => node.closest('article')?.dataset.filePath), text);
    assert(await field.evaluate(node => !!(node.closest('article').querySelector('.file-body').compareDocumentPosition(node) & Node.DOCUMENT_POSITION_FOLLOWING)));
    await check('deployed-comment-form-read-only');
    await panel.getByRole('button', { name: 'Отменить черновик', exact: true }).click();
    await field.waitFor({ state: 'detached' });
    evidence.push({ name: 'installed-file-comment-ui-no-post', openedDraftOnly: true, cancelledWithoutSending: true });
    const lineButton = article(text).locator('.line-comment:not([disabled])').first();
    await lineButton.focus(); await lineButton.press('Enter');
    const inlineForm = panel.getByRole('form', { name: 'Комментарий к строке', exact: true }); await inlineForm.waitFor();
    assert.equal(await inlineForm.evaluate(node => node.closest('article')?.dataset.filePath), text);
    assert.equal(await panel.locator('#task-file-comment-text').count(), 1);
    await field.fill('Read-only проверка установленной построчной формы без сохранения.');
    await field.scrollIntoViewIfNeeded();
    assert.equal(await field.evaluate(node => getComputedStyle(node).fontSize), '16px');
    const inlineLabel = await inlineForm.locator('.line-label').innerText();
    await check('deployed-inline-form-read-only');
    await inlineForm.getByRole('button', { name: 'Отменить черновик', exact: true }).click(); await inlineForm.waitFor({ state: 'detached' });
    evidence.push({ name: 'installed-inline-comment-below-file-no-post', inlineLabel, cancelledWithoutSending: true });
  }
  if (!live) {
    await page.route('**/git/diff/refresh', route => route.fulfill({ status: 503, contentType: 'application/json', body: JSON.stringify({ error: 'Проверочная недоступность origin' }) }));
    await refreshButton.click(); await panel.getByRole('alert').waitFor();
    assert.equal(await article(selectedPath).count(), 1);
    assert((await panel.innerText()).includes('предыдущий снимок')); await check('origin-error-keeps-snapshot');
    await page.route('**/git/diff', route => route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify({ ...snapshot, files: [], warning: null }) }));
    await readButton.click(); await panel.getByText('Изменений относительно origin базы нет.', { exact: true }).waitFor();
    await check('empty-diff');
  }
  const localFont = await checkLocalFontBrowser(page);
  assert.deepEqual(errors, []); assert.deepEqual(external, []);
  assert.deepEqual(writes.map(path => path.slice(path.lastIndexOf('/git/'))), live ? [] : ['/git/diff/refresh', '/git/fetch', '/git/diff/refresh']);
  await writeFile(resolve(output, 'diff-browser-result.json'), JSON.stringify({ live, evidence, writes, errors, external, localFont, baseRef: snapshot.baseRef, baseCommit: snapshot.baseCommit, diffRequests }, null, 2));
  console.log(`PASS ${live ? 'installed read-only' : 'real Git/HTTP'} Diff UI: ${evidence.length} layout/state checks; ${output}`);
} catch (error) {
  await page.screenshot({ path: resolve(output, 'diff-failure.png'), fullPage: true }).catch(() => {});
  console.error(await panel.innerText().catch(() => 'Diff panel unavailable')); throw error;
} finally { await browser.close(); }
