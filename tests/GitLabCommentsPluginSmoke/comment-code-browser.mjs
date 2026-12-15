import assert from 'node:assert/strict';
import { writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [base, projectId, folder] = process.argv.slice(2), output = resolve(folder);
assert(output.includes(join('artifacts', 'gitlab-comments')));
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(60000);
const errors = [], checks = []; page.on('pageerror', error => errors.push(error.message));
await context.route('**/*', route => new URL(route.request().url()).origin === new URL(base).origin ? route.continue() : route.abort());
const widget = page.locator('tg-gitlab-comments'), thread = widget.getByRole('article', { name: 'Обсуждение d-1', exact: true });
const source = thread.getByRole('region', { name: 'Исходный код комментария 1', exact: true });
const stats = async () => (await page.request.get(base + '/fixture/independent-stats')).json();
async function capture(name) {
  await thread.scrollIntoViewIfNeeded();
  const layout = await source.evaluate(node => ({ overflow: document.documentElement.scrollWidth > innerWidth + 1, codeSize: parseFloat(getComputedStyle(node.querySelector('code')).fontSize),
    selected: [...node.querySelectorAll('[data-highlight="true"]')].map(line => line.dataset.originalLine) }));
  layout.bounds = await thread.evaluate(node => {
    const box = node.getBoundingClientRect();
    return { left: box.left, right: box.right, viewport: innerWidth, clipped: [...node.querySelectorAll('.comment-code, .discussion-heading > *, .thread-actions > *')]
      .filter(el => el.getClientRects().length && (el.getBoundingClientRect().right > Math.min(box.right, innerWidth) + 1 || el.getBoundingClientRect().left < Math.max(box.left, 0) - 1))
      .map(el => ({ class: el.className, text: el.textContent.slice(0, 100), left: el.getBoundingClientRect().left, right: el.getBoundingClientRect().right })) };
  });
  await writeFile(join(output, name + '-layout.json'), JSON.stringify(layout, null, 2));
  assert.deepEqual(layout.bounds.clipped, [], 'Card content must fit inside the card and viewport');
  assert.equal(layout.overflow, false); assert(layout.codeSize >= 14); checks.push({ name, ...layout });
  await thread.screenshot({ path: join(output, name + '.png') });
}
try {
  await page.goto(base);
  await source.locator('[data-original-line="12"][data-highlight="true"] code').getByText('return value;', { exact: true }).waitFor();
  const before = await stats(); assert.equal(await source.getAttribute('data-code-revision'), '2'.repeat(40));
  assert((await source.locator('a').getAttribute('href')).includes('/-/blob/' + '2'.repeat(40)));
  assert.equal(await source.locator('img,script').count(), 0); assert.equal(await page.evaluate(() => globalThis.codeInjected), undefined);
  const keyword = source.locator('[data-original-line="12"] code .hljs-keyword').filter({ hasText: /^return$/ });
  assert.equal(await keyword.innerText(), 'return');
  const color = await keyword.evaluate(node => ({ token: getComputedStyle(node).color, base: getComputedStyle(node.parentElement).color }));
  assert.notEqual(color.token, color.base, 'Syntax token must have visible color, not only a CSS class');
  assert(await source.locator('[data-original-line="13"] .hljs-comment').count(), 'Comment syntax token missing');
  await capture('comment-source-new-wide');
  await page.request.post(base + '/fixture/local-edit');
  await page.waitForFunction(() => document.querySelector('tg-gitlab-comments')?.subscriptions?.[0]?.codeContexts?.['d-1']?.snapshot?.anchors?.[0]?.working?.state === 'Changed', null, { polling: 250 });
  assert.equal(await source.locator('[data-original-line="12"] code').innerText(), 'return value;');
  const second = widget.getByRole('article', { name: 'Обсуждение d-2', exact: true });
  assert.equal(await second.getAttribute('data-collapsed'), 'true'); assert.equal(await second.locator('.comment-code').count(), 0);
  await page.request.post(base + '/fixture/original-old-side');
  await widget.getByRole('button', { name: 'Обновить из GitLab', exact: true }).click();
  await source.locator('[data-original-line="10"][data-highlight="true"] code').getByText('OriginalOldLine10();', { exact: true }).waitFor();
  assert.equal(await source.getAttribute('data-code-revision'), '1'.repeat(40)); assert((await source.locator('a').getAttribute('href')).includes('/src/old.cs#L10'));
  await capture('comment-source-old-wide');
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } }); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 920 } });
  await page.waitForFunction(() => innerWidth < 650, null, { polling: 250 }); await capture('comment-source-old-narrow');
  await page.reload(); await source.locator('[data-original-line="10"][data-highlight="true"] code').getByText('OriginalOldLine10();', { exact: true }).waitFor();
  const after = await stats(); assert.equal(after.creates, before.creates); assert.equal(after.prompts, before.prompts); assert.equal(after.resolutionWrites, 0); assert.equal(after.replyWrites, 0);
  assert.deepEqual(errors, []); await writeFile(join(output, 'comment-source-browser-result.json'), JSON.stringify({ passed: true, checks, errors, originalNewAndOld: true, notCurrentWorking: true,
    exactBlobRevision: true, escapedCode: true, compactResolved: true, reload: true, noAiLaunchOrGitLabWrite: true }, null, 2));
  console.log('PASS visible Chrome original code: exact new/head and old/base lines, local edit no substitution, safe HTML, compact resolved, reload and wide/narrow. ' + output);
} catch (error) { await page.screenshot({ path: join(output, 'comment-source-failure.png') }); throw error; }
finally { await browser.close(); }
