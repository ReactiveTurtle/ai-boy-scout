import assert from 'node:assert/strict';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
const target = JSON.parse(await readFile('artifacts/gitlab-comments/installed/target.json', 'utf8'));
const output = resolve('artifacts/gitlab-comments/installed-search'); await mkdir(output, { recursive: true });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(60000);
const errors = [], writes = []; page.on('pageerror', error => errors.push(error.message));
await context.route('**/*', route => {
  const request = route.request(), url = new URL(request.url());
  if (url.origin !== new URL(base).origin) return route.abort();
  if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method()) &&
      !(request.method() === 'POST' && /^\/api\/plugins\/git-changes\/projects\/[0-9a-f-]+\/line-sources$/i.test(url.pathname))) {
    writes.push({ method: request.method(), path: url.pathname }); return route.abort();
  }
  return route.continue();
});
try {
  const catalog = await (await page.request.get(base + '/api/plugins')).json();
  const plugin = catalog.plugins.find(item => item.id === 'gitlab-comments'); assert.equal(plugin?.version, '1.9.0');
  const api = base + `/api/plugins/gitlab-comments/projects/${target.projectId}/`;
  const before = await (await page.request.get(api + 'worktree?' + new URLSearchParams({ directory: target.directory }))).json();
  assert(before.isCurrent, 'Installed read-only check needs its already-connected target; do not create or replace a user binding');
  const response = await page.request.get(api + 'merge-requests?' + new URLSearchParams({ directory: target.directory }), { timeout: 100000 });
  assert(response.ok(), await response.text()); const result = await response.json();
  assert.equal(result.branch, before.branch); assert(result.candidates.some(item => item.url === before.subscription.url), 'Real GitLab search did not find the existing branch MR');
  await page.goto(base + `/projects/${target.projectId}/worktree?` + new URLSearchParams({ directory: target.directory }));
  await page.getByRole('button', { name: 'GitLab review', exact: true }).click();
  const widget = page.locator('tg-gitlab-comments');
  await page.waitForFunction(() => { const v = document.querySelector('tg-gitlab-comments'); return v?.worktree?.isCurrent && !v.loading && !v.refreshing; });
  assert.equal(await widget.getByRole('button', { name: 'Найти MR ветки' }).count(), 0);
  await widget.getByRole('button', { name: 'Изменить MR', exact: true }).click();
  await widget.getByRole('textbox', { name: 'URL merge request', exact: true }).waitFor();
  await page.screenshot({ path: join(output, 'manual-fallback-wide.png') });
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 920 } });
  await page.waitForFunction(() => innerWidth < 650);
  assert(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1));
  await page.screenshot({ path: join(output, 'manual-fallback-narrow.png') });
  await widget.getByRole('button', { name: 'Отмена', exact: true }).click();
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } }); await page.waitForFunction(() => innerWidth > 1000);
  await page.screenshot({ path: join(output, 'current.png') });
  assert.deepEqual(errors, []); assert.deepEqual(writes, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, target, version: plugin.version, branch: result.branch, candidates: result.candidates.length,
    existingMrFound: true, bindingUnchanged: true, realGitLabReadOnly: true, errors, writes, automaticConnectionOnlyTestedInIsolatedFixture: true }, null, 2));
  console.log('PASS installed plugin: real GitLab exact-branch read-only search, preserved binding, Chrome wide/narrow manual fallback. ' + output);
} catch (error) { await page.screenshot({ path: join(output, 'failure.png') }); throw error; }
finally { await browser.close(); }
