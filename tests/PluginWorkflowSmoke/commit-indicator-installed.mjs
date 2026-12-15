import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
const output = resolve(process.env.TODOGRAPH_INDICATOR_OUTPUT ?? 'artifacts/commit-status-ui');
await mkdir(output, { recursive: true });
async function get(path) {
  const response = await fetch(base + path);
  assert(response.ok, `${path}: ${response.status}`);
  return response.json();
}
const projects = await get('/api/projects'), samples = [];
for (const project of projects) {
  const settings = await get(`/api/plugins/projects/${project.id}`);
  if (!settings.plugins.find(plugin => plugin.id === 'git-commit')?.enabled) continue;
  const inventory = await get(`/api/projects/${project.id}/git/worktrees?details=true`);
  for (const tree of inventory.worktrees) {
    if (tree.exists && !tree.prunable && tree.summary?.state === 'Ready') samples.push({ project, tree });
  }
}
const dirty = samples.find(sample => sample.tree.summary.isDirty && sample.tree.summary.changedFileCount <= 500);
const clean = samples.find(sample => !sample.tree.summary.isDirty && !sample.tree.summary.hasConflicts && sample.tree.summary.ahead === null);
assert(dirty && clean, 'Registered dirty and clean worktrees are required; the test never modifies Git to create them.');
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/sidebar-concept-browser-82d47/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null }), page = await context.newPage();
page.setDefaultTimeout(120000);
const errors = [], blockedWrites = [], failedReads = [], geometry = [], observations = [];
page.on('pageerror', error => errors.push(error.message));
page.on('response', response => { const url = new URL(response.url()); if (url.pathname.startsWith('/api/') && response.request().method() === 'GET' && response.status() >= 400) failedReads.push({ path: url.pathname, status: response.status() }); });
await context.route('**/*', route => {
  const request = route.request(), url = new URL(request.url());
  if (!['127.0.0.1', 'localhost', '[::1]'].includes(url.hostname)) return route.abort();
  // Existing line-sources POSTs only read remark context. All mutations stay denied.
  if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method()) &&
      !(request.method() === 'POST' && url.pathname.endsWith('/line-sources'))) {
    blockedWrites.push(url.pathname); return route.abort();
  }
  return route.continue();
});
const commit = page.locator('tg-git-commit'), trigger = commit.locator('summary[aria-label="Создать коммит"]');
const badge = trigger.locator('.badge');
const noGlobalDirtyLabel = async () => {
  assert.equal(await page.getByText('Есть незакоммиченные изменения', { exact: true }).count(), 0);
  assert.equal(await page.getByText('Рабочая копия чистая', { exact: true }).count(), 0);
  for (const text of await page.locator('.git-state').allTextContents()) assert(text.trim(), 'Do not leave an empty status strip.');
};
async function open(sample) {
  await page.goto(`${base}/projects/${sample.project.id}/worktree?${new URLSearchParams({ directory: sample.tree.path, tab: 'comments' })}`, { waitUntil: 'commit' });
  await trigger.waitFor();
  await page.waitForFunction(() => { const widget = document.querySelector('tg-git-commit'); return widget?.state && !widget.loading && !widget.stale; });
  await noGlobalDirtyLabel();
  const count = await commit.evaluate(widget => widget.allFiles.length), label = `Изменённых файлов: ${count}`;
  assert.equal(await badge.textContent(), String(count));
  assert.equal(await badge.getAttribute('title'), label);
  assert.equal(await badge.getAttribute('aria-label'), label);
  assert.equal(await trigger.getAttribute('aria-description'), label);
  assert.equal(sample === clean ? count === 0 : count > 0, true);
  observations.push({ directory: sample.tree.path, count });
}
async function layout(name) {
  await page.evaluate(async () => { await document.fonts.ready; });
  const result = await trigger.evaluate(node => {
    const badge = node.querySelector('.badge'), bounds = node.getBoundingClientRect(), badgeBounds = badge?.getBoundingClientRect();
    return { width: innerWidth, overflow: document.documentElement.scrollWidth > innerWidth + 1,
      clipped: node.scrollWidth > node.clientWidth + 2 || !!badge && badge.scrollWidth > badge.clientWidth + 2,
      triggerSize: parseFloat(getComputedStyle(node).fontSize), badgeSize: badge ? parseFloat(getComputedStyle(badge).fontSize) : null,
      onScreen: bounds.left >= 0 && bounds.right <= innerWidth && bounds.top >= 0 && bounds.bottom <= innerHeight,
      badgeInside: !badgeBounds || badgeBounds.left >= bounds.left && badgeBounds.right <= bounds.right };
  });
  assert(!result.overflow && !result.clipped && result.onScreen && result.badgeInside, name + ': toolbar fits');
  assert(result.triggerSize >= 14 && (result.badgeSize === null || result.badgeSize >= 12));
  geometry.push({ name, ...result });
  await page.screenshot({ path: join(output, name + '.png') });
}
let releaseRead;
try {
  await open(dirty); await layout('remarks-dirty-wide');
  await trigger.focus(); assert.equal(await trigger.evaluate(node => node.matches(':focus-visible')), true);
  await page.keyboard.press('Enter'); await commit.locator('.commit-panel[open]').waitFor();
  await commit.getByRole('button', { name: 'Закрыть', exact: true }).focus();
  await page.keyboard.press('Escape'); await commit.locator('.commit-panel:not([open])').waitFor();
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } });
  await page.waitForFunction(() => innerWidth < 650); await layout('remarks-dirty-narrow');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  await page.waitForFunction(() => innerWidth > 650);
  await open(clean); await layout('remarks-clean-wide');
  const pattern = url => url.pathname === `/api/plugins/git-commit/projects/${clean.project.id}/state`;
  let started;
  const reading = new Promise(resolve => started = resolve), gate = new Promise(resolve => releaseRead = resolve);
  await page.route(pattern, async route => { started(); await gate; await route.continue(); });
  await page.reload({ waitUntil: 'commit' }); await reading; await trigger.waitFor();
  assert.equal(await badge.count(), 0, 'A delayed first read is not a confirmed zero.');
  await trigger.getByRole('status', { name: 'Подготовка коммита' }).waitFor();
  assert(await page.getByRole('button', { name: 'Изменения', exact: true }).isEnabled());
  releaseRead(); await page.waitForFunction(() => { const widget = document.querySelector('tg-git-commit'); return widget?.state && !widget.loading && !widget.stale; });
  await page.unroute(pattern);
  await page.route(pattern, route => route.fulfill({ status: 503, json: { error: 'Controlled read-only commit-state failure' } }));
  await page.reload({ waitUntil: 'commit' }); await trigger.waitFor();
  await trigger.getByText('Требует внимания', { exact: true }).waitFor();
  assert.equal(await badge.count(), 0, 'A failed read must not claim a clean tree.');
  await noGlobalDirtyLabel(); await page.unroute(pattern);
  const statusPattern = url => url.pathname === `/api/projects/${clean.project.id}/git/status`;
  await page.route(statusPattern, async route => {
    const response = await route.fetch(), status = await response.json();
    await route.fulfill({ response, json: { ...status, hasConflicts: true, operation: 'Rebase', ahead: null, behind: null } });
  });
  await open(clean);
  await page.getByText('Есть конфликты', { exact: true }).waitFor();
  await page.getByText('Git-операция: Rebase', { exact: true }).waitFor();
  await page.unroute(statusPattern);
  await open(dirty); await layout('remarks-final-wide');
  await page.locator('.worktree-toolbar').screenshot({ path: join(output, 'commit-indicator-toolbar.png') });
  assert.deepEqual(errors, []);
  assert(blockedWrites.every(path => path === `/api/plugins/gitlab-comments/projects/${clean.project.id}/subscriptions`), 'Only unrelated automatic GitLab subscriptions may be attempted; the test blocks them too.');
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, observations, geometry, errors, blockedWrites, failedReads,
    checked: ['real dirty/clean worktrees', 'read-only', 'keyboard open/close', 'wide/narrow', 'delayed first read', 'failed read and recovery', 'conflict/operation warnings with controlled status response'],
    notChecked: ['commit/push execution', 'real Git conflicts'] }, null, 2));
  console.log(`PASS commit indicator; screenshots and result: ${output}`);
} catch (error) {
  await page.screenshot({ path: join(output, 'failure.png') }).catch(() => {});
  await writeFile(join(output, 'failure.json'), JSON.stringify({ message: error.message, errors, blockedWrites, failedReads, observations, geometry }, null, 2));
  throw error;
} finally { releaseRead?.(); await page.unrouteAll({ behavior: 'ignoreErrors' }); await browser.close(); }
