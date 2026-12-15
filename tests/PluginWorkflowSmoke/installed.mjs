import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { execFileSync } from 'node:child_process';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { checkPluginIcons, checkTreeRows, checkCompactViewer, checkLineComposer } from './visual-checks.mjs';
import { checkNormalWorkspace } from './normal-workspace.mjs';
import { selectRangeByShift, selectRangeByDrag } from './line-ranges.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
const candidatePath = process.env.TODOGRAPH_PLUGIN_UI_CANDIDATE ? resolve(process.env.TODOGRAPH_PLUGIN_UI_CANDIDATE) : null;
const candidate = candidatePath ? await readFile(candidatePath) : null; let candidateLoads = 0;
const output = resolve(process.env.TODOGRAPH_PLUGIN_INSTALLED_OUTPUT ?? 'artifacts/plugin-workflow/installed'); await mkdir(output, { recursive: true });
async function get(path) { const response = await fetch(base + path); assert(response.ok, `${path}: ${response.status}`); return response.json(); }
const catalog = await get('/api/plugins');
const installedIds = catalog.plugins.map(plugin => plugin.id).sort();
const requiredIds = candidate ? ['git-changes', 'git-commit', 'git-worktrees'] : ['git-changes', 'git-commit', 'git-worktrees', 'gitlab-comments'];
assert(requiredIds.every(id => installedIds.includes(id)), 'All required independent packages must be loaded; unrelated additional packages are allowed');
assert.equal(new Set(installedIds).size, installedIds.length, 'Installed package IDs must be unique');
assert.deepEqual(catalog.errors, []);
const projects = await get('/api/projects'); let selected;
for (const project of projects) {
  try {
    const inventory = await get(`/api/projects/${project.id}/git/worktrees?details=true`);
    const tree = inventory.worktrees.find(tree => !tree.isMainWorktree && tree.exists && !tree.prunable && tree.summary?.state === 'Ready' && (process.env.TODOGRAPH_TREE_DIRECTORY ? tree.path.toLowerCase() === process.env.TODOGRAPH_TREE_DIRECTORY.toLowerCase() : tree.summary?.isDirty === false));
    if (tree) { selected = { project, tree }; break; }
  } catch { /* A separate unavailable project is not evidence about another native repository. */ }
}
assert(selected, 'No available registered worktree for read-only plugin smoke (default: clean; optional TODOGRAPH_TREE_DIRECTORY: exact address)');
const { project, tree } = selected;
function git(...args) { return execFileSync('git', ['--no-pager', '--no-optional-locks', '-c', 'core.longpaths=true', ...args], { cwd: tree.path, encoding: 'utf8', windowsHide: true }).trim(); }
const gitDirectory = git('rev-parse', '--absolute-git-dir');
async function fingerprint() {
  let index = 'absent'; try { index = createHash('sha256').update(await readFile(join(gitDirectory, 'index'))).digest('hex'); } catch (error) { if (error.code !== 'ENOENT') throw error; }
  return { index, head: git('rev-parse', 'HEAD'), refs: git('for-each-ref', '--format=%(refname)%00%(objectname)%00%(upstream)'), config: git('config', '--local', '--list'), worktrees: git('worktree', 'list', '--porcelain') };
}
const before = await fingerprint();
const changesApi = `/api/plugins/git-changes/projects/${project.id}/state?${new URLSearchParams({ directory: tree.path })}`;
const observed = await get(changesApi); assert.equal(observed.head, before.head); assert.equal(observed.staged.state, 'Ready'); assert.equal(observed.unstaged.state, 'Ready');
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
try {
  const context = await browser.newContext({ viewport: null }); const page = await context.newPage(); const errors = [], writes = [], checks = [], dialogs = [];
  page.on('dialog', async dialog => { dialogs.push({ type: dialog.type(), message: dialog.message() }); await dialog.dismiss(); });
  page.setDefaultTimeout(90000); page.on('pageerror', error => errors.push(error.message));
  await context.route('**/*', route => {
    const request = route.request(), url = new URL(request.url());
    if (!['127.0.0.1', 'localhost', '[::1]'].includes(url.hostname)) return route.abort();
    const lineSourceRead = request.method() === 'POST' && url.pathname === `/api/plugins/git-changes/projects/${project.id}/line-sources` && request.postDataJSON()?.directory === tree.path;
    if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method()) && !lineSourceRead) { writes.push(url.pathname); return route.abort(); }
    if (candidate && request.method() === 'GET' && url.pathname === '/api/plugins/git-changes/assets/ui/main.js') {
      candidateLoads++; return route.fulfill({ status: 200, contentType: 'text/javascript; charset=utf-8', body: candidate });
    }
    return route.continue();
  });
  await page.goto(`${base}/projects/${project.id}`);
  await page.locator('tg-worktree-create').getByRole('button', { name: 'Создать worktree', exact: true }).waitFor();
  await page.locator('.worktree-card').first().waitFor();
  assert(await page.locator('.status-badge').evaluateAll(nodes => nodes.every(node => !!node.closest('.worktree-heading'))));
  await page.screenshot({ path: join(output, 'catalog-branch-statuses.png'), fullPage: true });
  const card = page.locator('.worktree-card').filter({ has: page.getByRole('link', { name: `Открыть worktree ${tree.branch ?? 'Detached HEAD'} ${tree.path}`, exact: true }) });
  await card.locator('.open-worktree').click();
  await page.waitForURL(url => url.pathname === `/projects/${project.id}/worktree` && url.searchParams.get('directory') === tree.path);
  await page.locator('tg-git-changes').waitFor();
  await writeFile(join(output, 'navigation-result.json'), JSON.stringify({ phase: 'primary-open', passed: dialogs.length === 0 && writes.length === 0, dialogs, writes, nativeGitUnchanged: JSON.stringify(await fingerprint()) === JSON.stringify(before) }, null, 2));
  assert.deepEqual(dialogs, [], 'Opening a worktree must not invoke removal confirmation during plugin teardown');
  assert.deepEqual(writes, [], 'Opening a worktree must not issue an API mutation');
  await page.getByRole('link', { name: 'Worktree репозитория', exact: true }).click();
  await card.locator('.row-menu-trigger').click();
  await card.locator('.row-menu').getByRole('link', { name: 'Открыть worktree', exact: true }).click();
  await page.locator('tg-git-changes').waitFor();
  assert.deepEqual(dialogs, [], 'Opening from the row menu must not invoke removal confirmation');
  assert.deepEqual(writes, [], 'Opening from the row menu must not send a mutation');
  assert.deepEqual(await fingerprint(), before, 'Open links must preserve worktrees, HEAD, index, refs and config');
  await writeFile(join(output, 'navigation-result.json'), JSON.stringify({ passed: true, primaryOpen: true, rowMenuOpen: true, dialogs, writes, nativeGitUnchanged: true }, null, 2));
  await page.waitForFunction(() => document.querySelector('tg-git-changes')?.state && !document.querySelector('tg-git-changes')?.loading && !document.querySelector('tg-git-commit')?.loading && document.querySelector('tg-git-commit')?.state, null, { timeout: 120000 });
  await page.locator('tg-git-changes').getByRole('region', { name: 'Staged · В индексе', exact: true }).waitFor();
  await page.locator('tg-git-changes').getByRole('region', { name: 'Unstaged · В рабочем дереве', exact: true }).waitFor();
  assert.equal(await page.getByRole('button', { name: 'Unstaged · В рабочем дереве', exact: true }).count(), 0);
  const changeWidget = page.locator('tg-git-changes');
  await changeWidget.getByRole('button', { name: 'Дерево', exact: true }).waitFor();
  await changeWidget.getByRole('button', { name: 'Список', exact: true }).click();
  assert.equal(await changeWidget.getByRole('button', { name: 'Список', exact: true }).getAttribute('aria-pressed'), 'true');
  await changeWidget.getByRole('button', { name: 'Дерево', exact: true }).click();
  const parentGroup = changeWidget.getByRole('region', { name: 'Относительно родителя', exact: true });
  assert.equal(await parentGroup.getByRole('combobox').count(), 0, 'History-detected parent must not have a branch selector');
  await page.waitForFunction(() => !!document.querySelector('tg-git-changes')?.parentState && !document.querySelector('tg-git-changes')?.parentLoading);
  const parent = await changeWidget.evaluate(node => node.parentState);
  assert.equal(parent.state, 'Ready', parent.message ?? 'Parent comparison unavailable');
  assert.equal(parent.comparison, 'Parent'); assert.match(parent.baseRef, /^refs\/(heads|remotes)\//);
  assert.equal(parent.baseCommit, git('merge-base', '--all', 'HEAD', parent.baseRef));
  assert.equal(parent.parentTip, git('rev-parse', '--verify', parent.baseRef));
  assert(['ReflogCreation', 'ReflogRebase', 'CommitGraph'].includes(parent.parentDetection));
  assert.equal(parent.headCommit, git('rev-parse', 'HEAD'));
  assert.equal(parent.originFetchedAt, null); assert.equal(await parentGroup.getByRole('checkbox').count(), 0);
  if (parent.files.length) {
    await changeWidget.getByRole('button', { name: 'Список', exact: true }).click();
    await changeWidget.getByRole('button', { name: `Открыть Parent: ${parent.files[0].path}`, exact: true }).click();
    await changeWidget.getByRole('button', { name: 'Дерево', exact: true }).click();
    assert.equal(await changeWidget.locator('.file-viewer').getAttribute('aria-label'), `Просмотр Parent: ${parent.files[0].path}`);
  }
  await page.reload();
  await page.waitForFunction(() => document.querySelector('tg-git-changes')?.parentState?.state === 'Ready' && document.querySelector('tg-git-commit')?.state && !document.querySelector('tg-git-changes')?.loading && !document.querySelector('tg-git-commit')?.loading);
  assert.equal(await parentGroup.getByRole('combobox').count(), 0);
  assert.equal(await changeWidget.evaluate(node => node.parentState.baseCommit), parent.baseCommit);
  const iconEvidence = await checkPluginIcons(page);
  async function geometry(name) {
    const check = await page.evaluate(() => {
      const changes = document.querySelector('tg-git-changes'), commit = document.querySelector('tg-git-commit');
      const nav = changes.shadowRoot.querySelector('.file-navigation').getBoundingClientRect(), viewer = changes.shadowRoot.querySelector('.file-viewer').getBoundingClientRect();
      return { overflow: document.documentElement.scrollWidth > innerWidth + 1, stale: !!changes.stale || !!commit.stale,
        wide: innerWidth > 1000, sideBySide: nav.right <= viewer.left + 1 && Math.abs(nav.top - viewer.top) < 2, stacked: nav.bottom <= viewer.top + 2,
        textarea: getComputedStyle(commit.shadowRoot.querySelector('textarea')).fontSize,
        buttons: [...changes.shadowRoot.querySelectorAll('button'), ...commit.shadowRoot.querySelectorAll('button')].filter(node => node.getClientRects().length).map(node => ({ size: getComputedStyle(node).fontSize, clipped: node.scrollWidth > node.clientWidth + 3 })) };
    });
    assert.equal(check.overflow, false); assert.equal(check.stale, false); assert.equal(check.textarea, '16px'); assert(check.buttons.every(button => parseFloat(button.size) >= 14 && !button.clipped));
    assert(check.wide ? check.sideBySide : check.stacked, 'Installed file panels must match responsive master-detail layout');
    checks.push({ name, ...check }); await page.screenshot({ path: join(output, name + '.png'), fullPage: true });
    if (parent.files.length || observed.staged.files.length || observed.unstaged.files.length) await checkTreeRows(changeWidget);
  }
  await geometry('installed-groups-wide');
  const compactHeader = await checkCompactViewer(changeWidget);
  await writeFile(join(output, 'compact-header-result.json'), JSON.stringify(compactHeader, null, 2));
  const commentButton = changeWidget.locator('.file-viewer').getByRole('button', { name: /^Замечание к строке/ }).first();
  let parentComposer = false;
  if (await commentButton.count()) {
    await commentButton.click();
    assert.equal(await changeWidget.locator('.line-composer').count(), 1, 'Composer is attached immediately after the chosen code line');
    assert.equal(await commentButton.locator('.material-symbols-rounded').innerText(), 'add_comment');
    await changeWidget.getByRole('textbox', { name: 'Текст замечания worktree', exact: true }).fill('Локальная проверка черновика: не отправлять');
    const composer = await checkLineComposer(changeWidget);
    await changeWidget.locator('.composer').screenshot({ path: join(output, 'installed-line-composer.png') });
    await changeWidget.locator('.file-viewer').screenshot({ path: join(output, 'installed-selected-line-and-composer.png') });
    await writeFile(join(output, 'line-composer-result.json'), JSON.stringify(composer, null, 2));
    assert.equal(await changeWidget.evaluate(node => node.draft.comparison), 'Parent'); parentComposer = true;
    const normal = await checkNormalWorkspace(page, output, 'installed-normal-workspace');
    await writeFile(join(output, 'normal-workspace-result.json'), JSON.stringify({ ...normal, parentComposer: true, savedToServer: false }, null, 2));
    await page.evaluate(() => document.documentElement.style.fontSize = '125%');
    const scaledNormal = await checkNormalWorkspace(page, output, 'installed-normal-125', 1.25);
    await checkLineComposer(changeWidget, 1.25);
    await checkCompactViewer(changeWidget, 1.25);
    await writeFile(join(output, 'normal-125-result.json'), JSON.stringify(scaledNormal, null, 2));
    await page.evaluate(() => document.documentElement.style.fontSize = '');
    await changeWidget.locator('.composer').getByRole('button', { name: 'Отмена', exact: true }).click();
    assert.equal(await changeWidget.getByRole('textbox', { name: 'Текст замечания worktree', exact: true }).count(), 0);
  }
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } }); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } });
  await page.waitForFunction(() => innerWidth <= 650); await geometry('installed-groups-narrow');
  await checkCompactViewer(changeWidget);
  // Real repository ranges are composed/cancelled only; no test remarks are posted.
  const range = await changeWidget.evaluate(node => {
    for (const side of ['Old', 'New']) {
      const key = side === 'Old' ? 'old' : 'next', rows = node.rows(node.currentFile().file).slice(0, 80).filter(row => row.kind !== 'hunk' && row[key] != null);
      for (let i = 0; i < rows.length - 2; i++) if (rows[i + 1][key] === rows[i][key] + 1 && rows[i + 2][key] === rows[i][key] + 2) return { side, start: rows[i][key], end: rows[i + 2][key] };
    }
    return null;
  });
  assert(range, 'Installed selected file has a contiguous 3-line range');
  await selectRangeByShift(changeWidget, range.side, range.start, range.end);
  await changeWidget.getByRole('textbox', { name: 'Текст замечания worktree', exact: true }).fill('Проверка диапазона: не отправлять');
  await changeWidget.locator('.file-viewer').screenshot({ path: join(output, 'installed-line-range.png') });
  await changeWidget.locator('.composer').getByRole('button', { name: 'Отмена', exact: true }).click();
  const rangeDrag = await selectRangeByDrag(page, changeWidget, range.side, range.end, range.start);
  await writeFile(join(output, 'line-range-result.json'), JSON.stringify(rangeDrag, null, 2));
  await changeWidget.locator('.composer').getByRole('button', { name: 'Отмена', exact: true }).click();
  await commentButton.click();
  await changeWidget.getByRole('textbox', { name: 'Текст замечания worktree', exact: true }).fill('Узкое окно: только несохранённый черновик');
  await checkLineComposer(changeWidget);
  await changeWidget.locator('.composer').screenshot({ path: join(output, 'installed-line-composer-narrow.png') });
  const narrowNormal = await checkNormalWorkspace(page, output, 'installed-normal-narrow');
  await writeFile(join(output, 'normal-narrow-result.json'), JSON.stringify(narrowNormal, null, 2));
  await changeWidget.locator('.composer').getByRole('button', { name: 'Отмена', exact: true }).click();
  const commitWidget = page.locator('tg-git-commit'); await commitWidget.locator('summary[aria-label="Создать коммит"]').click();
  const editor = await commitWidget.locator('.editor').evaluate(node => { const rect = node.getBoundingClientRect(); return { left:rect.left, right:rect.right, top:rect.top, bottom:rect.bottom, width:innerWidth, height:innerHeight }; });
  assert(editor.left >= 0 && editor.top >= 0 && editor.right <= editor.width + 1 && editor.bottom <= editor.height + 1, 'Installed narrow commit editor must stay inside the window');
  await page.screenshot({ path: join(output, 'installed-commit-editor-narrow.png'), fullPage: true });
  await commitWidget.getByRole('button', { name: 'Закрыть', exact: true }).click();
  await page.goto(base + '/plugins'); await page.getByRole('heading', { name: 'Плагины TodoGraph', exact: true }).waitFor();
  assert.equal(await page.locator('.plugin-card').count(), catalog.plugins.length);
  assert.equal(await page.getByRole('switch').count(), catalog.plugins.length);
  assert.equal(await page.getByRole('button', { name: 'Отключить после перезапуска', exact: true }).count(), 1);
  await page.screenshot({ path: join(output, 'installed-plugin-manager.png'), fullPage: true });
  assert.deepEqual(errors, []); assert.deepEqual(writes, []); assert(parentComposer, 'Installed Parent line composer exercised, typed, filename copied and cancelled without POST'); assert.deepEqual(await fingerprint(), before, 'Installed read-only check changed native Git');
  if (candidate) { assert(candidateLoads > 0, 'Candidate bundle must actually load in the test Chrome context'); await writeFile(join(output, 'candidate-result.json'), JSON.stringify({ candidatePath, sha256: createHash('sha256').update(candidate).digest('hex'), loads: candidateLoads, installedAssetsChanged: false, apiWrites: writes }, null, 2)); }
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, projectId: project.id, directory: tree.path, pluginIds: catalog.plugins.map(plugin => plugin.id), parent: { baseRef: parent.baseRef, baseCommit: parent.baseCommit, headCommit: parent.headCommit, parentTip: parent.parentTip, detection: parent.parentDetection, files: parent.files.length, automatic: true, noBranchSelector: true, readOnly: true }, iconEvidence, checks, errors, writes, dialogs, openLinksDoNotPromptRemoval: true, nativeGitUnchanged: true }, null, 2));
  console.log('PASS installed plugins: loaded four DLL/UI packages, statuses beside branches, simultaneous groups/commit editor, wide/narrow, manager, zero API writes, HEAD/index/refs/config preserved. ' + output);
} catch (error) { throw error; } finally { await browser.close(); }
