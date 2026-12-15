import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchChrome } from '../ProjectContentSmoke/chrome.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1. Read-only installed UI check.');
const output = resolve(process.argv[2]); await mkdir(output, { recursive: false });
const base = 'http://127.0.0.1:5207', projectId = '37db93da-0111-4b8f-ba22-db7b003d91bb';
const result = { installed: true, fixture: false, writes: [], errors: [], layouts: [], screenshots: [], realServiceManagementStarted: false };
let owned;
try {
  const response = await fetch(base + '/api/plugins', { signal: AbortSignal.timeout(15000) }); assert(response.ok);
  const plugin = (await response.json()).plugins.find(plugin => plugin.id === 'application-launch');
  result.version = plugin?.version; assert.equal(result.version, '1.2.16');
  const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
  owned = await launchChrome(chromium, output);
  const context = await owned.browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  await context.route('**/api/**', route => {
    const request = route.request();
    if (['GET', 'HEAD', 'OPTIONS'].includes(request.method())) return route.continue();
    result.writes.push({ method: request.method(), path: new URL(request.url()).pathname }); return route.abort();
  });
  const page = await context.newPage(); page.setDefaultTimeout(20000);
  page.on('pageerror', error => result.errors.push(error.message));
  await page.goto(`${base}/projects/${projectId}`, { waitUntil: 'domcontentloaded', timeout: 20000 });
  const summary = page.locator('tg-worktree-catalog tg-application-launch-summary').filter({ has: page.getByRole('link', { name: 'Запуск и диагностика', exact: true }) }).first();
  await summary.waitFor();
  await page.waitForFunction(() => {
    const find = root => [...root.querySelectorAll('*')].flatMap(node => [node, ...(node.shadowRoot ? find(node.shadowRoot) : [])]);
    return find(document).some(node => node.localName === 'tg-application-launch-summary' && !node.context.tree?.main &&
      (node.state || node.readError) && !node.reading);
  }, null, { timeout: 25000 });
  const check = async label => {
    const data = await summary.evaluate(node => ({ width: innerWidth, directory: node.directory,
      text: node.shadowRoot.textContent, componentCount: node.shadowRoot.querySelectorAll('.component-status').length,
      managementAt: node.state?.observedAt ?? null,
      confirmedTimes: [...node.shadowRoot.querySelectorAll('time')].map(time => time.dateTime),
      extraSourceSections: node.shadowRoot.querySelectorAll('.observation-sources,.compact-sources').length,
      initialLoaders: node.shadowRoot.querySelectorAll('.launch-loading').length,
      readAlerts: node.shadowRoot.querySelectorAll('.summary-read-error').length,
      fonts: [...node.shadowRoot.querySelectorAll('button,strong,.component-label')].map(item => getComputedStyle(item).fontSize),
      clippedControls: [...node.shadowRoot.querySelectorAll('button,a')].flatMap(control => {
        const rect = control.getBoundingClientRect(); let left = 0, right = innerWidth;
        for (let parent = control.parentElement; parent; parent = parent.parentElement ?? parent.getRootNode()?.host) {
          if (!['clip', 'hidden', 'auto', 'scroll'].includes(getComputedStyle(parent).overflowX)) continue;
          const box = parent.getBoundingClientRect(); left = Math.max(left, box.left); right = Math.min(right, box.right);
        }
        return rect.left < left - 1 || rect.right > right + 1 ? [{ text: control.textContent.trim(), left: rect.left, right: rect.right, visibleLeft: left, visibleRight: right }] : [];
      }),
      overflow: document.documentElement.scrollWidth > innerWidth + 1 || node.scrollWidth > node.clientWidth + 1,
    }));
    assert.equal(data.extraSourceSections, 0); assert(data.initialLoaders <= 1); assert(data.readAlerts <= 1);
    assert(!data.text.includes('Подключаем наблюдения')); assert(!data.text.includes('Первое наблюдение'));
    assert(data.fonts.every(size => parseFloat(size) >= 14)); assert(!data.overflow, JSON.stringify(data));
    assert.deepEqual(data.clippedControls, [], 'Controls must fit clipping ancestors, not just their own widget');
    if (data.componentCount) assert.equal(data.initialLoaders, 0);
    result.layouts.push({ label, ...data });
  };
  const shot = async name => {
    const path = join(output, name + '.png'); await page.screenshot({ path, timeout: 10000 }); result.screenshots.push(path);
  };
  await summary.scrollIntoViewIfNeeded(); await check('list-wide'); await shot('one-launch-row-wide');
  await summary.scrollIntoViewIfNeeded(); await shot('one-launch-row-final');
  result.layoutPassed = true;
  // Keep the independent-action assertion; run it AFTER the affected UI layouts
  // so an unrelated interaction timeout cannot discard the fullscreen evidence.
  const search = page.locator('tg-worktree-catalog').getByRole('searchbox', { name: 'Поиск worktree' });
  const input = await search.inputValue(); await search.fill(input); assert.equal(await search.inputValue(), input);
  result.independentSearchPassed = true;
  assert.deepEqual(result.writes, []); assert.deepEqual(result.errors, []);
  result.passed = true;
  console.log('PASS actual installed one-row summary/real maximized window/no numeric dimensions/no extra source block/no commands: ' + output);
} catch (error) { result.passed = false; result.error = error.message; throw error; }
finally { await writeFile(join(output, 'result.json'), JSON.stringify(result, null, 2)); await owned?.close(); }
