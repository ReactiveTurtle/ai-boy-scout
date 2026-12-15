import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { execFileSync } from 'node:child_process';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { checkPluginIcons, checkTreeRows } from './visual-checks.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207', output = resolve(process.env.TODOGRAPH_COMPACT_TREE_OUTPUT ?? 'artifacts/plugin-workflow/itr021-installed'); await mkdir(output, { recursive: true });
async function get(path) { const response = await fetch(base + path); assert(response.ok, `${path}: ${response.status}`); return response.json(); }
let selected; const inspected = [];
for (const project of await get('/api/projects')) {
  const inventory = await get(`/api/projects/${project.id}/git/worktrees?details=true`);
  inspected.push(...inventory.worktrees.filter(tree => /34760/.test(tree.path + ' ' + (tree.branch ?? ''))).map(tree => ({ projectId: project.id, path: tree.path, branch: tree.branch, exists: tree.exists, state: tree.summary?.state, dirty: tree.summary?.isDirty })));
  const candidates = inventory.worktrees.filter(tree => tree.exists && !tree.prunable && (!process.env.TODOGRAPH_TREE_DIRECTORY || tree.path.toLowerCase() === process.env.TODOGRAPH_TREE_DIRECTORY.toLowerCase()));
  candidates.sort((a, b) => Number(/TRAVELLINE-34760.*display-weekly-prices-on-edit/.test(b.branch ?? '')) - Number(/TRAVELLINE-34760.*display-weekly-prices-on-edit/.test(a.branch ?? '')));
  for (const tree of candidates.filter(tree => process.env.TODOGRAPH_TREE_DIRECTORY || tree.summary?.isDirty === true)) {
    const state = await get(`/api/plugins/git-changes/projects/${project.id}/state?${new URLSearchParams({ directory: tree.path })}`);
    const parent = await get(`/api/plugins/git-changes/projects/${project.id}/parent?${new URLSearchParams({ directory: tree.path })}`);
    const files = [...state.staged.files.map(file => ({ ...file, comparison: 'Staged' })), ...state.unstaged.files.map(file => ({ ...file, comparison: 'Unstaged' })), ...(parent.state === 'Ready' ? parent.files.map(file => ({ ...file, comparison: 'Parent' })) : [])];
    const diagnostic = inspected.find(item => item.path === tree.path); if (diagnostic) Object.assign(diagnostic, { staged: { state: state.staged.state, files: state.staged.files.length }, unstaged: { state: state.unstaged.state, files: state.unstaged.files.length } });
    if (files.some(file => file.path.split('/').length >= 6)) { selected = { project, tree, state, files }; break; }
  }
  if (selected) break;
}
if (!selected) await writeFile(join(output, 'selection-diagnostics.json'), JSON.stringify({ requestedDirectory: process.env.TODOGRAPH_TREE_DIRECTORY, inspected }, null, 2));
assert(selected, 'No readable changed worktree with deep paths for the installed tree scenario: ' + JSON.stringify(inspected));
const { project, tree, files } = selected;
function git(...args) { return execFileSync('git', ['--no-pager', '--no-optional-locks', '-c', 'core.longpaths=true', ...args], { cwd: tree.path, encoding: 'utf8', windowsHide: true }).trim(); }
const gitDirectory = git('rev-parse', '--absolute-git-dir');
async function fingerprint() { let index = 'absent'; try { index = createHash('sha256').update(await readFile(join(gitDirectory, 'index'))).digest('hex'); } catch (error) { if (error.code !== 'ENOENT') throw error; } return { index, head: git('rev-parse', 'HEAD'), refs: git('for-each-ref', '--format=%(refname)%00%(objectname)%00%(upstream)'), config: git('config', '--local', '--list'), worktrees: git('worktree', 'list', '--porcelain') }; }
const before = await fingerprint(), errors = [], writes = [], dialogs = [], checks = [];
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
let page;
try {
  const context = await browser.newContext({ viewport: null }); page = await context.newPage(); page.setDefaultTimeout(90000);
  page.on('pageerror', error => errors.push(error.message)); page.on('dialog', async dialog => { dialogs.push(dialog.message()); await dialog.dismiss(); });
  await context.route('**/*', route => {
    const request = route.request(), url = new URL(request.url());
    if (!['127.0.0.1', 'localhost', '[::1]'].includes(url.hostname)) return route.abort();
    if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) { writes.push(url.pathname); return route.abort(); }
    return route.continue();
  });
  await page.goto(`${base}/projects/${project.id}/worktree?${new URLSearchParams({ directory: tree.path })}`);
  const widget = page.locator('tg-git-changes');
  await page.waitForFunction(() => document.querySelector('tg-git-changes')?.state && !document.querySelector('tg-git-changes')?.loading && document.querySelector('tg-git-changes')?.parentState && !document.querySelector('tg-git-changes')?.parentLoading);
  assert.equal(await widget.getByRole('article', { name: /^(Staged|Unstaged|Parent): / }).count(), files.length, 'Every changed file must have a tree row');
  const iconEvidence = await checkPluginIcons(page);
  assert(await widget.locator('.folder-name').evaluateAll(nodes => nodes.some(node => node.textContent.includes('/'))), 'Non-branching folder chains must compact in the installed UI');
  for (const file of files) {
    const row = widget.getByRole('article', { name: `${file.comparison}: ${file.path}`, exact: true });
    // innerText inserts separators between flex children even when both are on the same line.
    // Assert exact original data here; checkTreeRows independently verifies actual geometry.
    assert.equal(await row.locator('.file-name').textContent(), file.path.split('/').at(-1));
    await row.getByRole('button', { name: `Открыть ${file.comparison}: ${file.path}`, exact: true }).click();
    await page.waitForFunction(expected => document.querySelector('tg-git-changes')?.shadowRoot.querySelector('.file-viewer')?.getAttribute('aria-label') === expected, `Просмотр ${file.comparison}: ${file.path}`);
    const visibility = await row.locator('.file-name').evaluate(node => { const rect = node.getBoundingClientRect(), scroll = node.closest('.file-scroll').getBoundingClientRect(); return { width: rect.width, intersection: Math.min(rect.right, scroll.right) - Math.max(rect.left, scroll.left), whiteSpace: getComputedStyle(node).whiteSpace }; });
    assert(visibility.width >= 112 && visibility.intersection >= 60 && visibility.whiteSpace === 'nowrap', `Filename must be visible in a single row when selected: ${file.path}`);
    assert.equal(await widget.locator('.file-header h3').innerText(), file.path.split('/').at(-1), 'Selected filename is fully visible in viewer heading');
  }
  async function geometry(name) {
    await widget.locator('.file-navigation').evaluate(node => node.scrollIntoView({ block: 'start' }));
    const state = await checkTreeRows(widget);
    assert.equal(state.rows.length, files.length);
    checks.push({ name, ...state }); await page.screenshot({ path: join(output, name + '.png'), fullPage: true });
  }
  await widget.getByRole('button', { name: `Открыть ${files[0].comparison}: ${files[0].path}`, exact: true }).click();
  await geometry('wide-tree-files');
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } }); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } });
  await page.waitForFunction(() => innerWidth <= 650); await geometry('narrow-tree-files');
  assert.deepEqual(writes, []); assert.deepEqual(dialogs, []); assert.deepEqual(errors, []); assert.deepEqual(await fingerprint(), before);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, projectId: project.id, directory: tree.path, files: files.map(file => ({ comparison: file.comparison, path: file.path })), iconEvidence, checks, writes, dialogs, errors, nativeGitUnchanged: true }, null, 2));
  console.log(`PASS installed single-line tree: ${files.length} real changed filenames visible/selectable with extension, Google glyphs in both plugins, compact folders, wide/narrow, zero API writes/dialogs, native Git unchanged. ${output}`);
} catch (error) { await page?.screenshot({ path: join(output, 'failure.png'), fullPage: true }).catch(() => {}); throw error; }
finally { await browser.close(); }
