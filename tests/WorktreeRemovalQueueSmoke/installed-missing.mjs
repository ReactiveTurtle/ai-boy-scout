import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
let [projectId, directory] = process.argv.slice(2);
const base = (process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207').replace(/\/+$/, ''), output = resolve('artifacts/worktree-removal-queue/installed-missing'); await mkdir(output, { recursive: true });
async function get(path) { const response = await fetch(base + path); assert(response.ok, `${path}: ${response.status}`); return response.json(); }
const projects = await get('/api/projects');
if (projectId === '--auto') {
  projectId = null;
  for (const candidate of projects) {
    const availability = await get(`/api/plugins/projects/${candidate.id}`);
    if (!availability.plugins.some(plugin => plugin.id === 'git-worktrees' && plugin.enabled)) continue;
    const catalog = await get(`/api/projects/${candidate.id}/git/worktrees?details=true`);
    const queued = await get(`/api/plugins/git-worktrees/projects/${candidate.id}/removal-queue`);
    const busy = new Set(queued.items.filter(item => ['Waiting', 'Running', 'AwaitingDecision', 'AwaitingDelivery', 'Deferred', 'Unknown'].includes(item.state)).map(item => item.directory.replaceAll('\\', '/').toLowerCase()));
    const tree = catalog.worktrees.find(tree => !tree.isMainWorktree && !tree.locked && tree.exists && tree.summary?.state !== 'Ready' && !busy.has(tree.path.replaceAll('\\', '/').toLowerCase()));
    if (tree) { projectId = candidate.id; directory = tree.path; break; }
  }
  assert(projectId && directory, 'No idle existing unavailable worktree found. Do not fabricate or alter a user copy for installed verification.');
}
assert(projectId && directory);
const project = projects.find(project => project.id === projectId); assert(project);
assert.equal((await get('/api/plugins')).plugins.find(plugin => plugin.id === 'git-worktrees')?.version, '1.7.1');
const git = (...args) => execFileSync('git', ['--no-optional-locks', '-C', project.fullPath, ...args], { encoding: 'utf8' });
const before = { refs: git('for-each-ref', '--format=%(refname)%00%(objectname)%00%(upstream)'), config: git('config', '--local', '--list'), inventory: git('worktree', 'list', '--porcelain', '-z') };
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const errors = [], writes = [], confirmations = [], geometry = [];
try {
  const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(90000);
  page.on('pageerror', error => errors.push(error.message));
  page.on('dialog', async dialog => { confirmations.push(dialog.message()); await dialog.dismiss(); });
  await context.route('**/*', route => {
    const request = route.request(), url = new URL(request.url());
    if (!['127.0.0.1', 'localhost', '[::1]'].includes(url.hostname)) return route.abort();
    if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) { writes.push(url.pathname); return route.abort(); }
    return route.continue();
  });
  await page.goto(`${base}/projects/${projectId}`);
  const row = page.locator('.worktree-card').filter({ has: page.locator('.worktree-path').filter({ hasText: new RegExp('^' + directory.replace(/[.*+?^${}()|[\]\\]/g, '\\$&') + '$') }) }).first();
  await row.locator('.row-menu-trigger').click(); const widget = row.locator('tg-worktree-remove');
  const state = await widget.evaluate(async node => { await node.updateComplete; return { tree: node.context.tree, cleanupMissing: node.cleanupMissing, canRemove: node.canRemove }; });
  assert(!state.tree.main && !state.tree.locked);
  const missing = state.cleanupMissing;
  const button = widget.getByRole('button', { name: missing ? 'Убрать регистрацию' : 'Архивировать и удалить', exact: true }); await button.waitFor();
  await page.waitForFunction(path => [...document.querySelectorAll('tg-worktree-remove')].some(node => node.context.tree?.path === path && node.queueItems !== null && !node.queueError), directory);
  assert.equal(await button.isEnabled(), true);
  if (missing) assert.equal(await widget.getByRole('checkbox').count(), 0);
  else { assert.equal(state.tree.exists, true); assert.equal(state.tree.available, false); await widget.getByRole('note').filter({ hasText: 'Сначала архив, затем удаление' }).waitFor(); }
  async function snapshot(name) {
    await button.waitFor();
    await page.waitForFunction(path => [...document.querySelectorAll('.worktree-card')].some(card => {
      if (card.querySelector('.worktree-path')?.textContent !== path) return false;
      const panel = card.querySelector('.row-menu'); if (!panel?.matches(':popover-open')) return false;
      const rect = panel.getBoundingClientRect(); return rect.left >= 0 && rect.top >= 0 && rect.right <= innerWidth + 1 && rect.bottom <= innerHeight + 1;
    }), directory);
    const value = await widget.evaluate(node => { const rect = node.closest('.row-menu').getBoundingClientRect(); return { inside: rect.left >= 0 && rect.top >= 0 && rect.right <= innerWidth + 1 && rect.bottom <= innerHeight + 1, overflow: document.documentElement.scrollWidth > innerWidth + 1 }; });
    assert(value.inside && !value.overflow); geometry.push({ name, ...value }); await page.screenshot({ path: join(output, name + '.png'), fullPage: true });
  }
  await snapshot('installed-missing-wide');
  {
    await page.keyboard.press('Escape'); await row.locator('.row-menu-trigger').click(); await button.waitFor();
    await button.click(); assert(confirmations.at(-1).includes(missing ? 'git worktree repair' : 'AInbox'));
  }
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } }); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } });
  await page.waitForFunction(() => innerWidth <= 650); await page.keyboard.press('Escape'); await row.locator('.row-menu-trigger').click(); await snapshot('installed-missing-narrow');
  assert.deepEqual(writes, []); assert.deepEqual(errors, []);
  const after = { refs: git('for-each-ref', '--format=%(refname)%00%(objectname)%00%(upstream)'), config: git('config', '--local', '--list'), inventory: git('worktree', 'list', '--porcelain', '-z') };
  assert.deepEqual(after, before, 'Read-only UI check changed Git');
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, projectId, directory, version: '1.7.1', readOnly: true, missing, archiveConfirmationDismissed: !missing, state, writes, errors, confirmations, geometry, nativeGitUnchanged: true }, null, 2));
  console.log('PASS installed unavailable-worktree UI: ' + (missing ? 'missing cleanup confirm dismissed' : 'archive removal confirm dismissed') + ', all API writes blocked, native Git unchanged. ' + output);
} finally { await browser.close(); }
