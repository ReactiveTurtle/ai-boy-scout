import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { execFileSync } from 'node:child_process';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
const projectId = process.env.TODOGRAPH_REVIEW_PROJECT_ID ?? '37db93da-0111-4b8f-ba22-db7b003d91bb';
const directory = process.env.TODOGRAPH_TREE_DIRECTORY ?? 'C:\\projects\\service-management\\.worktrees\\feature-TRAVELLINE-34760-display-weekly-prices-on-edit';
const output = resolve(process.env.TODOGRAPH_PLUGIN_INSTALLED_OUTPUT ?? 'artifacts/plugin-workflow/itr040-043-installed'); await mkdir(output, { recursive: true });
async function get(path) { const response = await fetch(base + path); assert(response.ok, `${path}: ${response.status}`); return response.json(); }
const query = new URLSearchParams({ directory }), commentsPath = `/api/projects/${projectId}/git/review/comments?${query}`;
const beforeComments = await get(commentsPath), parent = await get(`/api/plugins/git-changes/projects/${projectId}/parent?${query}`);
assert.equal(parent.state, 'Ready');
const file = parent.files.find(file => file.kind === 'Text' && !['Added', 'Deleted'].includes(file.status) && file.version?.kind === 'ContentFingerprint' && file.patch?.includes('@@'));
assert(file, 'A readable existing Parent file is required for the read-only context check');
const git = (...args) => execFileSync('git', ['--no-pager', '--no-optional-locks', '-c', 'core.fsmonitor=false', ...args], { cwd: directory, encoding: 'utf8', windowsHide: true }).trim();
const index = join(git('rev-parse', '--absolute-git-dir'), 'index');
const digest = bytes => createHash('sha256').update(bytes).digest('hex');
async function fingerprint() {
  const content = {};
  for (const path of [...new Set(parent.files.flatMap(file => [file.path, file.oldPath].filter(Boolean)))].sort()) {
    try { content[path] = digest(await readFile(join(directory, path))); }
    catch (error) { if (error.code !== 'ENOENT') throw error; content[path] = 'absent'; }
  }
  return { head: git('rev-parse', 'HEAD'), index: digest(await readFile(index)), refs: git('for-each-ref', '--format=%(refname)%00%(objectname)%00%(upstream)'), config: git('config', '--local', '--list'), status: git('status', '--porcelain=v1', '-z', '--untracked-files=all'), content };
}
const before = await fingerprint();
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(90000);
const errors = [], mutations = [], sourceReads = [], geometry = []; let groupReads = 0;
page.on('pageerror', error => errors.push(error.message));
page.on('request', request => { const path = new URL(request.url()).pathname; if (request.method() === 'GET' && /\/api\/plugins\/git-(changes|commit)\/projects\/[^/]+\/(state|parent)$/.test(path)) groupReads++; });
await context.route('**/*', route => {
  const request = route.request(), url = new URL(request.url());
  if (!['127.0.0.1', 'localhost', '[::1]'].includes(url.hostname)) return route.abort();
  if (request.method() === 'POST' && url.pathname === `/api/plugins/git-changes/projects/${projectId}/line-sources` && request.postDataJSON()?.directory.toLowerCase() === directory.toLowerCase()) { sourceReads.push(request.postDataJSON()); return route.continue(); }
  if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) { mutations.push(url.pathname); return route.abort(); }
  return route.continue();
});
try {
  await page.goto(`${base}/projects/${projectId}/worktree?${query}`);
  await page.getByRole('navigation', { name: 'Разделы рабочей копии', exact: true }).getByRole('button', { name: 'Изменения', exact: true }).click();
  const widget = page.locator('tg-git-changes');
  await page.waitForFunction(() => { const node = document.querySelector('tg-git-changes'); return node?.state && node.parentState?.state === 'Ready' && !node.loading && !node.parentLoading; });
  await widget.getByRole('button', { name: `Открыть Parent: ${file.path}`, exact: true }).click();
  const viewer = widget.locator('.file-viewer');
  const version = await widget.evaluate(node => node.currentFile().file.version.id), readsBefore = groupReads;
  let release, admitted;
  const gate = new Promise(resolve => release = resolve), captured = new Promise(resolve => admitted = resolve);
  const contextPattern = '**/api/plugins/git-changes/projects/*/context?*';
  await page.route(contextPattern, async route => { const response = await route.fetch(); assert(response.ok()); admitted(); await gate; await route.fulfill({ response }); });
  await viewer.getByRole('button', { name: `Подгрузить ещё 20 строк контекста файла ${file.path}`, exact: true }).first().click(); await captured;
  await viewer.getByRole('status', { name: 'Подгружаем контекст файла', exact: true }).waitFor();
  await page.screenshot({ path: join(output, 'installed-context-loading.png'), fullPage: true });
  release(); await page.waitForFunction(() => !Object.keys(document.querySelector('tg-git-changes')?.contextBusy ?? {}).length); await page.unroute(contextPattern);
  assert.equal(await widget.evaluate(node => node.contextFor(node.currentFile().file).contextLines), 23);
  assert.equal(await widget.evaluate(node => node.currentFile().file.version.id), version); assert.equal(groupReads, readsBefore);
  assert.equal(await viewer.locator('.context-error').count(), 0);
  await page.screenshot({ path: join(output, 'installed-context-expanded.png'), fullPage: true });
  await page.getByRole('navigation', { name: 'Разделы рабочей копии', exact: true }).getByRole('button', { name: /^Замечания/ }).click();
  await page.locator('.remark').first().waitFor();
  assert(beforeComments.items.some(comment => !comment.resolved), 'Existing open remarks are required; the test creates none');
  for (const comment of beforeComments.items.filter(comment => !comment.resolved)) {
    const card = page.locator(`.remark[data-comment-id="${comment.id}"]`);
    await card.getByRole('button', { name: 'Свернуть замечание', exact: true }).waitFor();
    const typography = await card.locator('.comment-text').evaluate(node => ({ size: getComputedStyle(node).fontSize, weight: getComputedStyle(node).fontWeight, whitespace: getComputedStyle(node).whiteSpace, clipped: node.scrollWidth > node.clientWidth + 1 }));
    assert.deepEqual(typography, { size: '16px', weight: '400', whitespace: 'pre-wrap', clipped: false });
  }
  await page.waitForFunction(() => !document.querySelector('.remark .line-relevance [role="status"]'));
  const card = page.locator('.remark').filter({ has: page.locator('.reply app-markdown') }).first(); await card.waitFor();
  await card.getByRole('region', { name: 'Комментарий', exact: true }).waitFor();
  await card.getByRole('region', { name: 'Ответ ИИ', exact: true }).waitFor();
  const relevance = await page.locator('.remark .line-relevance').allTextContents();
  assert(relevance.every(text => /Строка актуальна|Строка неактуальна|Актуальность не проверена/.test(text)));
  async function layout(name, scale) {
    await card.evaluate(node => node.scrollIntoView({ block: 'start' }));
    const result = await card.evaluate(node => ({ overflow: document.documentElement.scrollWidth > innerWidth + 1,
      bodySize: getComputedStyle(node.querySelector('.comment-text')).fontSize,
      weight: getComputedStyle(node.querySelector('.comment-text')).fontWeight,
      comment: getComputedStyle(node.querySelector('.comment-origin')).backgroundColor,
      ai: getComputedStyle(node.querySelector('.reply')).backgroundColor,
      clipped: node.querySelector('.comment-text').scrollWidth > node.querySelector('.comment-text').clientWidth + 1 }));
    assert.equal(result.overflow, false); assert.equal(result.bodySize, `${16 * scale}px`); assert.equal(result.weight, '400'); assert.notEqual(result.comment, result.ai); assert.equal(result.clipped, false); geometry.push({ name, ...result });
    await page.screenshot({ path: join(output, `installed-comments-${name}.png`), fullPage: false });
  }
  await layout('wide', 1); await page.evaluate(() => document.documentElement.style.fontSize = '125%'); await layout('125', 1.25); await page.evaluate(() => document.documentElement.style.fontSize = '');
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } }); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } });
  await page.waitForFunction(() => innerWidth <= 650); await layout('narrow', 1);
  assert.deepEqual(errors, []); assert.deepEqual(mutations, []); assert.deepEqual(await fingerprint(), before);
  const afterComments = await get(commentsPath);
  assert.equal(afterComments.totalCount, beforeComments.totalCount); assert.equal(afterComments.openCount, beforeComments.openCount);
  assert.deepEqual(afterComments.items, beforeComments.items);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, base, projectId, directory, contextFile: file.path, contextLines: 23, canonicalVersionStable: true,
    unresolvedExpanded: true, ordinaryHumanText: true, distinctCommentAndAi: true, relevance, geometry, sourceReads: sourceReads.length, mutations, errors, gitUnchanged: true, historyUnchanged: true,
    notChecked: 'No user comment save/reply/reject/accept, code edits, live LLM or system clipboard read/paste; these are not authorized by this read-only installed scenario.' }, null, 2));
  console.log('PASS installed read-only context + unresolved comments + ordinary text + separate AI response + relevance, wide/narrow/125%; no API writes, native Git/content/history unchanged. ' + output);
} catch (error) { await page.screenshot({ path: join(output, 'installed-review-failure.png'), fullPage: true }).catch(() => {}); throw error; }
finally { await browser.close(); }
