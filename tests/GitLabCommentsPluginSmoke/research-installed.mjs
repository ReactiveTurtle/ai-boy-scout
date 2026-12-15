import assert from 'node:assert/strict';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { createHash } from 'node:crypto';
import { checkInstalledIdentity } from './installed-identity.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
const target = JSON.parse(await readFile('artifacts/gitlab-comments/installed/target.json', 'utf8'));
const output = resolve('artifacts/gitlab-comments/research-installed'); await mkdir(output, { recursive: true });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(60000);
const writes = [], errors = [], checks = []; page.on('pageerror', error => errors.push(error.message));
await context.route('**/*', route => {
  const request = route.request(), url = new URL(request.url());
  if (url.origin !== new URL(base).origin) return route.abort();
  if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) {
    if (!(request.method() === 'POST' && /^\/api\/plugins\/git-changes\/projects\/[0-9a-f-]+\/line-sources$/i.test(url.pathname))) {
      writes.push({ method: request.method(), path: url.pathname }); return route.abort();
    }
  }
  return route.continue();
});
try {
  const contribution = await checkInstalledIdentity(base, output);
  const hash = bytes => createHash('sha256').update(bytes).digest('hex');
  for (const name of ['SessionManagement', 'ModuleContracts']) {
    const source = name === 'ModuleContracts' ? 'Contracts' : name;
    assert.equal(hash(await readFile(`artifacts/todo-graph/${name}.dll`)), hash(await readFile(`src/Modules/${source}/bin/Release/net10.0/${name}.dll`)), `Installed ${name} is not the current compiled session boundary`);
  }
  const remarksSource = contribution.slot === 'worktree.remarks';
  let latest, selected;
  async function openAnswer() {
    await page.goto(base + `/projects/${target.projectId}/worktree?` + new URLSearchParams({ directory: target.directory, ...(remarksSource ? { tab: 'comments' } : {}) }));
    if (remarksSource) {
      await page.getByRole('navigation', { name: 'Разделы рабочей копии', exact: true }).getByRole('button', { name: /^Замечания/ }).click();
    } else await page.getByRole('button', { name: 'GitLab review', exact: true }).click();
    const widget = page.locator(contribution.element);
    await page.waitForFunction(element => { const node = document.querySelector(element); return node?.subscriptions && !node.loading && !node.busy && !node.modelLoading; }, contribution.element);
    if (remarksSource) {
      const next = await widget.evaluate(node => {
        const candidates = node.subscriptions.flatMap(item => item.snapshot.discussions.map(discussion => ({ item, discussion,
          job: item.reviews.filter(job => job.discussionId === discussion.id).at(-1) }))).filter(entry => entry.job?.reply);
        const entry = candidates.find(entry => entry.discussion.notes.some(note => note.body.includes('aroundClockRates'))) ?? candidates[0];
        return entry ? { key: entry.item.id + ':' + entry.discussion.id, reviewId: entry.job.id } : null;
      });
      assert(next, 'No completed answer in the current GitLab remarks source');
      if (selected) assert.deepEqual(next, selected, 'Reload changed the addressed analysis');
      selected = next;
      await page.getByRole('combobox', { name: 'Фильтр замечаний', exact: true }).selectOption('all');
      const card = page.locator(`.remarks .remark[data-comment-id="${selected.key}"]`);
      await card.getByRole('button', { name: 'Раскрыть замечание', exact: true }).click();
      latest = card.locator(`tg-gitlab-remark-panel .analysis-thread > .analysis-turn[data-review-id="${selected.reviewId}"]`);
    } else {
      const completed = widget.locator('.discussion').filter({ has: page.locator('.analysis-thread > .analysis-turn .review-reply') });
      const related = completed.filter({ hasText: 'aroundClockRates' });
      const thread = await related.count() ? related.first() : completed.first();
      latest = thread.locator('.analysis-thread > .analysis-turn').last();
    }
    await latest.locator('.review-reply').waitFor({ state: 'visible' });
    assert.equal(await page.locator('.analysis-summary, details.analysis-full').count(), 0, 'Reply is still hidden behind a short summary');
  }
  await openAnswer();
  async function capture(name) {
    await latest.scrollIntoViewIfNeeded();
    const geometry = await latest.evaluate(node => ({ replyText: node.querySelector('.review-reply')?.textContent,
      textSizes: [...node.querySelectorAll('.review-reply p, .review-reply li')].map(p => parseFloat(getComputedStyle(p).fontSize)),
      overflow: document.documentElement.scrollWidth > innerWidth + 1 }));
    assert(geometry.replyText?.length > 20); assert(geometry.textSizes.every(size => size >= 16)); assert.equal(geometry.overflow, false);
    checks.push({ name, ...geometry }); await page.screenshot({ path: join(output, name + '.png') });
  }
  await capture('direct-answer-wide');
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 920 } }); await page.waitForFunction(() => innerWidth < 650);
  await capture('direct-answer-narrow');
  await openAnswer();
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } }); await page.waitForFunction(() => innerWidth > 1000);
  await capture('current');
  assert.deepEqual(writes, []); assert.deepEqual(errors, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, target, contribution, selected, checks, writes, errors, noAiRunStarted: true }, null, 2));
  console.log('PASS actual installed direct answer, no short summary/disclosure, visible Chrome wide/narrow/reload; no AI/GitLab/user writes. ' + output);
} catch (error) { await page.screenshot({ path: join(output, 'failure.png') }); throw error; }
finally { await browser.close(); }
