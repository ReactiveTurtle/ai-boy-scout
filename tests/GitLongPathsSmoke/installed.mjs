import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { mkdir, readFile, stat, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const args = process.argv.slice(2), beforeMode = args.includes('--before');
const [targetFile, outputArg] = args.filter(arg => arg !== '--before');
assert(targetFile && outputArg, 'Pass target JSON and a new output directory [--before].');
const target = JSON.parse(await readFile(resolve(targetFile), 'utf8'));
assert(/^[0-9a-f-]{36}$/i.test(target.projectId) && typeof target.directory === 'string');
const base = 'http://127.0.0.1:5207', output = resolve(outputArg); await mkdir(output, { recursive: false });
const prefix = `/api/plugins/git-changes/projects/${target.projectId}`, query = new URLSearchParams({ directory: target.directory });
async function get(path) { const response = await fetch(base + path); assert(response.ok, path + ' HTTP ' + response.status); return response.json(); }
function git(...args) { return execFileSync('git', ['--no-pager', '--no-optional-locks', '--literal-pathspecs', '-c', 'core.fsmonitor=false', '-c', 'core.longpaths=true', ...args], { cwd: target.directory, encoding: 'utf8', windowsHide: true }); }
const hash = bytes => createHash('sha256').update(bytes).digest('hex');
const gitDirectory = git('rev-parse', '--absolute-git-dir').trim();
async function fingerprint() { return { head: git('rev-parse', 'HEAD'), index: hash(await readFile(join(gitDirectory, 'index'))), config: git('config', '--local', '--list'), refs: git('for-each-ref', '--format=%(refname)%00%(objectname)%00%(upstream)') }; }
const original = await fingerprint(), state = await get(prefix + '/state?' + query), parent = await get(prefix + '/parent?' + query);
assert.equal(parent.state, 'Ready');
const tokens = git('diff', '--name-status', '-z', '--find-renames', '--no-ext-diff', '--no-textconv', '--no-relative', parent.baseCommit, '--').split('\0').filter(Boolean);
const native = [];
for (let i = 0; i < tokens.length;) { const code = tokens[i++], first = tokens[i++]; native.push({ code: code[0], path: /^[RC]/.test(code) ? tokens[i++] : first }); }
const phantom = parent.files.filter(file => file.status === 'Deleted' && !native.some(item => item.path === file.path && item.code === 'D'));
for (const file of phantom) assert((await stat(join(target.directory, file.path))).isFile(), 'Claimed phantom file does not exist.');
await writeFile(join(output, 'preflight.json'), JSON.stringify({ beforeMode, target, native,
  apiFiles: parent.files.map(file => ({ path: file.path, status: file.status })), phantomPaths: phantom.map(file => file.path) }, null, 2));
if (beforeMode) assert(phantom.length > 0, 'Before capture must reproduce actual phantom deletions.');
else assert.deepEqual(parent.files.map(file => file.path).sort(), native.map(file => file.path).sort(), 'Installed Parent inventory must exactly match long-path native Git.');
if (!beforeMode) assert.equal(phantom.length, 0);
const errors = [], writes = [], checks = [];
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/sidebar-concept-browser-82d47/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
let page;
try {
  const context = await browser.newContext({ viewport: null }); page = await context.newPage(); page.setDefaultTimeout(90000);
  page.on('pageerror', error => errors.push(error.message));
  await context.route('**/*', route => {
    const request = route.request(), url = new URL(request.url());
    if (!['127.0.0.1', 'localhost', '[::1]'].includes(url.hostname)) return route.abort();
    if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) { writes.push(url.pathname); return route.abort(); }
    return route.continue();
  });
  await page.goto(`${base}/projects/${target.projectId}/worktree?${query}`);
  await page.getByRole('navigation', { name: 'Разделы рабочей копии', exact: true }).getByRole('button', { name: 'Изменения', exact: true }).click();
  const widget = page.locator('tg-git-changes:visible');
  await page.waitForFunction(() => { const node = document.querySelector('tg-git-changes'); return node?.state && !node.loading && node.parentState?.state === 'Ready' && !node.parentLoading; });
  await widget.getByRole('button', { name: 'Список', exact: true }).click();
  const selected = beforeMode ? phantom[0] : parent.files.find(file => file.status === 'Modified'); assert(selected);
  await widget.getByRole('button', { name: `Открыть Parent: ${selected.path}`, exact: true }).click();
  assert.equal(await widget.locator('.file-status').innerText(), beforeMode ? 'Удалён' : 'Изменён');
  async function capture(name, scale = 1) {
    await page.evaluate(() => document.fonts.ready);
    const facts = await widget.evaluate(node => ({ parentFiles: node.parentState.files.map(file => ({ path: file.path, status: file.status })),
      staged: node.state.staged.files.length, unstaged: node.state.unstaged.files.length,
      width: innerWidth, overflow: document.documentElement.scrollWidth > innerWidth + 2,
      fontSize: parseFloat(getComputedStyle(node.shadowRoot.querySelector('.file-path')).fontSize),
      selectedPath: node.shadowRoot.querySelector('.file-path').textContent,
      status: node.shadowRoot.querySelector('.file-status').textContent }));
    assert.deepEqual(facts.parentFiles, parent.files.map(file => ({ path: file.path, status: file.status })));
    assert.equal(facts.staged, state.staged.files.length); assert.equal(facts.unstaged, state.unstaged.files.length);
    assert.equal(facts.overflow, false); assert(facts.fontSize >= 12 * scale);
    assert(facts.selectedPath.includes(selected.path));
    checks.push({ name, ...facts }); await page.screenshot({ path: join(output, name + '.png') });
  }
  await capture(beforeMode ? 'before-wide' : 'after-wide');
  if (!beforeMode) {
    const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 700, height: 950 } });
    await page.waitForFunction(() => innerWidth < 760); await capture('after-narrow');
    await page.evaluate(() => { document.documentElement.style.fontSize = '125%'; }); await capture('after-narrow-125', 1.25);
    await page.evaluate(() => { document.documentElement.style.fontSize = ''; });
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
    await page.waitForFunction(() => innerWidth > 1000); await capture('after-final-wide');
  }
  assert.deepEqual(errors, []); assert.deepEqual(writes, []); assert.deepEqual(await fingerprint(), original);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, beforeMode, target, native, apiFiles: parent.files.map(file => ({ path: file.path, status: file.status })),
    phantomPaths: phantom.map(file => file.path), unchangedGit: true, checks, writes, errors, paidAi: false }, null, 2));
  console.log(`PASS installed long-path ${beforeMode ? 'reproduction' : 'repair'}: native ${native.length}, API ${parent.files.length}, phantom ${phantom.length}. ${output}`);
} catch (error) { await page?.screenshot({ path: join(output, 'failure.png') }).catch(() => {}); throw error; }
finally { await browser.close(); }
