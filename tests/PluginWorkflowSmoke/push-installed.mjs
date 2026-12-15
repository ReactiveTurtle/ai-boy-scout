import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { execFileSync } from 'node:child_process';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { checkPushCopy } from './push-copy-checks.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207', output = resolve('artifacts/plugin-workflow/push-installed');
const checkPreview = process.env.TODOGRAPH_PUSH_PREVIEW === '1';
await mkdir(output, { recursive: true });
async function get(path) { const response = await fetch(base + path); assert(response.ok, `${path}: ${response.status}`); return response.json(); }
const catalog = await get('/api/plugins'), plugin = catalog.plugins.find(item => item.id === 'git-commit');
assert.equal(plugin?.version, '1.2.1');
let selected;
for (const project of await get('/api/projects')) {
  const settings = await get(`/api/plugins/projects/${project.id}`);
  if (!settings.plugins.find(item => item.id === 'git-commit')?.enabled) continue;
  try {
    const inventory = await get(`/api/projects/${project.id}/git/worktrees?details=true`);
    const available = inventory.worktrees.filter(item => item.exists && !item.prunable && item.summary?.state === 'Ready');
    const tree = process.env.TODOGRAPH_TREE_DIRECTORY ? available.find(item => resolve(item.path) === resolve(process.env.TODOGRAPH_TREE_DIRECTORY)) : available.find(item => !item.isMainWorktree && !item.summary.isDirty) ?? available.find(item => !item.isMainWorktree) ?? available[0];
    if (tree) { selected = { project, tree }; break; }
  } catch { /* Continue only across unavailable project inventories. */ }
}
assert(selected, 'A registered available worktree is required for read-only installed smoke.');
const { project, tree } = selected;
const git = (...args) => execFileSync('git', ['--no-pager', '--no-optional-locks', '-c', 'core.longpaths=true', ...args], { cwd: tree.path, encoding: 'utf8', windowsHide: true }).trim();
async function fingerprint() {
  let index = 'absent'; try { index = createHash('sha256').update(await readFile(join(git('rev-parse', '--absolute-git-dir'), 'index'))).digest('hex'); } catch (error) { if (error.code !== 'ENOENT') throw error; }
  return { head: git('rev-parse', 'HEAD'), index, refs: git('for-each-ref', '--format=%(refname)%00%(objectname)%00%(upstream)'), config: git('config', '--local', '--list') };
}
const before = await fingerprint();
const assemblies = {};
for (const name of ['GitCommit.Plugin.dll', 'PluginSupport.dll']) {
  const digest = bytes => createHash('sha256').update(bytes).digest('hex');
  const deployed = digest(await readFile(resolve('artifacts/todo-graph/plugins/git-commit', name)));
  const built = digest(await readFile(resolve('src/Plugins/GitCommit/bin/Release/net10.0', name)));
  assert.equal(deployed, built, `${name}: published DLL must match the final source build`); assemblies[name] = deployed;
}
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const writes = [], sourceReads = [], networkPreviews = [], errors = [], timeLayouts = [];
try {
  const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(90000);
  await context.route('**/*', route => {
    const request = route.request(), url = new URL(request.url());
    if (!['127.0.0.1', 'localhost', '[::1]'].includes(url.hostname)) return route.abort();
    if (url.pathname.includes('/push-preview')) { networkPreviews.push(url.pathname); return checkPreview ? route.continue() : route.abort(); }
    // This existing POST only reads line context for the same project's remarks.
    // Its method must not be mistaken for a mutation; keep all other POSTs denied.
    if (request.method() === 'POST' && url.pathname === `/api/plugins/git-changes/projects/${project.id}/line-sources` &&
        resolve(request.postDataJSON()?.directory ?? '') === resolve(tree.path)) { sourceReads.push(url.pathname); return route.continue(); }
    if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) { writes.push(url.pathname); return route.abort(); }
    return route.continue();
  });
  page.on('pageerror', error => errors.push(error.message));
   await page.goto(`${base}/projects/${project.id}/worktree?${new URLSearchParams({ directory: tree.path })}`);
   const commit = page.locator('tg-git-commit');
   let counts = null;
   // Preview mode tests Push independently of the neighboring commit-all capture.
   // The original default mode still verifies both staged/unstaged groups.
   if (!checkPreview) {
     await page.waitForFunction(() => { const node = document.querySelector('tg-git-commit'); return node && !node.loading && (node.state || node.error); });
     assert.equal(await commit.evaluate(node => node.error), '', 'Commit capture must finish successfully in commit-groups mode');
     counts = await commit.evaluate(node => ({ staged: node.state.staged.files.length, unstaged: node.state.unstaged.files.length, ready: node.state.staged.state === 'Ready' && node.state.unstaged.state === 'Ready' }));
     assert(counts.ready, 'Installed commit groups must be observed, not placeholder zero counts');
     await commit.locator('summary[aria-label="Создать коммит"]').click();
     await commit.locator('.commit-counts').getByText(`Staged · ${counts.staged}`, { exact: true }).waitFor();
     await commit.locator('.commit-counts').getByText(`Unstaged · ${counts.unstaged}`, { exact: true }).waitFor();
     await page.screenshot({ path: join(output, 'commit-groups-installed-wide.png'), fullPage: true });
   }
  const push = page.locator('tg-git-push'), pushButton = push.getByRole('button', { name: 'Push', exact: true }); await pushButton.click();
  await page.waitForFunction(() => !!document.querySelector('tg-git-commit')?.shadowRoot.querySelector('tg-git-push')?.options);
  await page.waitForFunction(() => { const push = document.querySelector('tg-git-commit')?.shadowRoot.querySelector('tg-git-push'); return !!push?.counts && !push.countsLoading; });
  const parentCounts = await push.evaluate(node => node.counts);
  assert.equal(await pushButton.locator('.parent-counts').count(), 0, 'Parent comparison is separate from Push');
   await page.waitForFunction(() => { const push = document.querySelector('tg-git-commit')?.shadowRoot.querySelector('tg-git-push'); return !!push?.outgoing && !push.outgoingLoading; });
   const outgoing = await push.evaluate(node => node.outgoing);
   assert.equal(await pushButton.locator('.badge').count(), 1, 'Only outgoing count is displayed in Push');
   await push.getByRole('button', { name: 'Сравнить с родителем', exact: true }).click();
   if (!parentCounts.unavailable) { await push.getByText(`У родителя +${parentCounts.parentCommits}`, { exact: true }).waitFor(); await push.getByText(`В ветке ${parentCounts.branchCommits}`, { exact: true }).waitFor(); }
   await push.getByRole('button', { name: 'Сравнить с родителем', exact: true }).click();
   await push.getByText(`К push ${outgoing.commits == null ? '—' : '≈' + outgoing.commits}`, { exact: true }).waitFor();
   const localCount = await get(`/api/plugins/git-commit/projects/${project.id}/push-local-counts?${new URLSearchParams({ directory: tree.path, ...(outgoing.remote ? { remote: outgoing.remote } : {}) })}`);
   assert.equal(outgoing.commits, localCount.commits, 'UI outgoing value matches independently read plugin data');
   if (outgoing.commits != null) {
     const prefix = `refs/remotes/${outgoing.remote}/`, refs = git('for-each-ref', '--format=%(refname)%00%(objectname)%00%(symref)', 'refs/remotes/').split('\n').map(row => row.split('\0')).filter(parts => parts[0].startsWith(prefix) && !parts[2]);
     const target = refs.find(parts => parts[0] === prefix + git('symbolic-ref', '--short', 'HEAD'));
     const excluded = target ? [target[1]] : [...new Set(refs.map(parts => parts[1]))];
     assert.equal(outgoing.commits, Number(git('--no-replace-objects', 'rev-list', '--count', before.head, '--not', ...excluded)), 'Live counter matches native Git, not branch history');
   }
   const options = await push.evaluate(node => node.options); assert.equal(options.head, before.head);
   await push.locator('.push-guidance').waitFor();
   assert.equal(await push.locator('.push-guidance .push-safety').count(), 1);
   const clipboard = await checkPushCopy(page, context, push, output);
   assert.equal(await push.getByRole('button', { name: 'Отправить коммиты', exact: true }).count(), 0);
   let previewRead = null;
   if (checkPreview) {
     assert(options.remotes.includes('origin'), 'Explicit read-only origin preview requires an existing origin');
     await push.getByRole('combobox', { name: 'Remote для push' }).selectOption('origin');
     const responsePending = page.waitForResponse(response => new URL(response.url()).pathname.endsWith('/push-preview'));
     await push.getByRole('button', { name: 'Проверить перед отправкой', exact: true }).click();
     const response = await responsePending, body = await response.json();
     if (response.ok()) {
       await push.locator('.push-preview').waitFor();
       previewRead = await push.evaluate(node => ({ head: node.preview.head, remoteHead: node.preview.remoteHead, count: node.preview.commits.length }));
       assert.equal(previewRead.head, before.head);
     } else {
       // A live worktree can have been rebased while this smoke waited in the queue.
       // That is a safety refusal, not the original first-publication/200-commit defect.
       assert.equal(response.status(), 409, JSON.stringify(body));
       assert.match(body.error, /Remote-ветка опережает\/разошлась/, 'Do not turn arbitrary preview errors into a passing check');
       await push.getByRole('alert').filter({ hasText: body.error }).waitFor();
       assert.equal(await push.locator('.push-preview').count(), 0);
       previewRead = { refused: true, status: response.status(), reason: body.error };
     }
     // Never press a publishing button in a user's repository.
     assert.equal(await push.getByRole('checkbox').count(), 0);
     await page.screenshot({ path: join(output, 'push-current-preview-installed-wide.png'), fullPage: true });
   }
  await page.screenshot({ path: join(output, 'push-installed-wide.png'), fullPage: true });
   async function checkTimeLayout(name, narrow = false, scale = 1) {
     const layout = await push.evaluate(node => {
       const button = node.shadowRoot.querySelector('.push-footer'), updated = node.shadowRoot.querySelector('.push-content .counts-updated');
       if (!updated) return null;
       const b = button.getBoundingClientRect(), t = updated.getBoundingClientRect();
       return { button: { left: b.left, right: b.right, top: b.top, bottom: b.bottom }, time: { left: t.left, right: t.right, top: t.top, bottom: t.bottom },
        size: getComputedStyle(updated).fontSize, clipped: updated.scrollWidth > updated.clientWidth + 1, values: [...updated.querySelectorAll('time')].map(time => time.dateTime),
        branchSize: getComputedStyle(node.shadowRoot.querySelector('.push-branch')).fontSize,
        branchClipped: node.shadowRoot.querySelector('.push-branch').scrollWidth > node.shadowRoot.querySelector('.push-branch').clientWidth + 1,
        destinationClipped: node.shadowRoot.querySelector('.push-branch-row').scrollWidth > node.shadowRoot.querySelector('.push-branch-row').clientWidth + 1 };
     });
     assert(layout, name + ': source timestamps must be visible');
     assert(!layout.clipped, name + ': timestamps must not be clipped');
     assert.equal(layout.size, `${12 * scale}px`, name + ': caption respects user font size');
     assert.equal(layout.branchSize, `${16 * scale}px`); assert(!layout.branchClipped && !layout.destinationClipped, name + ': full branch and copy button fit');
     assert(layout.button.bottom <= await page.evaluate(() => innerHeight), name + ': main action remains inside window');
     assert(layout.values.every(value => Number.isFinite(Date.parse(value))), name + ': preserve actual source timestamps');
     timeLayouts.push({ name, ...layout });
   }
   await checkTimeLayout('wide');
   await page.screenshot({ path: join(output, 'push-inline-counts-installed-wide.png'), fullPage: true });
   await page.locator('.worktree-toolbar').screenshot({ path: join(output, 'push-inline-counts-toolbar.png') });
   await page.evaluate(() => document.documentElement.style.fontSize = '125%');
   await checkTimeLayout('wide-125', false, 1.25);
   await page.screenshot({ path: join(output, 'push-inline-counts-installed-125.png'), fullPage: true });
   await page.evaluate(() => document.documentElement.style.fontSize = '');
   const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } }); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } });
  await page.waitForFunction(() => innerWidth <= 650);
  const box = await push.locator('.editor').boundingBox(); assert(box.x >= 0 && box.x + box.width <= await page.evaluate(() => innerWidth) + 1);
   await page.screenshot({ path: join(output, 'push-installed-narrow.png'), fullPage: true });
    await checkTimeLayout('narrow', true);
    const actualOptions = await push.evaluate(node => node.options);
    await push.evaluate(node => node.options = { ...node.options, branch: 'refs/heads/feature/TRAVELLINE-34757-очень-длинное-название-ветки-для-проверки-переноса-без-обрезания' });
    await page.evaluate(() => document.documentElement.style.fontSize = '125%');
    await checkTimeLayout('long-branch-narrow-125', true, 1.25);
    await page.screenshot({ path: join(output, 'push-long-branch-installed-narrow-125.png'), fullPage: true });
    await push.evaluate((node, options) => node.options = options, actualOptions);
    await page.evaluate(() => document.documentElement.style.fontSize = '');
    await push.getByRole('button', { name: 'Закрыть', exact: true }).click();
   if (!checkPreview) {
     await commit.locator('summary[aria-label="Создать коммит"]').click();
     await commit.locator('.commit-counts').waitFor();
     await page.screenshot({ path: join(output, 'commit-groups-installed-narrow.png'), fullPage: true });
     await commit.getByRole('button', { name: 'Закрыть', exact: true }).click();
   }
   await pushButton.scrollIntoViewIfNeeded();
  const buttonGeometry = await pushButton.evaluate(node => ({ clipped: node.scrollWidth > node.clientWidth + 1, size: getComputedStyle(node).fontSize, counts: node.querySelectorAll('.parent-counts').length }));
  assert.equal(buttonGeometry.clipped, false); assert.equal(buttonGeometry.size, '14px'); assert.equal(buttonGeometry.counts, 0);
   await page.screenshot({ path: join(output, 'push-inline-counts-installed-narrow.png'), fullPage: true });
   await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
   await page.waitForFunction(() => innerWidth > 1000); await pushButton.click();
   await push.locator('.push-content').waitFor();
   await page.screenshot({ path: join(output, 'push-final-installed-wide.png'), fullPage: true });
   assert.deepEqual(writes, []); assert.equal(networkPreviews.length, checkPreview ? 1 : 0); assert.deepEqual(errors, []); assert.deepEqual(await fingerprint(), before);
     await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, pluginVersion: plugin.version, projectId: project.id, directory: tree.path, options, counts, parentCounts, outgoing, timeLayouts, clipboard, writes, sourceReads, networkPreviews, previewRead, assemblies, errors, gitUnchanged: true }, null, 2));
   console.log(`PASS read-only installed Push: ${output}`);
} catch (error) {
  const pages = browser.contexts().flatMap(context => context.pages());
  const page = pages[0];
  if (page && !page.isClosed()) await page.screenshot({ path: join(output, 'push-installed-failure.png'), fullPage: true }).catch(() => {});
  throw error;
} finally { await browser.close(); }
