import assert from 'node:assert/strict';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { checkInstalledIdentity } from './installed-identity.mjs';
import { originalCommentCode } from '../../src/Plugins/GitLabComments/Web/discussion-context.mjs';
import { checkInstalledRemarks } from './installed-remarks-check.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
const target = JSON.parse(await readFile(resolve('artifacts/gitlab-comments/installed/target.json'), 'utf8'));
const output = resolve('artifacts/gitlab-comments/installed-compact'); await mkdir(output, { recursive: true });
await checkInstalledIdentity(base, output, { uiOnly: process.argv.includes('--ui-only') });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(60000);
const errors = [], blockedWrites = [], readOnlyPosts = [], checks = []; page.on('pageerror', error => errors.push(error.message));
await context.route('**/*', route => {
  const request = route.request(), url = new URL(request.url());
  if (url.origin !== new URL(base).origin) return route.abort();
  if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) {
    if (request.method() === 'POST' && /^\/api\/plugins\/git-changes\/projects\/[0-9a-f-]+\/line-sources$/i.test(url.pathname)) readOnlyPosts.push(url.pathname);
    else { blockedWrites.push({ path: url.pathname, method: request.method() }); return route.abort(); }
  }
  return route.continue();
});
const widget = page.locator('tg-gitlab-comments');
const settled = () => page.waitForFunction(() => { const node = document.querySelector('tg-gitlab-comments'); return node?.subscriptions?.length && !node.loading && !node.busy; }, null, { polling: 250 });
async function snapshot() {
  return widget.evaluate(node => ({ marks: node.subscriptions[0].marks, reviewIds: node.subscriptions[0].reviews.map(j => j.id), subscriptionId: node.subscriptions[0].id,
    directory: node.worktree.directory, discussionCount: node.subscriptions[0].snapshot.discussions.length }));
}
async function capture(name) {
  const geometry = await widget.evaluate(node => {
    const elements = [...node.shadowRoot.querySelectorAll('*')].filter(el => el.getClientRects().length);
    return { overflow: document.documentElement.scrollWidth > innerWidth + 1,
      clipped: elements.filter(el => el.matches('button,label,summary') && el.scrollWidth > el.clientWidth + 3).map(el => el.textContent.trim()),
      sizes: elements.filter(el => el.matches('button,input,textarea,select')).map(el => ({ tag: el.tagName, size: parseFloat(getComputedStyle(el).fontSize) })) };
  });
  assert(!geometry.overflow); assert.deepEqual(geometry.clipped, []); assert(geometry.sizes.every(({ tag, size }) => size >= (tag === 'BUTTON' ? 14 : 16)));
  checks.push({ name, ...geometry }); await page.screenshot({ path: join(output, name + '.png') });
}
try {
  await page.goto(base + `/projects/${target.projectId}/worktree?` + new URLSearchParams({ directory: target.directory }));
  await page.getByRole('button', { name: 'GitLab review', exact: true }).click(); await settled();
  const before = await snapshot(); assert.equal(before.directory.toLowerCase(), target.directory.toLowerCase());
  assert.equal(await widget.locator('.local-mark select').count(), 0);
  assert.equal(await widget.locator('article.discussion .code-context:visible').count(), 0, 'Routine code context is not hidden');
  const thread = widget.locator('.mr-section > article.discussion').first();
  assert.match(await thread.locator('.gitlab-thread-state').innerText(), /^GitLab: (открыто|закрыто|обычный комментарий)$/);
  await thread.locator('.comment-relevance').waitFor();
  await thread.scrollIntoViewIfNeeded(); await capture('installed-compact-wide');
  const expandResolved = thread.getByRole('button', { name: /^Развернуть решённое обсуждение / });
  if (await expandResolved.count()) await expandResolved.click();
  const source = thread.locator('.comment-code').first();
  await source.locator('code').first().waitFor();
  const discussionId = (await thread.getAttribute('aria-label')).replace(/^Обсуждение /, '');
  const noteId = Number((await source.getAttribute('aria-label')).replace(/^Исходный код комментария /, ''));
  const original = await widget.evaluate((node, { discussionId, noteId }) => {
    const item = node.subscriptions[0], discussion = item.snapshot.discussions.find(entry => entry.id === discussionId), note = discussion.notes.find(note => note.id === noteId);
    return { item, discussion, note };
  }, { discussionId, noteId });
  const expected = originalCommentCode(original.item, original.discussion, original.note);
  assert(expected.lines?.length, 'Installed original snapshot must contain the exact comment source');
  assert.equal(await source.getAttribute('data-code-revision'), expected.revision);
  assert.equal(await source.locator('code').count(), expected.lines.length);
  for (const line of expected.lines) {
    const rendered = source.locator(`[data-original-line="${line.number}"]`);
    assert.equal(await rendered.locator('code').textContent(), line.text);
    assert.equal(await rendered.getAttribute('data-highlight'), String(line.selected));
  }
  assert((await source.locator('a').getAttribute('href')).includes(`/-/blob/${expected.revision}/`));
  if (process.argv.includes('--syntax')) {
    const syntaxColors = await source.locator('code').evaluateAll(nodes => nodes.flatMap(code => [...code.querySelectorAll('span[class*="hljs-"]')]
      .map(token => ({ color: getComputedStyle(token).color, base: getComputedStyle(code).color }))));
    assert(syntaxColors.some(token => token.color !== token.base), 'Installed original code must have visible syntax colors');
  }
  await thread.scrollIntoViewIfNeeded(); await capture('installed-comment-source-wide');
  await thread.locator('details.thread-details > summary').click();
  assert.equal(await thread.locator('.code-context').count(), 0);
  await thread.locator('details.code-evidence > summary').click();
  await thread.getByRole('button', { name: 'Обновить исходные данные', exact: true }).waitFor();
  await capture('installed-compact-details-wide');
  await thread.locator('details.thread-details > summary').click();
  assert.equal(await thread.locator('.analysis-summary, details.analysis-full').count(), 0);
  if (await thread.locator('.analysis-thread > .analysis-turn .review-reply').count()) {
    await thread.locator('.analysis-thread > .analysis-turn .review-reply').waitFor({ state: 'visible' });
    await capture('installed-compact-full-analysis-wide');
  }
  await widget.getByRole('region', { name: 'Настройка review', exact: true }).waitFor();
  await widget.getByRole('combobox', { name: 'Модель разбора', exact: true }).waitFor();
  assert(await widget.getByRole('button', { name: 'Массовый разбор', exact: true }).isVisible());
  assert(await widget.getByRole('combobox', { name: /^Редакция MR / }).first().isVisible());
  assert.equal(await widget.locator('[data-mr-settings],details[data-review-settings],details[data-batch-settings]').count(), 0);
  const controls = widget.getByRole('region', { name: 'Управление разбором MR', exact: true });
  await controls.scrollIntoViewIfNeeded(); await capture('installed-visible-controls-wide');
  await widget.getByRole('button', { name: 'Массовый разбор', exact: true }).click();
  const batch = widget.getByRole('region', { name: 'Массовый разбор MR', exact: true });
  await batch.getByRole('button', { name: 'Посмотреть состав', exact: true }).waitFor();
  await batch.scrollIntoViewIfNeeded(); await capture('installed-batch-preparation-wide');
  const closeBatch = batch.getByRole('button', { name: 'Закрыть подготовку', exact: true });
  if (await closeBatch.count()) await closeBatch.click();
  await capture('installed-compact-settings-wide');
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } }); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 920 } });
  await page.waitForFunction(() => innerWidth < 650); await thread.scrollIntoViewIfNeeded(); await capture('installed-compact-narrow');
  await controls.scrollIntoViewIfNeeded(); await capture('installed-visible-controls-narrow');
  await source.evaluate(node => node.scrollIntoView({ block: 'center' })); await capture('installed-comment-source-narrow');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } }); await page.waitForFunction(() => innerWidth > 1000);
  await source.evaluate(node => node.scrollIntoView({ block: 'center' })); await capture('installed-compact-final');
  const resolvedRow = widget.locator('article.discussion[data-collapsed="true"]').first();
  if (await resolvedRow.count()) { await resolvedRow.scrollIntoViewIfNeeded(); await capture('installed-compact-resolved-list'); }
  const after = await snapshot(); assert.deepEqual(after.marks, before.marks); assert.deepEqual(after.reviewIds, before.reviewIds);
  const remarksCheck = await checkInstalledRemarks(page, output); await settled();
  await controls.scrollIntoViewIfNeeded(); await capture('installed-visible-controls-final');
  assert.deepEqual(blockedWrites, []); assert.deepEqual(errors, []);
  await writeFile(join(output, 'compact-installed-result.json'), JSON.stringify({ passed: true, target, before, after, checks, blockedWrites, readOnlyPosts, errors,
    noNativeDispatch: true, noGitLabMutations: true, noLocalMarksChanged: true, compactDetails: true,
    originalCommentCode: { side: expected.side, path: expected.path, revision: expected.revision, start: expected.start, end: expected.end, lineCount: expected.lines.length },
    syntaxHighlighting: process.argv.includes('--syntax'), visibleModelBatchAndEdition: true, remarksCheck,
    identityMode: process.argv.includes('--ui-only') ? 'UI-only-on-installed-host' : 'current-compiled-backend-and-UI',
    backgroundRefreshBannerAbsent: await widget.getByRole('status', { name: 'Обновление обсуждений', exact: true }).count() === 0 }, null, 2));
  console.log('PASS installed compact real MR UI: local buttons, no status select, hidden code/technical details, wide/narrow; no writes or AI launch. ' + output);
} catch (error) { await page.screenshot({ path: join(output, 'compact-installed-failure.png') }); await writeFile(join(output, 'compact-installed-failure.json'), JSON.stringify({ error: error.message, errors, blockedWrites }, null, 2)); throw error; }
finally { await browser.close(); }
