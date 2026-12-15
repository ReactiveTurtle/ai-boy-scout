import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { execFileSync } from 'node:child_process';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [projectId, directory] = process.argv.slice(2);
assert(projectId && directory, 'Pass the registered project ID and exact worktree directory.');
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
const output = resolve('artifacts/worktree-removal-queue/installed-option'); await mkdir(output, { recursive: true });
const normalize = value => value.replaceAll('\\', '/').toLowerCase();
async function get(path) { const response = await fetch(base + path); assert(response.ok, `${path}: ${response.status}`); return response.json(); }
const catalog = await get('/api/plugins');
assert.equal(catalog.plugins.find(plugin => plugin.id === 'git-worktrees')?.version, '1.7.1');
const inventory = await get(`/api/projects/${projectId}/git/worktrees?details=true`);
const tree = inventory.worktrees.find(tree => normalize(tree.path) === normalize(directory));
assert(tree?.exists && !tree.isMainWorktree && tree.summary?.state === 'Ready', 'Requested worktree must still exist and be available.');
const queue = await get(`/api/plugins/git-worktrees/projects/${projectId}/removal-queue`);
assert(!queue.items.some(job => normalize(job.directory) === normalize(directory) && ['Waiting', 'Running'].includes(job.state)), 'Do not inspect a worktree being deleted.');
function git(...args) { return execFileSync('git', ['--no-pager', '--no-optional-locks', '-c', 'core.fsmonitor=false', '-c', 'core.longpaths=true', ...args], { cwd: tree.path, encoding: 'utf8', windowsHide: true }).trim(); }
const gitDirectory = git('rev-parse', '--absolute-git-dir');
async function fingerprint() {
  const index = createHash('sha256').update(await readFile(join(gitDirectory, 'index'))).digest('hex');
  return { head: git('rev-parse', 'HEAD'), branch: git('symbolic-ref', 'HEAD'), index };
}
const before = await fingerprint();
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const blockedWrites = [], dialogs = [], errors = [];
try {
  const context = await browser.newContext({ viewport: null }); const page = await context.newPage(); page.setDefaultTimeout(60000);
  await context.route('**/*', route => {
    const request = route.request(), url = new URL(request.url());
    if (!['127.0.0.1', 'localhost', '[::1]'].includes(url.hostname)) return route.abort();
    if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) { blockedWrites.push(url.pathname); return route.abort(); }
    return route.continue();
  });
  page.on('pageerror', error => errors.push(error.message));
  page.on('dialog', async dialog => { dialogs.push({ type: dialog.type(), message: dialog.message() }); await dialog.dismiss(); });
  await page.goto(`${base}/projects/${projectId}`);
  const card = page.locator('.worktree-card').filter({ has: page.locator('.worktree-path').filter({ hasText: tree.path }) }).first();
  await card.locator('.row-menu-trigger').click();
  const widget = card.locator('tg-worktree-remove');
  const option = widget.getByRole('checkbox', { name: 'Включая игнорируемые файлы', exact: true });
  await page.waitForFunction(path => [...document.querySelectorAll('tg-worktree-remove')].some(node => node.context?.tree?.path === path && node.queueItems !== null && !node.queueError), tree.path);
  assert.equal(await option.isChecked(), false); await option.check();
  const warning = widget.locator('.removal-warning'); await warning.waitFor();
  assert.match(await warning.innerText(), /Локальные заметки и настройки/);
  assert.match(await warning.innerText(), /без архива/i);
  await page.waitForFunction(path => [...document.querySelectorAll('tg-worktree-remove')].some(element => {
    if (element.context?.tree?.path !== path) return false;
    const button = element.shadowRoot.querySelector('button.danger')?.getBoundingClientRect();
    return button && button.top >= 0 && button.bottom <= innerHeight + 1;
  }), tree.path);
  await page.screenshot({ path: join(output, 'ignored-option-installed.png'), fullPage: true });
  // The real confirmation is always dismissed. All API writes are blocked as a second safeguard.
  await widget.getByRole('button', { name: 'В очередь удаления', exact: true }).click();
  await page.waitForFunction(path => [...document.querySelectorAll('tg-worktree-remove')].some(node => node.context?.tree?.path === path && node.includeIgnored === false), tree.path);
  assert.equal(dialogs.length, 1); assert.equal(dialogs[0].type, 'confirm');
  assert(dialogs[0].message.includes(tree.path) && dialogs[0].message.includes('БЕЗВОЗВРАТНО') && dialogs[0].message.includes('БЕЗ АРХИВА'));
  assert.equal(await option.isChecked(), false); assert.deepEqual(blockedWrites, []); assert.deepEqual(errors, []);
  assert.deepEqual(await fingerprint(), before, 'Installed read-only check changed target HEAD/branch/index.');
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, projectId, directory: tree.path, version: '1.7.1', readOnly: true,
    checkboxDefaultFalse: true, explicitWarning: true, confirmationDismissed: true, consentReset: true, blockedWrites, errors, nativeGitUnchanged: true }, null, 2));
  console.log('PASS installed visible Chrome: ignored option/default/warning/cancel; zero API writes, target HEAD/branch/index unchanged. ' + output);
} finally { await browser.close(); }
