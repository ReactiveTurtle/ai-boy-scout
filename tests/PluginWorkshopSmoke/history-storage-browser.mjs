import assert from 'node:assert/strict';
import { writeFile, appendFile } from 'node:fs/promises';
import { join } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [playwright, base, projectId, chatId, output] = process.argv.slice(2);
const step = name => appendFile(join(output, 'history-storage-browser-steps.log'), new Date().toISOString() + ' ' + name + '\n');
await step('Importing Playwright');
const { chromium } = await import(pathToFileURL(playwright));
await step('Launching visible Chrome');
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
await step('Chrome launched');
const writes = [], errors = [], checks = [];
try {
  const context = await browser.newContext({ viewport: null });
  await step('Context created');
  await context.addInitScript(({ projectId, chatId }) => {
    sessionStorage.setItem('todograph:workshop:owner', projectId);
    sessionStorage.setItem(`todograph:plugin-workshop:v1:${projectId}:selected`, chatId);
  }, { projectId, chatId });
  await context.route('**/*', route => {
    const request = route.request(), url = new URL(request.url());
    if (url.origin !== base) return route.abort();
    if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) { writes.push(url.pathname); return route.abort(); }
    return route.continue();
  });
  const page = await context.newPage(); page.setDefaultTimeout(20000); page.on('pageerror', error => errors.push(error.message));
  await step('Page created');
  const text = page.locator('.chat-panel .message.user').getByText('Сохранённая история и картинка — без повторной отправки', { exact: true });
  const open = page.getByRole('button', { name: 'Открыть изображение «исходное-изображение.png»', exact: true });
  async function capture(label) {
    await text.scrollIntoViewIfNeeded();
    await open.scrollIntoViewIfNeeded(); await step(label + ': image in view');
    await open.locator('img').evaluate(async image => {
      await Promise.race([image.decode(), new Promise((_, reject) => setTimeout(() => reject(new Error('Migrated image decode exceeded 10 seconds')), 10000))]);
      if (!image.naturalWidth) throw new Error('Migrated image did not decode');
    });
    const overflow = await page.evaluate(() => document.documentElement.scrollWidth > innerWidth + 1);
    assert.equal(overflow, false); checks.push({ label, overflow, historyVisible: await text.isVisible(), imageVisible: await open.isVisible() });
    await page.screenshot({ path: join(output, label + '.png') }); await step(label + ': captured');
  }
  await page.goto(base + '/workshop'); await step('Workshop opened'); await text.waitFor(); await open.waitFor(); await step('History and image found'); await capture('history-no-repository-wide');
  await page.reload(); await text.waitFor(); await open.waitFor(); await step('History restored after reload');
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 950 } });
  await page.waitForFunction(() => innerWidth < 650); await capture('history-no-repository-narrow');
  assert(checks.every(check => check.historyVisible && check.imageVisible)); assert.deepEqual(writes, []); assert.deepEqual(errors, []);
  await writeFile(join(output, 'history-storage-browser-result.json'), JSON.stringify({ passed: true, checks, writes, errors, sourceRepositoryMissing: true, controlledHost: true }, null, 2));
  console.log('PASS visible Chrome: migrated history/image without source repository, reload, wide/narrow; no API writes.');
} catch (error) {
  for (const page of browser.contexts().flatMap(context => context.pages())) await page.screenshot({ path: join(output, 'history-browser-failure.png') }).catch(() => {});
  throw error;
} finally { await browser.close(); }
