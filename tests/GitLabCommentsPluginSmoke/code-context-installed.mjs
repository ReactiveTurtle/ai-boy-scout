import assert from 'node:assert/strict';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { checkInstalledIdentity } from './installed-identity.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207', output = resolve('artifacts/gitlab-comments/installed');
const target = JSON.parse(await readFile(join(output, 'target.json'), 'utf8')); await mkdir(output, { recursive: true });
await checkInstalledIdentity(base, output);
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(60000);
const forbiddenWrites = [], observations = [], errors = [], checks = [];
page.on('pageerror', error => errors.push(error.message));
await context.route('**/*', route => {
  const request = route.request(), url = new URL(request.url());
  if (url.origin !== new URL(base).origin) return route.abort();
  if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) {
    const lineRead = request.method() === 'POST' && /^\/api\/plugins\/git-changes\/projects\/[0-9a-f-]+\/line-sources$/i.test(url.pathname);
    const observation = request.method() === 'POST' && url.pathname.startsWith(`/api/plugins/gitlab-comments/projects/${target.projectId}/subscriptions/`) && url.pathname.endsWith('/code-context');
    if (observation) observations.push({ path: url.pathname, body: request.postDataJSON() });
    else if (!lineRead) { forbiddenWrites.push({ path: url.pathname, method: request.method() }); return route.abort(); }
  }
  return route.continue();
});
const widget = page.locator('tg-gitlab-comments');
const settled = () => page.waitForFunction(() => { const node = document.querySelector('tg-gitlab-comments'); return node?.subscriptions?.length && !node.busy && !node.loading; });
let region;
async function capture(name) {
  await region.scrollIntoViewIfNeeded();
  const result = await region.evaluate(node => ({ overflow: document.documentElement.scrollWidth > innerWidth + 1,
    clipped: [...node.querySelectorAll('button,summary')].filter(el => el.getClientRects().length && el.scrollWidth > el.clientWidth + 3).map(el => el.textContent.trim()),
    controls: [...node.querySelectorAll('button,summary')].filter(el => el.getClientRects().length).map(el => parseFloat(getComputedStyle(el).fontSize)) }));
  assert.equal(result.overflow, false); assert.deepEqual(result.clipped, []); assert(result.controls.every(size => size >= 14));
  checks.push({ name, ...result }); await page.screenshot({ path: join(output, name + '.png') }); await region.screenshot({ path: join(output, name + '-detail.png') });
}
try {
  await page.goto(base + `/projects/${target.projectId}/worktree?` + new URLSearchParams({ directory: target.directory }));
  await page.getByRole('button', { name: 'GitLab review', exact: true }).click(); await settled();
  const before = await widget.evaluate(node => ({ subscriptionId: node.subscriptions[0].id, marks: node.subscriptions[0].marks, reviews: node.subscriptions[0].reviews.map(job => job.id) }));
  const thread = widget.locator('.mr-section > article.discussion').first();
  const discussionId = (await thread.getAttribute('aria-label')).slice('Обсуждение '.length);
  region = thread.getByRole('region', { name: 'Актуальность кода ' + discussionId, exact: true });
  await region.getByRole('button', { name: 'Проверить код', exact: true }).press('Enter'); await settled();
  await region.getByText('Снимок от', { exact: false }).waitFor();
  assert.equal(await region.getByRole('alert').count(), 0, 'Actual code observation failed');
  const after = await widget.evaluate((node, discussionId) => ({ observation: node.subscriptions[0].codeContexts[discussionId], marks: node.subscriptions[0].marks,
    reviews: node.subscriptions[0].reviews.map(job => job.id), directory: node.worktree.directory }), discussionId);
  assert.deepEqual(after.marks, before.marks, 'Code inspection changed marks'); assert.deepEqual(after.reviews, before.reviews, 'Code inspection admitted a native review');
  assert.equal(after.observation.snapshot.discussionId, discussionId); assert.equal(after.directory.toLowerCase(), target.directory.toLowerCase());
  assert.equal(observations.length, 1); await capture('installed-code-context-wide');
  await region.getByText('Сравнить версии и ограничения', { exact: true }).click(); await capture('installed-code-context-details-wide');
  await region.getByText('Сравнить версии и ограничения', { exact: true }).click();
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } }); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 920 } });
  await page.waitForFunction(() => innerWidth < 650); await capture('installed-code-context-narrow');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } }); await page.waitForFunction(() => innerWidth > 1000);
  await thread.screenshot({ path: join(output, 'installed-code-context-final.png') });
  assert.deepEqual(forbiddenWrites, []); assert.deepEqual(errors, []);
  await writeFile(join(output, 'code-context-installed-result.json'), JSON.stringify({ passed: true, target, discussionId, checks, observations, forbiddenWrites, errors,
    preservedMarks: true, noNativeReview: true, observation: after.observation }, null, 2));
  console.log('PASS installed actual MR code-context inspection only, preserved marks/reviews, no GitLab mutations; ' + output);
} catch (error) {
  await page.screenshot({ path: join(output, 'code-context-installed-failure.png') });
  await writeFile(join(output, 'code-context-installed-failure.json'), JSON.stringify({ error: error.message, observations, forbiddenWrites, errors }, null, 2)); throw error;
} finally { await browser.close(); }
