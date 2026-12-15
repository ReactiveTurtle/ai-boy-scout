import assert from 'node:assert/strict';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207', baseline = process.argv.includes('--baseline');
const target = JSON.parse(await readFile('artifacts/gitlab-comments/installed/target.json', 'utf8'));
const output = resolve('artifacts/gitlab-comments/responsiveness-' + Date.now()); await mkdir(output, { recursive: true });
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
await page.addInitScript(() => {
  window.reviewLongTasks = [];
  new PerformanceObserver(list => window.reviewLongTasks.push(...list.getEntries().map(entry => ({ start: entry.startTime, duration: entry.duration })))).observe({ type: 'longtask', buffered: true });
});
const widget = page.locator('tg-gitlab-comments');
const settled = () => page.waitForFunction(() => { const host = document.querySelector('tg-gitlab-comments'); return host?.subscriptions && !host.loading && !host.refreshing && !host.connectionLoading && !host.analysis?.loading && !host.busy; });
async function controls() {
  return widget.evaluate(host => {
    const buttons = [...host.shadowRoot.querySelectorAll('.discussion > .thread-actions button')];
    return { loading: host.loading, refreshing: host.refreshing ?? false, busy: host.busy, discussions: host.subscriptions?.[0]?.snapshot?.discussions.length,
      controls: buttons.length, disabled: buttons.filter(button => button.disabled).length,
      replies: buttons.filter(button => button.id.startsWith('reply-toggle-')).map(button => ({ disabled: button.disabled })) };
  });
}
let release;
try {
  const opened = performance.now();
  await page.goto(base + `/projects/${target.projectId}/worktree?` + new URLSearchParams({ directory: target.directory }));
  await page.getByRole('button', { name: 'GitLab review', exact: true }).click(); await settled();
  await widget.evaluate(host => clearInterval(host.timer)); // Deterministic call of the same polling path below.
  const initial = await controls(), initialMilliseconds = performance.now() - opened;
  assert(initial.discussions > 1 && initial.replies.length > 1, 'Need actual multiple-thread review UI');
  const refreshStart = performance.now(); await widget.evaluate(host => host.load()); await settled();
  const actualRefreshMilliseconds = performance.now() - refreshStart;
  let entered; const intercepted = new Promise(resolve => entered = resolve), hold = new Promise(resolve => release = resolve);
  await context.route('**/api/plugins/gitlab-comments/projects/*/worktree?*', async route => { entered(); await hold; await route.continue(); }, { times: 1 });
  const refreshing = widget.evaluate(host => host.load()); await intercepted;
  const during = await controls();
  await page.screenshot({ path: join(output, 'projection-read.png') });
  if (baseline) assert(during.replies.every(button => button.disabled), 'Baseline must reproduce global read blocking');
  else {
    assert(during.replies.every(button => !button.disabled), 'A projection read must not disable unrelated reply toggles');
    await widget.getByRole('status', { name: 'Обновление обсуждений', exact: true }).waitFor();
    await widget.getByRole('button', { name: 'Ответить', exact: true }).first().click();
  }
  release(); await refreshing; await settled();
  const after = await controls();
  await widget.locator('.workspace').evaluate(node => node.scrollIntoView({ block: 'start' }));
  await page.screenshot({ path: join(output, 'projection-ready-wide.png') });
  if (!baseline) {
    const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 920 } });
    await page.waitForFunction(() => innerWidth < 650);
    const first = widget.locator('.discussion').first(); await first.scrollIntoViewIfNeeded();
    assert(await first.getByRole('button', { name: 'Ответить', exact: true }).isEnabled());
    await page.screenshot({ path: join(output, 'projection-ready-narrow.png') });
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  }
  const timings = await widget.evaluate(host => ({ longTasks: window.reviewLongTasks,
    projectionRequests: performance.getEntriesByType('resource').filter(entry => entry.name.includes('/api/plugins/gitlab-comments/') && entry.name.includes('/worktree?'))
      .map(entry => ({ duration: entry.duration, encodedBodySize: entry.encodedBodySize, decodedBodySize: entry.decodedBodySize })),
    renderedElements: host.shadowRoot.querySelectorAll('*').length }));
  assert.deepEqual(writes, []); assert.deepEqual(errors, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ baseline, initialMilliseconds, actualRefreshMilliseconds, initial, during, after, timings, writes, errors }, null, 2));
  console.log((baseline ? 'REPRODUCED' : 'PASS') + ' readonly installed projection interaction; measured actual refresh separately from controlled held GET. ' + output);
} catch (error) { release?.(); await page.screenshot({ path: join(output, 'failure.png') }); throw error; }
finally { await browser.close(); }
