import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const base = 'http://127.0.0.1:5207';
const projectId = '37db93da-0111-4b8f-ba22-db7b003d91bb';
const jobId = '5db364e1-485f-4958-be6b-8a5ab92c301b';
const target = 'C:\\projects\\service-management-worktrees\\feature-TRAVELLINE-34983-fix-service-wizard-native-tooltips';
const output = resolve('artifacts/worktree-locking-processes/completed-removal-ui-c47a8d');
await mkdir(output, { recursive: true });
async function get(path) { const response = await fetch(base + path); assert(response.ok); return response.json(); }
const before = (await get(`/api/plugins/git-worktrees/projects/${projectId}/removal-queue`)).items.find(job => job.requestId === jobId);
assert.equal(before.state, 'Completed', 'Only inspect the separately approved completed operation. Never retry/create a removal.');
const catalog = await get(`/api/projects/${projectId}/git/worktrees?details=true`);
const same = value => value.replaceAll('\\', '/').toLowerCase() === target.replaceAll('\\', '/').toLowerCase();
assert(!catalog.worktrees.some(row => same(row.path)));
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null });
const page = await context.newPage(); page.setDefaultTimeout(45000);
const writes = [], errors = [];
page.on('pageerror', error => errors.push(error.message));
await context.route('**/*', route => {
  const request = route.request(), url = new URL(request.url());
  if (url.origin !== base) return route.abort();
  if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) {
    writes.push({ method: request.method(), path: url.pathname }); return route.abort();
  }
  return route.continue();
});
try {
  await page.goto(`${base}/projects/${projectId}`);
  const widget = page.locator('tg-worktree-removal-queue');
  await widget.getByRole('button', { name: 'Очередь удаления', exact: true }).click();
  const row = widget.locator(`[data-request-id="${jobId}"]`);
  await row.getByText('Удалено', { exact: true }).waitFor();
  await row.scrollIntoViewIfNeeded();
  assert.equal(await page.locator('.worktree-card .worktree-path').filter({ hasText: 'feature-TRAVELLINE-34983-fix-service-wizard-native-tooltips' }).count(), 0);
  await page.screenshot({ path: join(output, 'completed-wide.png'), fullPage: true });
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 940 } });
  await page.waitForFunction(() => innerWidth < 650);
  await row.scrollIntoViewIfNeeded();
  await page.screenshot({ path: join(output, 'completed-narrow.png'), fullPage: true });
  assert.deepEqual(writes, []); assert.deepEqual(errors, []);
  const after = (await get(`/api/plugins/git-worktrees/projects/${projectId}/removal-queue`)).items.find(job => job.requestId === jobId);
  assert.equal(after.state, 'Completed');
  assert.deepEqual(after.archive.archives.map(item => item.id), before.archive.archives.map(item => item.id));
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, jobId, readOnly: true, writes, errors, absentFromWorktreeList: true, historyState: after.state }, null, 2));
  console.log('PASS installed visible Chrome: removed worktree absent from repository; original queue history says Удалено; wide/narrow, no writes. ' + output);
} catch (error) { await page.screenshot({ path: join(output, 'failure.png'), fullPage: true }); throw error; }
finally { await browser.close(); }
