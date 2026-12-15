import assert from 'node:assert/strict';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { createHash } from 'node:crypto';
import { execFileSync } from 'node:child_process';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const base = process.argv[2] ?? 'http://127.0.0.1:5207';
const output = resolve('artifacts/worktree-removal-queue/installed'); await mkdir(output, { recursive: true });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null }); const page = await context.newPage(); page.setDefaultTimeout(30000);
const errors = [], dialogs = [], writes = [], checks = [];
page.on('pageerror', error => errors.push(error.message));
page.on('dialog', async dialog => { dialogs.push(dialog.message()); await dialog.dismiss(); });
await context.route('**/api/**', route => {
  if (!['GET', 'HEAD', 'OPTIONS'].includes(route.request().method())) { writes.push(route.request().url()); return route.abort(); }
  return route.continue();
});
const digest = value => createHash('sha256').update(value).digest('hex');
const git = (root, ...args) => execFileSync('git', ['--no-optional-locks', '-c', 'core.fsmonitor=false', '-c', 'core.longpaths=true', '-C', root, ...args], { encoding: 'utf8', timeout: 30000 }).trim();
async function fingerprint(root) {
  const common = git(root, 'rev-parse', '--path-format=absolute', '--git-common-dir');
  const index = git(root, 'rev-parse', '--path-format=absolute', '--git-path', 'index');
  return { head: git(root, 'rev-parse', 'HEAD'), refs: digest(git(root, 'for-each-ref', '--format=%(refname) %(objectname) %(upstream)')),
    worktrees: digest(git(root, 'worktree', 'list', '--porcelain', '-z')), config: digest(await readFile(resolve(common, 'config'))), index: digest(await readFile(index)) };
}
try {
  const catalog = await (await page.request.get(base + '/api/plugins')).json();
  const plugin = catalog.plugins.find(plugin => plugin.id === 'git-worktrees');
  assert.equal(plugin?.version, '1.7.1', 'Running server must load the current queue persistence fix, not just have new UI files');
  assert(plugin.contributions.some(item => item.element === 'tg-worktree-removal-queue'));
  const projects = await (await page.request.get(base + '/api/projects')).json();
  let project, inventory, initialQueue;
  for (const candidate of projects) {
    const enabled = await (await page.request.get(`${base}/api/plugins/projects/${candidate.id}`)).json();
    if (!enabled.plugins?.some(item => item.id === 'git-worktrees' && item.enabled)) continue;
    const response = await page.request.get(`${base}/api/projects/${candidate.id}/git/worktrees?details=true`, { timeout: 120000 });
    if (!response.ok()) continue;
    const data = await response.json(); if (!data.worktrees?.length) continue;
    const queue = await page.request.get(`${base}/api/plugins/git-worktrees/projects/${candidate.id}/removal-queue`);
    assert(queue.ok()); initialQueue = await queue.json(); assert(Array.isArray(initialQueue.items));
    project = candidate; inventory = data; break;
  }
  assert(project, 'Readable project with the installed plugin enabled');
  const before = await fingerprint(project.fullPath);
  const url = `${base}/projects/${project.id}`;
  await page.goto(url);
  const panel = page.locator('tg-worktree-removal-queue');
  await page.waitForFunction(() => document.querySelector('tg-worktree-removal-queue')?.shadowRoot?.querySelector('.queue-summary')?.getAttribute('aria-busy') === 'false');
  await panel.getByRole('button', { name: /^Очередь удаления/ }).click();
  const dialog = panel.getByRole('dialog', { name: 'Очередь удаления worktree', exact: true }); await dialog.waitFor();
  assert.equal(await panel.getByRole('alert').count(), 0);
  if (!initialQueue.items.length) await dialog.getByText('Очередь пуста', { exact: true }).waitFor();
  async function geometry(name, scale = 1) {
    const value = await panel.evaluate(element => {
      const dialog = element.shadowRoot.querySelector('dialog'), rect = dialog.getBoundingClientRect();
      return { width: innerWidth, overflow: document.documentElement.scrollWidth > innerWidth + 1,
        inside: rect.left >= 0 && rect.right <= innerWidth + 1 && rect.top >= 0 && rect.bottom <= innerHeight + 1,
        controls: [...element.shadowRoot.querySelectorAll('button')].filter(node => node.getClientRects().length).map(node => ({ size: parseFloat(getComputedStyle(node).fontSize), clipped: node.scrollWidth > node.clientWidth + 2 })) };
    });
    assert.equal(value.overflow, false); assert(value.inside); assert(value.controls.every(control => control.size >= 14 * scale && !control.clipped));
    checks.push({ name, ...value }); await page.screenshot({ path: resolve(output, name + '.png'), fullPage: true });
  }
  await geometry('installed-wide');
  await dialog.getByRole('button', { name: 'Закрыть', exact: true }).click(); await page.reload();
  await panel.getByRole('button', { name: /^Очередь удаления/ }).click(); await dialog.waitFor();
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } });
  await page.waitForFunction(() => innerWidth <= 650); await geometry('installed-narrow');
  await page.evaluate(() => document.documentElement.style.fontSize = '125%'); await geometry('installed-narrow-125', 1.25);
  await dialog.getByRole('button', { name: 'Закрыть', exact: true }).click();
  const linked = inventory.worktrees.find(tree => !tree.isMainWorktree && tree.exists && !tree.prunable && tree.summary?.accessible !== false &&
    !initialQueue.items.some(job => job.directory === tree.path && ['Waiting', 'Running'].includes(job.state)));
  if (linked) {
    const row = page.locator('.worktree-card').filter({ has: page.locator('.worktree-path').filter({ hasText: linked.path }) }).first();
    await row.locator('.row-menu-trigger').click();
    const widget = row.locator('tg-worktree-remove');
    await widget.getByText('Удаление worktree', { exact: true }).waitFor();
    const option = widget.getByRole('checkbox', { name: 'Включая игнорируемые файлы', exact: true });
    assert.equal(await option.isChecked(), false); await option.check();
    await widget.getByRole('note').filter({ hasText: 'Безвозвратно, без архива' }).waitFor();
    const removal = await widget.evaluate(element => {
      const root = element.shadowRoot;
      return { separator: getComputedStyle(root.querySelector('.removal-section')).borderTopStyle,
        fonts: [...root.querySelectorAll('.removal-heading strong,.removal-option,.removal-warning,button')].map(node => parseFloat(getComputedStyle(node).fontSize)),
        clipped: [...root.querySelectorAll('.removal-heading,.removal-option,.removal-warning,button')].some(node => node.scrollWidth > node.clientWidth + 2) };
    });
    assert.equal(removal.separator, 'solid'); assert.equal(removal.clipped, false); assert(removal.fonts.every(size => size >= 17.5));
    checks.push({ name: 'installed-removal-menu-narrow-125', ...removal });
    await page.screenshot({ path: resolve(output, 'installed-removal-menu-narrow-125.png'), fullPage: true });
    await option.uncheck(); await page.keyboard.press('Escape'); // Selection alone never submits or confirms deletion.
  }
  assert.deepEqual(await fingerprint(project.fullPath), before, 'Read-only check must preserve native Git state');
  assert.deepEqual(errors, []); assert.deepEqual(dialogs, []); assert.deepEqual(writes, []);
  await writeFile(resolve(output, 'result.json'), JSON.stringify({ passed: true, base, pluginVersion: plugin.version, projectId: project.id, worktreeCount: inventory.worktrees.length,
    queueItems: initialQueue.items.length, checks, errors, dialogs, writes, nativeGitPreserved: true, unverified: 'No admission/cancel/native deletion on user worktrees; mutations are covered only by isolated fixture.' }, null, 2));
  console.log('PASS installed queue API/UI, reload, wide/narrow/125%, native Git unchanged; zero API writes. ' + output);
} catch (error) { await page.screenshot({ path: resolve(output, 'failure.png'), fullPage: true }); throw error; }
finally { await browser.close(); }
