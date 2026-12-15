import assert from 'node:assert/strict';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { isLineEvidenceRead } from './installed-read-policy.mjs';
import { measureRemarks, waitForLocalSymbols } from '../CommentReviewWorkflowSmoke/unified-browser-support.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const [targetFile, outputFolder] = process.argv.slice(2);
assert(targetFile && outputFolder, 'Usage: approved-layout-installed.mjs <registered-target.json> <NEW-output>');
const target = JSON.parse(await readFile(resolve(targetFile), 'utf8'));
const base = new URL(process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207');
assert(['127.0.0.1', 'localhost', '[::1]'].includes(base.hostname));
const output = resolve(outputFolder); await mkdir(output, { recursive: true });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/sidebar-concept-browser-82d47/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null, serviceWorkers: 'block' });
const page = await context.newPage(); page.setDefaultTimeout(90000);
const errors = [], blocked = [], layouts = [];
page.on('pageerror', error => errors.push(error.message));
await context.route('**/*', route => {
  const request = route.request(), url = new URL(request.url());
  if (url.origin === base.origin && (['GET', 'HEAD', 'OPTIONS'].includes(request.method()) || isLineEvidenceRead(url, request.method(), request.postData(), base, target))) return route.continue();
  blocked.push({ method: request.method(), path: url.pathname }); return route.abort();
});
const root = page.locator('tg-remarks:visible');
async function settled() {
  await root.waitFor();
  await page.waitForFunction(() => {
    const root = document.querySelector('tg-remarks');
    return root?.discovery.loaded && !root.discovery.loading && root.records.length && root.records.every(record => {
      const source = root.sources.get(record.id);
      return record.state === 'ready' && source?.snapshot?.loaded && !source.snapshot.loading && !source.snapshot.error && !source.error;
    });
  });
  await waitForLocalSymbols(page);
}
async function settleHeaderForScreenshot() {
  await page.waitForFunction(() => {
    const commit = document.querySelector('tg-git-commit'), push = commit?.shadowRoot?.querySelector('tg-git-push');
    return commit?.state && !commit.loading && !commit.stale && !push?.countsLoading && !push?.outgoingLoading;
  });
}
async function capture(name, scale = 1) {
  const measure = await root.evaluate(measureRemarks);
  const header = await page.locator('.repository-header').evaluate(node => {
    const controls = [...node.querySelectorAll('button,a')];
    return { overview: node.classList.contains('repository-overview'), background: getComputedStyle(node).backgroundColor,
      clipped: controls.some(control => control.scrollWidth > control.clientWidth + 3),
      h1Clipped: node.querySelector('h1').scrollWidth > node.querySelector('h1').clientWidth + 3 };
  });
  assert(!measure.overflow && !measure.clipped.length && !header.clipped && !header.h1Clipped, name + ': no overflow or clipped controls');
  assert(measure.buttons.every(size => size >= 14 * scale - .05) && measure.inputs.every(size => size >= 16 * scale - .05));
  layouts.push({ name, width: measure.width, rootFontSize: measure.rootFontSize, header, clipped: measure.clipped.length });
  await page.screenshot({ path: join(output, name + '.png') });
}
try {
  const url = new URL(`/projects/${target.projectId}/worktree`, base);
  url.search = new URLSearchParams({ directory: target.directory, tab: 'comments' });
  await page.goto(url.href, { waitUntil: 'commit' }); await settled(); await settleHeaderForScreenshot();
  await page.locator('.repository-header').scrollIntoViewIfNeeded();
  assert.equal(await page.getByText('Есть незакоммиченные изменения', { exact: true }).count(), 0);
  const selected = page.getByRole('navigation', { name: 'Разделы рабочей копии', exact: true }).getByRole('button', { name: 'Замечания', exact: true });
  assert.equal(await selected.getAttribute('aria-pressed'), 'true');
  const active = await selected.evaluate(node => ({ background: getComputedStyle(node).backgroundColor, border: getComputedStyle(node).borderBottomStyle }));
  assert(active.background !== 'rgba(0, 0, 0, 0)' && active.border !== 'none', 'Selection is visible by both background and underline.');
  assert.equal(await root.locator('.remarks-filters').getByRole('button', { name: 'Перечитать данные', exact: true }).count(), 1);
  const sourceChecks = await root.evaluate(root => [...root.sources.values()].map(source => {
    const shell = root.shells.get(source.id), time = shell.footer.querySelector('time'), picker = source.element.shadowRoot?.querySelector('tg-ai-profile');
    const start = source.element.shadowRoot?.querySelector('.start-review');
    return { id: source.id, updatedAt: source.snapshot.updatedAt, footerTime: time?.dateTime,
      timeInHeader: !!shell.header.querySelector('time'), nestedSourceCards: source.element.shadowRoot?.querySelectorAll('.source-controls > .source-controls').length ?? 0,
      profileVisible: !picker || picker.getClientRects().length > 0,
      mainActionSafety: !start || start.disabled === !!(source.blocked || !source.profile?.ready || source.summary?.activeJob || !source.summary?.openCount) };
  }));
  assert(sourceChecks.every(source => source.updatedAt === source.footerTime && !source.timeInHeader && source.profileVisible && source.mainActionSafety));
  await capture('final-wide');
  await root.scrollIntoViewIfNeeded(); await capture('sources-wide');
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } });
  await page.waitForFunction(() => innerWidth < 650);
  await page.locator('.repository-header').scrollIntoViewIfNeeded(); await capture('final-narrow');
  await root.scrollIntoViewIfNeeded(); await capture('sources-narrow');
  await page.evaluate(() => document.documentElement.style.fontSize = '125%'); await capture('sources-narrow-125', 1.25);
  await page.evaluate(() => document.documentElement.style.fontSize = '');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  await page.waitForFunction(() => innerWidth > 650);
  await settleHeaderForScreenshot();
  await page.locator('.repository-header').scrollIntoViewIfNeeded(); await capture('final');
  assert.deepEqual(errors, []); assert.deepEqual(blocked, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, readOnly: true, sourceChecks, layouts, errors, blocked,
    notChecked: ['paid models', 'production writes', 'permissions changes'] }, null, 2));
  console.log('PASS approved worktree/remarks layout in installed visible Chrome: ' + output);
} catch (error) {
  await page.screenshot({ path: join(output, 'failure.png') }).catch(() => {});
  await writeFile(join(output, 'failure.json'), JSON.stringify({ message: error.message, errors, blocked, layouts }, null, 2));
  throw error;
} finally { await browser.close(); }
