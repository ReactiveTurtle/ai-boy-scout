import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const base = (process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207').replace(/\/$/, '');
const output = resolve('artifacts/worktree-removal-queue/installed-recovery'); await mkdir(output, { recursive: true });
async function get(path) { const response = await fetch(base + path); assert(response.ok, `${path}: ${response.status}`); return response.json(); }
assert.equal((await get('/api/plugins')).plugins.find(plugin => plugin.id === 'git-worktrees')?.version, '1.7.1');
let selected;
for (const project of await get('/api/projects')) {
  const availability = await get(`/api/plugins/projects/${project.id}`);
  if (!availability.plugins.some(plugin => plugin.id === 'git-worktrees' && plugin.enabled)) continue;
  const queue = await get(`/api/plugins/git-worktrees/projects/${project.id}/removal-queue`);
  const catalog = await get(`/api/projects/${project.id}/git/worktrees?details=true`);
  const job = queue.items.find(job => job.state === 'Unknown' && !job.recovery && catalog.worktrees.some(tree => tree.path.replaceAll('\\', '/').toLowerCase() === job.directory.replaceAll('\\', '/').toLowerCase()));
  if (job) { selected = { project, job }; break; }
}
assert(selected, 'No existing unstarted Unknown source. Never fabricate one in user data for verification.');
const { project, job } = selected;
const git = (...args) => execFileSync('git', ['--no-optional-locks', '-C', project.fullPath, ...args], { encoding: 'utf8' });
const before = { refs: git('for-each-ref', '--format=%(refname) %(objectname)'), worktrees: git('worktree', 'list', '--porcelain'), config: git('config', '--local', '--list') };
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(30000);
const errors = [], writes = [], geometry = [];
page.on('pageerror', error => errors.push(error.message));
await context.route('**/*', route => {
  const request = route.request(), url = new URL(request.url());
  if (url.origin !== new URL(base).origin) return route.abort();
  if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) { writes.push({ path: url.pathname, method: request.method() }); return route.abort(); }
  return route.continue();
});
const exact = value => new RegExp('^' + value.replace(/[.*+?^${}()|[\]\\]/g, '\\$&') + '$');
const row = page.locator('.worktree-card').filter({ has: page.locator('.worktree-path').filter({ hasText: exact(job.directory) }) }).first();
const widget = row.locator('tg-worktree-remove');
async function source(name) {
  const trigger = row.locator('.row-menu-trigger'); await trigger.scrollIntoViewIfNeeded();
  await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
  if (!await row.locator('.row-menu').evaluate(menu => menu.matches(':popover-open'))) await trigger.click();
  await widget.getByRole('button', { name: 'Проверить прежнее удаление', exact: true }).waitFor();
  await page.waitForFunction(path => [...document.querySelectorAll('tg-worktree-remove')].some(element => {
    if (element.context.tree?.path !== path) return false;
    const menu = element.closest('.row-menu'), rect = menu.getBoundingClientRect();
    return menu.matches(':popover-open') && rect.width > 0 && rect.left >= 0 && rect.right <= innerWidth + 1 && rect.top >= 0 && rect.bottom <= innerHeight + 1;
  }), job.directory);
  assert(await widget.getByRole('button', { name: 'Проверить прежнее удаление', exact: true }).isEnabled());
  assert.equal(await widget.getByRole('button', { name: 'Архивировать и удалить', exact: true }).count(), 0);
  assert.equal(await widget.getByText('Исход проверен вручную — закрыть ожидание', { exact: true }).count(), 0);
  const controls = await widget.evaluate(element => [...element.shadowRoot.querySelectorAll('button')].filter(node => node.getClientRects().length).map(node => ({ text: node.textContent.trim(), size: getComputedStyle(node).fontSize, clipped: node.scrollWidth > node.clientWidth + 2 })));
  assert(controls.length > 0 && controls.every(control => parseFloat(control.size) >= 14 && !control.clipped));
  geometry.push({ name, controls }); await page.screenshot({ path: join(output, name + '.png'), fullPage: true });
}
try {
  await page.goto(`${base}/projects/${project.id}`); await source('installed-recovery-wide');
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } }); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 940 } });
  await page.waitForFunction(() => innerWidth < 650); await source('installed-recovery-narrow');
  await page.evaluate(() => document.documentElement.style.fontSize = '125%'); await source('installed-recovery-narrow-125');
  const after = { refs: git('for-each-ref', '--format=%(refname) %(objectname)'), worktrees: git('worktree', 'list', '--porcelain'), config: git('config', '--local', '--list') };
  const current = (await get(`/api/plugins/git-worktrees/projects/${project.id}/removal-queue`)).items.find(item => item.requestId === job.requestId);
  assert.deepEqual(current, job, 'Read-only UI inspection changed the existing Unknown'); assert.deepEqual(after, before); assert.deepEqual(errors, []); assert.deepEqual(writes, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, version: '1.7.1', projectId: project.id, directory: job.directory, requestId: job.requestId, readOnly: true, recoveryNotStarted: true, nativeGitUnchanged: true, writes, errors, geometry }, null, 2));
  console.log('PASS installed recovery UI: existing Unknown has integrated check, no manual acknowledge, wide/narrow/125%; no API writes, no AInbox request, Git unchanged. ' + output);
} finally { await browser.close(); }
