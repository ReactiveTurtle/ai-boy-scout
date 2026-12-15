import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [projectId, originalId, directory, branch, head] = process.argv.slice(2); assert(projectId && originalId && directory && branch && head);
const base = (process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207').replace(/\/+$/, ''), output = resolve('artifacts/authorized-worktree-recovery', originalId); await mkdir(output, { recursive: true });
const response = await fetch(`${base}/api/plugins/git-worktrees/projects/${projectId}/creations/${originalId}`); assert(response.ok);
const status = await response.json(); assert.equal(status.receipt.state, 'Completed'); assert.equal(status.creation.branch, branch); assert.equal(status.creation.startCommit, head);
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] }); const writes = [], errors = [];
try {
  const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(90000);
  page.on('pageerror', error => errors.push(error.message));
  await context.route('**/*', route => { const request = route.request(), url = new URL(request.url());
    if (!['127.0.0.1', 'localhost', '[::1]'].includes(url.hostname)) return route.abort();
    if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) { writes.push(url.pathname); return route.abort(); }
    return route.continue(); });
  await page.goto(`${base}/projects/${projectId}`); await page.getByRole('searchbox', { name: 'Поиск worktree', exact: true }).fill(branch);
  const row = page.locator('.worktree-card').filter({ has: page.locator('.worktree-path').filter({ hasText: new RegExp('^' + directory.replace(/[.*+?^${}()|[\]\\]/g, '\\$&') + '$') }) });
  await row.waitFor(); const link = row.locator('a.open-worktree'); await link.waitFor(); assert.equal(new URL(await link.getAttribute('href'), base).searchParams.get('directory'), directory);
  assert.equal(await row.locator('.status-badge').filter({ hasText: 'Путь недоступен' }).count(), 0);
  await page.screenshot({ path: join(output, 'installed-recovered.png'), fullPage: true });
  await page.reload(); await row.waitFor(); await link.waitFor();
  assert.deepEqual(writes, []); assert.deepEqual(errors, []);
  await writeFile(join(output, 'browser-result.json'), JSON.stringify({ passed: true, projectId, originalId, directory, branch, head, status, writes, errors, reload: true, readOnly: true }, null, 2));
  console.log('PASS installed recovered worktree: exact branch/path, available Open action, confirmed original receipt, reload; API writes blocked. ' + output);
} finally { await browser.close(); }
