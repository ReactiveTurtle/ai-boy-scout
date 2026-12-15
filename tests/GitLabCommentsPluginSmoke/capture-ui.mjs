import assert from 'node:assert/strict';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
const target = JSON.parse(await readFile('artifacts/gitlab-comments/installed/target.json', 'utf8'));
const output = resolve('artifacts/gitlab-comments/ui-page-concept'); await mkdir(output, { recursive: true });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(45000);
const writes = [], errors = [];
page.on('pageerror', error => errors.push(error.message));
await context.route('**/*', route => {
  const request = route.request(), url = new URL(request.url());
  if (url.origin !== new URL(base).origin) return route.abort();
  if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) {
    const displayOnly = request.method() === 'POST' && /^\/api\/plugins\/git-changes\/projects\/[0-9a-f-]+\/line-sources$/i.test(url.pathname);
    if (!displayOnly) { writes.push({ method: request.method(), path: url.pathname }); return route.abort(); }
  }
  return route.continue();
});
try {
  await page.goto(base + `/projects/${target.projectId}/worktree?` + new URLSearchParams({ directory: target.directory }));
  await page.getByRole('button', { name: 'GitLab review', exact: true }).click();
  const widget = page.locator('tg-gitlab-comments');
  await page.waitForFunction(() => { const node = document.querySelector('tg-gitlab-comments'); return node?.subscriptions && !node.loading && !node.busy && !node.modelLoading; });
  await page.evaluate(() => { window.scrollTo(0, 0); for (const node of document.querySelectorAll('*')) if (node.scrollTop) node.scrollTop = 0; });
  await page.screenshot({ path: join(output, 'input.png') });
  assert.deepEqual(writes, [], 'Capture must not mutate user data'); assert.deepEqual(errors, []);
  await writeFile(join(output, 'capture.json'), JSON.stringify({ captured: true, target, writes, errors, screenshot: join(output, 'input.png') }, null, 2));
  console.log('Captured actual GitLab review UI without writes: ' + join(output, 'input.png'));
} finally { await browser.close(); }
