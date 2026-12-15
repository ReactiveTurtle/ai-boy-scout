import assert from 'node:assert/strict';
import { writeFile, readFile, access } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchChrome } from '../ProjectContentSmoke/chrome.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [base, projectId, output, directory, permanentDirectory] = process.argv.slice(2);
assert(base.startsWith('http://127.0.0.1:')); assert(directory.includes('worktree-removal-queue') && permanentDirectory.includes('worktree-removal-queue'));
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
const owned = await launchChrome(chromium, output);
const context = await owned.browser.newContext({ viewport: null, reducedMotion: 'reduce' });
const page = await context.newPage(); page.setDefaultTimeout(20000);
const errors = [], writes = [], checks = [], screenshots = [];
const prefix = `/api/plugins/git-worktrees/projects/${projectId}`;
let jobId;
const getItems = async () => { const response = await fetch(base + prefix + '/removal-queue'); assert(response.ok); return (await response.json()).items; };
const row = path => page.locator('tg-worktree-catalog article[data-tree]').filter({ has: page.locator('tg-worktree-remove') }).filter({ hasText: path.endsWith('lifecycle-browser-permanent') ? 'feature/lifecycle-browser-permanent' : 'feature/lifecycle-browser' }).filter({ hasNotText: path.endsWith('lifecycle-browser-permanent') ? '__never__' : 'feature/lifecycle-browser-permanent' });
const current = async () => (await getItems()).find(job => job.requestId === jobId);
const until = async predicate => { const end = Date.now() + 45000; while (Date.now() < end) { if (await predicate()) return; await new Promise(resolve => setTimeout(resolve, 100)); } throw new Error('Owned fixture state timeout'); };
page.on('pageerror', error => errors.push(error.message));
await context.route('**/api/**', route => {
  const request = route.request(), url = new URL(request.url());
  if (['GET', 'HEAD', 'OPTIONS'].includes(request.method())) return route.continue();
  const body = request.postDataJSON();
  if (url.pathname === prefix + '/catalog/refresh') return route.continue();
  if (url.pathname === prefix + '/removal-queue' && [directory, permanentDirectory].includes(body.directory) ||
      jobId && url.pathname.startsWith(`${prefix}/removal-queue/${jobId}/archives/`)) {
    writes.push({ path: url.pathname, body }); return route.continue();
  }
  errors.push('Refused unexpected write: ' + request.method() + ' ' + url.pathname); return route.abort();
});
async function shot(name) { const path = resolve(output, name + '.png'); await page.screenshot({ path, fullPage: true, timeout: 10000 }); screenshots.push(path); }
async function geometry() {
  const value = await page.locator('tg-worktree-catalog').evaluate(element => ({
    overflow: document.documentElement.scrollWidth > innerWidth + 1,
    bodyFont: getComputedStyle(element).fontSize,
    headings: [...element.shadowRoot.querySelectorAll('h3')].map(node => getComputedStyle(node).fontSize),
  }));
  assert(!value.overflow, JSON.stringify(value)); assert(value.headings.every(size => parseFloat(size) >= 16), JSON.stringify(value));
}
try {
  await page.goto(base + '/fixture/archives', { waitUntil: 'domcontentloaded', timeout: 20000 });
  const widget = row(directory).locator('tg-worktree-remove');
  const archive = widget.getByRole('button', { name: 'Архивировать', exact: true });
  await archive.waitFor();
  await page.waitForFunction(directory => {
    const catalog = document.querySelector('tg-worktree-catalog');
    const widgets = [...(catalog?.shadowRoot?.querySelectorAll('tg-contribution-slot') ?? [])].flatMap(slot => [...slot.shadowRoot.querySelectorAll('tg-worktree-remove')]);
    return widgets.some(node => node.context.tree?.path === directory && node.queueItems !== null);
  }, directory);
  const palette = await archive.evaluate(node => ({ background: getComputedStyle(node).backgroundColor, color: getComputedStyle(node).color }));
  assert.equal(palette.background, 'rgb(255, 240, 189)');
  assert.equal(await widget.getByRole('button', { name: 'Удалить навсегда', exact: true }).count(), 0);
  const before = writes.length;
  await archive.click();
  const dialog = widget.getByRole('dialog');
  await dialog.getByText(/Срок хранения новых архивов — 7 дн/).waitFor();
  await dialog.getByRole('button', { name: 'Закрыть', exact: true }).click(); assert.equal(writes.length, before);
  await archive.click(); await dialog.getByRole('button', { name: 'Архивировать', exact: true }).click();
  await until(async () => { const job = (await getItems()).find(job => job.directory === directory); if (job) jobId = job.requestId; return job?.state === 'Completed'; });
  const job = await current(), file = job.archive.archives.at(-1);
  assert.equal(job.archiveWorktree, true); assert.equal(job.permanent, false);
  const archived = page.locator(`tg-worktree-catalog [data-archive-id="${file.id}"]`);
  await archived.getByText('В архиве', { exact: true }).waitFor();
  const tooltip = archived.locator('tg-tooltip').first();
  assert.match(await tooltip.evaluate(node => node.message), /Срок хранения архива — 7 дн/);
  assert.match(await tooltip.evaluate(node => node.message), /Осталось 7 дн/);
  const trigger = tooltip.locator('.trigger'); await trigger.focus();
  assert(await trigger.evaluate(node => node.getRootNode().activeElement === node));
  await archived.locator('.archive-badge').hover(); await tooltip.getByRole('tooltip').waitFor(); await shot('archive-fixture-wide');
  await access(file.path); await assert.rejects(access(directory));
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 580, height: 980 } });
  await page.waitForFunction(() => innerWidth < 700); await geometry();
  await archived.scrollIntoViewIfNeeded(); await shot('archive-fixture-narrow');
  const actions = archived.locator('tg-worktree-archive-actions');
  await actions.getByRole('button', { name: 'Разархивировать', exact: true }).click();
  const restore = actions.getByRole('dialog');
  await restore.getByRole('button', { name: 'Закрыть', exact: true }).click();
  assert.equal(writes.filter(write => write.path.endsWith('/restore')).length, 0);
  await actions.getByRole('button', { name: 'Разархивировать', exact: true }).click();
  await restore.getByRole('button', { name: 'Разархивировать', exact: true }).click();
  await until(async () => (await current()).archive.archives.at(-1).commands?.at(-1)?.state === 'Completed');
  assert.equal(await readFile(join(directory, 'file.txt'), 'utf8'), 'working lifecycle-browser\n');
  await until(async () => await archived.count() === 0);
  await row(directory).locator('tg-worktree-remove').getByRole('button', { name: 'Архивировать', exact: true }).waitFor();
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  const panel = page.locator('tg-worktree-removal-queue'); await panel.getByRole('button', { name: 'Очередь удаления', exact: true }).click();
  const history = panel.locator(`[data-request-id="${jobId}"]`), backup = history.locator('tg-worktree-archive-actions');
  await backup.getByRole('button', { name: 'Удалить архив', exact: true }).click();
  await backup.getByRole('dialog').getByRole('button', { name: 'Удалить архив', exact: true }).click();
  await until(async () => (await current()).archive.archives.at(-1).retention.state === 'Deleted');
  await assert.rejects(access(file.path)); await access(directory);
  await panel.getByRole('dialog', { name: 'Очередь удаления worktree', exact: true }).getByRole('button', { name: 'Закрыть', exact: true }).click();
  checks.push('real Archive/ZIP/removed Git row/archived row/tooltip → Restore → Delete ZIP, canceled dialogs send no command; same owner actual API, no browser data substitution');
  const permanent = row(permanentDirectory).locator('tg-worktree-remove');
  await permanent.getByRole('button', { name: 'Удалить без архива', exact: true }).click();
  const permanentDialog = permanent.getByRole('dialog');
  await permanentDialog.getByRole('button', { name: 'Закрыть', exact: true }).click(); await access(permanentDirectory);
  await permanent.getByRole('button', { name: 'Удалить без архива', exact: true }).click();
  await permanentDialog.getByRole('button', { name: 'Удалить без архива', exact: true }).click();
  await until(async () => (await getItems()).some(job => job.directory === permanentDirectory && job.state === 'Completed'));
  await assert.rejects(access(permanentDirectory));
  const removed = (await getItems()).find(job => job.directory === permanentDirectory); assert(removed.permanent); assert.equal(removed.archive.archives.length, 0);
  checks.push('separate red permanent button/confirmation removes only its owned fixture without creating ZIP');
  await geometry(); await shot('archive-fixture-final'); assert.deepEqual(errors, []);
  await writeFile(resolve(output, 'archive-browser-result.json'), JSON.stringify({ passed: true, fixture: true, actualNativeGitAndZip: true, visibleChrome: true, realUserWorktreesChanged: false, palette, writes, checks, screenshots }, null, 2));
} catch (error) {
  await writeFile(resolve(output, 'archive-browser-failure.json'), JSON.stringify({ error: error.message, errors, writes, checks, screenshots }, null, 2)); throw error;
} finally { await owned.close(); }
