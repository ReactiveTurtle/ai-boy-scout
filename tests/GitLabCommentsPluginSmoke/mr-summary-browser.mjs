import assert from 'node:assert/strict';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const source = process.argv.includes('--source'), base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
const target = JSON.parse(await readFile('artifacts/gitlab-comments/installed/target.json', 'utf8'));
const output = resolve('artifacts/gitlab-comments/mr-summary-' + (source ? 'source' : 'installed')); await mkdir(output, { recursive: true });
// Source mode replaces only this already-enabled plugin's UI asset in this browser.
// All project/plugin guards and real read-only API calls remain in the installed host.
const bundle = source ? await readFile('artifacts/plugin-ui/gitlab-comments/ui/main.js') : null;
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(45000);
const errors = [], writes = [], checks = []; let sourceLoaded = false;
page.on('pageerror', error => errors.push(error.message));
await context.route('**/*', route => {
  const request = route.request(), url = new URL(request.url());
  if (url.origin !== new URL(base).origin) return route.abort();
  if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method()) &&
      !(request.method() === 'POST' && /^\/api\/plugins\/git-changes\/projects\/[0-9a-f-]+\/line-sources$/i.test(url.pathname))) {
    writes.push({ method: request.method(), path: url.pathname }); return route.abort();
  }
  if (bundle && url.pathname === '/api/plugins/gitlab-comments/assets/ui/main.js') {
    sourceLoaded = true; return route.fulfill({ status: 200, contentType: 'text/javascript', body: bundle });
  }
  return route.continue();
});
const widget = page.locator('tg-gitlab-comments'), summary = widget.getByRole('group', { name: 'Сведения о MR', exact: true });
async function geometry(name) {
  await summary.scrollIntoViewIfNeeded();
  const result = await summary.evaluate(node => {
    const visible = [...node.querySelectorAll('*')].filter(n => n.getClientRects().length);
    const root = node.getRootNode(), toolbar = node.closest('.toolbar');
    return { overflow: document.documentElement.scrollWidth > innerWidth + 1 || node.scrollWidth > node.clientWidth + 2,
      background: getComputedStyle(node).backgroundColor,
      titleSize: parseFloat(getComputedStyle(node.querySelector('h3')).fontSize),
      metadataSizes: visible.filter(n => n.matches('code,.mr-state')).map(n => parseFloat(getComputedStyle(n).fontSize)),
      clipped: visible.filter(n => n.scrollWidth > n.clientWidth + 2).map(n => n.textContent.trim()),
      controlsVisible: !!root.querySelector('.review-controls')?.getClientRects().length,
      toolbarOverflow: toolbar.scrollWidth > toolbar.clientWidth + 2 };
  });
  assert.equal(result.overflow, false, name); assert.equal(result.toolbarOverflow, false, name);
  assert.equal(result.background, 'rgb(232, 247, 237)'); assert(result.titleSize >= 18);
  assert(result.metadataSizes.every(size => size >= 14)); assert.deepEqual(result.clipped, [], name); assert(result.controlsVisible);
  checks.push({ name, ...result }); await page.screenshot({ path: join(output, name + '.png') });
}
try {
  const api = base + `/api/plugins/gitlab-comments/projects/${target.projectId}/`;
  const before = await (await page.request.get(api + 'worktree?' + new URLSearchParams({ directory: target.directory }))).json();
  assert(before.isCurrent, 'Use the already-connected read-only target; never replace a user binding');
  await page.goto(base + `/projects/${target.projectId}/worktree?` + new URLSearchParams({ directory: target.directory }));
  await page.getByRole('button', { name: 'GitLab review', exact: true }).click();
  await page.waitForFunction(() => { const v = document.querySelector('tg-gitlab-comments'); return v?.worktree?.isCurrent && !v.loading && !v.refreshing; });
  await summary.waitFor(); assert.equal(sourceLoaded, source);
  const saved = await widget.evaluate(v => { clearInterval(v.timer); return structuredClone(v.subscriptions[0]); });
  assert.equal(await summary.locator('.mr-state').textContent(), ({ opened: 'Открыт', closed: 'Закрыт', merged: 'Влит', locked: 'Заблокирован' })[saved.snapshot.state]);
  assert.deepEqual(await summary.locator('code').allTextContents(), [saved.snapshot.sourceBranch, saved.snapshot.targetBranch]);
  assert.equal(await summary.getByRole('link').getAttribute('href'), saved.url);
  assert.equal(await widget.locator('[data-mr-settings] .mr-metadata').count(), 0, 'Do not duplicate branch/state metadata in settings');
  await geometry('summary-wide');
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 920 } });
  await page.waitForFunction(() => innerWidth < 650); await geometry('summary-narrow');
  for (const [state, label] of Object.entries({ closed: 'Закрыт', merged: 'Влит', locked: 'Заблокирован' })) {
    await widget.evaluate((v, { saved, state }) => { v.subscriptions = [{ ...saved, snapshot: { ...saved.snapshot, state } }]; }, { saved, state });
    await page.waitForFunction(label => document.querySelector('tg-gitlab-comments').shadowRoot.querySelector('.mr-summary .mr-state')?.textContent === label, label);
    assert.equal(await summary.locator('.mr-state').textContent(), label);
  }
  const long = { ...saved, snapshot: { ...saved.snapshot, title: 'Длинное русское название изменения с сохранением всех возможностей '.repeat(5),
    sourceBranch: 'feature/' + 'длинное-имя-ветки-'.repeat(10), targetBranch: 'release/' + 'длинный-родитель-'.repeat(5) } };
  await widget.evaluate((v, item) => { v.subscriptions = [item]; }, long);
  await page.waitForFunction(() => document.querySelector('tg-gitlab-comments').shadowRoot.querySelector('.mr-summary h3').textContent.includes('Длинное русское'));
  await geometry('summary-long-narrow');
  await widget.evaluate((v, saved) => { v.subscriptions = [{ ...saved, snapshot: null }]; }, saved);
  await summary.getByText('Данные MR пока не подтверждены.', { exact: true }).waitFor();
  assert.equal(await summary.locator('.mr-state').count(), 0); assert.equal(await summary.locator('code').count(), 0);
  assert(!(await summary.textContent()).includes('undefined'));
  await widget.evaluate((v, saved) => { v.subscriptions = [saved]; }, saved);
  await summary.locator('code').first().waitFor();
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } }); await page.waitForFunction(() => innerWidth > 1000);
  assert(await summary.isVisible()); assert(await widget.getByRole('button', { name: 'Изменить MR', exact: true }).isVisible());
  await summary.getByRole('link').focus(); await page.keyboard.press('Tab'); await page.keyboard.press('Shift+Tab');
  assert(await summary.getByRole('link').evaluate(node => node === node.getRootNode().activeElement && getComputedStyle(node).outlineStyle !== 'none'), 'Visible keyboard focus');
  await summary.getByRole('link').evaluate(node => node.blur());
  await geometry('current');
  const after = await (await page.request.get(api + 'worktree?' + new URLSearchParams({ directory: target.directory }))).json();
  assert.equal(after.revision, before.revision); assert.equal(after.subscription.id, before.subscription.id);
  assert.deepEqual(errors, []); assert.deepEqual(writes, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, source, sourceLoaded, target, checks, errors, writes,
    statuses: ['opened', 'closed', 'merged', 'locked'], missingSnapshot: true, longBranches: true, keyboardFocus: true, bindingUnchanged: true,
    syntheticStatesOnlyInBrowser: true }, null, 2));
  console.log('PASS MR summary: real installed API + ' + (source ? 'source' : 'published') + ' UI; wide/narrow/long/statuses/focus/no-snapshot; no writes. ' + output);
} catch (error) {
  await page.screenshot({ path: join(output, 'failure.png') });
  await writeFile(join(output, 'failure.json'), JSON.stringify({ error: error.message, errors, writes, checks }, null, 2)); throw error;
} finally { await browser.close(); }
