import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.PLAYWRIGHT_MODULE) throw new Error('Use invoke-verify.ps1 + PLAYWRIGHT_MODULE.');
const output = resolve(process.argv[2] ?? '');
if (!process.argv[2]) throw new Error('Pass a new evidence directory.');
const before = process.argv.includes('--before');
await mkdir(output, { recursive: false });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const writes = [], errors = [];
let page;
try {
  const context = await browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  await context.route('**/*', route => {
    const request = route.request(), url = new URL(request.url());
    if (url.origin !== 'http://127.0.0.1:5207') return route.abort();
    if (request.method() !== 'GET') { writes.push(url.pathname); return route.abort(); }
    return route.continue();
  });
  page = await context.newPage(); page.setDefaultTimeout(45000);
  page.on('pageerror', error => errors.push(error.message));
  await page.goto('http://127.0.0.1:5207/extensions/tasks', { waitUntil: 'domcontentloaded' });
  const monitor = page.locator('tg-jira-monitor');
  await monitor.getByRole('searchbox', { name: 'Поиск задач Jira' }).fill('TRAVELLINE-35160');
  const row = monitor.locator('article[data-jira-id="1206367"]');
  await monitor.evaluate(node => node.updateComplete);
  await page.waitForFunction(() => {
    const monitor = document.querySelector('tg-tasks')?.shadowRoot?.querySelector('tg-jira-monitor');
    return monitor?.query === 'TRAVELLINE-35160' && monitor.snapshotKey === monitor.filterKey;
  });
  if (!await row.count()) {
    await monitor.getByRole('button', { name: /^Ранее на мне/ }).click();
    await row.waitFor();
  }
  await row.scrollIntoViewIfNeeded();
  const widget = row.locator('tg-jira-worktree');
  let recovery = null;
  if (!before) {
    await widget.getByRole('button', { name: 'Найти по MR', exact: true }).click();
    const project = widget.getByRole('combobox', { name: 'Проект для worktree' });
    await project.or(widget.locator('tg-jira-mr-worktree')).first().waitFor();
    if (await project.count()) {
      await project.selectOption('37db93da-0111-4b8f-ba22-db7b003d91bb');
      await widget.getByRole('button', { name: 'Продолжить', exact: true }).click();
    }
    const matches = widget.locator('tg-jira-mr-worktree');
    await matches.getByRole('button', { name: 'Найти worktree', exact: true }).first().click();
    await matches.getByRole('link', { name: /!1023/ }).waitFor();
    await matches.getByText(/Проверено по репозиторию и ветке/).waitFor();
    const restored = matches.locator('tg-jira-mr-recovery');
    if (await restored.count()) {
      await page.waitForFunction(node => node.loaded, await restored.elementHandle());
      recovery = await restored.evaluate(node => ({ loaded: node.loaded, hasSavedRequest: !!node.result, readError: node.readError }));
      assert.equal(recovery.readError, '');
    }
    await matches.scrollIntoViewIfNeeded();
  }
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  const state = await cdp.send('Browser.getWindowBounds', { windowId }); assert.equal(state.bounds.windowState, 'maximized');
  const shot = await cdp.send('Page.captureScreenshot', { format: 'png', fromSurface: true, captureBeyondViewport: false });
  await writeFile(join(output, before ? 'before.png' : 'mr-worktree.png'), Buffer.from(shot.data, 'base64'));
  const sizes = await widget.evaluate(node => ({ text: getComputedStyle(node).fontSize,
    overflow: node.scrollWidth > node.clientWidth + 1,
    fields: [...node.shadowRoot.querySelectorAll('input,select,textarea')].map(item => getComputedStyle(item).fontSize) }));
  assert.equal(sizes.overflow, false); assert(sizes.fields.every(size => size === '16px'));
  assert.deepEqual(errors, []); assert.deepEqual(writes, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, before, readOnly: true, recovery, sizes, writes, errors }, null, 2));
  console.log('PASS visible maximized Chrome Jira MR worktree surface, no writes. ' + output);
} catch (error) {
  await writeFile(join(output, 'failure.json'), JSON.stringify({ message: error.message, errors, writes }, null, 2));
  if (page) { await page.screenshot({ path: join(output, 'failure.png') }).catch(() => {}); await writeFile(join(output, 'failure.txt'), await page.locator('tg-jira-worktree').allTextContents().then(x => x.join('\n')).catch(() => '')); }
  throw error;
} finally { await browser.close(); }
