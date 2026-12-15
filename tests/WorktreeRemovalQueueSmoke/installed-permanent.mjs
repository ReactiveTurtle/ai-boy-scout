import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchChrome } from '../ProjectContentSmoke/chrome.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
const projectId = '37db93da-0111-4b8f-ba22-db7b003d91bb', requestId = 'f0f84b3f-6611-4c41-8e67-fd29ce60794d';
const output = resolve(process.argv[2]); await mkdir(output, { recursive: false });
async function get(path) { const response = await fetch(base + path, { signal: AbortSignal.timeout(15000) }); assert(response.ok, `${path}: ${response.status}`); return response.json(); }
const plugins = await get('/api/plugins');
assert.equal(plugins.plugins.find(plugin => plugin.id === 'git-worktrees')?.version, '2.0.12');
const queuePath = `/api/plugins/git-worktrees/projects/${projectId}/removal-queue`;
const before = (await get(queuePath)).items.find(job => job.requestId === requestId);
assert(before?.state === 'AwaitingDecision', 'Never resume or fabricate a user decision for UI verification.');
const preserved = job => ({ requestId: job.requestId, directory: job.directory, branch: job.branch, state: job.state,
  decisionId: job.archive?.decisionId, mutationId: job.archive?.mutationId, archives: job.archive?.archives.map(file => ({ id: file.id, path: file.path, keepUntil: file.keepUntil })) });
const result = { browserPassed: false, writes: [], errors: [], geometry: [], requestId, directory: before.directory };
let chrome;
try {
  const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs')));
  chrome = await launchChrome(chromium, output);
  const context = await chrome.browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(20000);
  page.on('pageerror', error => result.errors.push(error.message));
  await context.route('**/*', route => {
    const request = route.request(), url = new URL(request.url());
    if (url.origin !== new URL(base).origin) return route.abort();
    if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) { result.writes.push(url.pathname); return route.abort(); }
    return route.continue();
  });
  const row = page.locator(`.worktree-card[data-tree=${JSON.stringify(before.directory)}]`);
  const widget = row.locator('tg-worktree-remove'), decision = widget.getByRole('region', { name: 'Решение об удалении worktree' });
  async function snapshot(name) {
    const button = decision.getByRole('button', { name: 'Удалить навсегда', exact: true }); await button.waitFor();
    assert(await button.isEnabled());
    assert.equal(await decision.getByText('Повторить после исправления', { exact: true }).count(), 0);
    assert.equal(await decision.locator('tg-worktree-directory-users').count(), 0);
    const geometry = await decision.evaluate(element => ({ width: innerWidth, height: element.getBoundingClientRect().height,
      overflow: document.documentElement.scrollWidth > innerWidth + 1 || element.scrollWidth > element.clientWidth + 2,
      controls: [...element.querySelectorAll('button')].map(button => ({ text: button.textContent, size: parseFloat(getComputedStyle(button).fontSize), clipped: button.scrollWidth > button.clientWidth + 2 })) }));
    assert(!geometry.overflow && geometry.controls.every(control => control.size >= 14 && !control.clipped), JSON.stringify(geometry));
    await button.focus(); assert(await button.evaluate(element => element.getRootNode().activeElement === element && getComputedStyle(element).outlineStyle !== 'none'));
    await decision.scrollIntoViewIfNeeded();
    await page.screenshot({ path: join(output, name + '.png'), fullPage: true, timeout: 20000 });
    result.geometry.push({ name, ...geometry });
  }
  await page.goto(`${base}/projects/${projectId}`, { waitUntil: 'domcontentloaded' });
  await snapshot('installed-permanent-wide');
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 940 } });
  await page.waitForFunction(() => innerWidth < 650); await snapshot('installed-permanent-narrow');
  await page.evaluate(() => document.documentElement.style.fontSize = '125%'); await snapshot('installed-permanent-narrow-125');
  await page.evaluate(() => document.documentElement.style.fontSize = '');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  await page.reload({ waitUntil: 'domcontentloaded' }); await snapshot('installed-permanent-final');
  assert.deepEqual(preserved((await get(queuePath)).items.find(job => job.requestId === requestId)), preserved(before));
  assert.deepEqual(result.errors, []); assert.deepEqual(result.writes, []); result.browserPassed = true;
  console.log('PASS installed permanent-removal UI read-only: same untouched legacy decision, one action, compact historical reason, wide/narrow/125%/reload/keyboard; no writes.');
} catch (error) { result.error = error.message; throw error; }
finally { await writeFile(join(output, 'result.json'), JSON.stringify(result, null, 2)); await chrome?.close(); }
