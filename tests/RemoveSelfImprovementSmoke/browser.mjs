import assert from 'node:assert/strict';
import { mkdir, readFile, readdir } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';

const root = fileURLToPath(new URL('../../', import.meta.url));
const output = resolve(root, process.env.REMOVAL_SCREENSHOTS ?? 'artifacts/remove-self-improvement');
const before = process.argv.includes('--before');
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
assert(process.env.PLAYWRIGHT_MODULE, 'Set PLAYWRIGHT_MODULE to an existing Playwright index.mjs.');
const { chromium } = await import(pathToFileURL(resolve(process.env.PLAYWRIGHT_MODULE)));
await mkdir(output, { recursive: true });
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
try {
  const context = await browser.newContext({ viewport: null });
  const page = await context.newPage();
  const errors = [];
  page.on('pageerror', error => errors.push(error.message));
  const feedbackRequests = [];
  page.on('request', request => {
    if (/\/api\/processes\/[^/]+\/feedback(?:[/?]|$)/.test(request.url())) feedbackRequests.push(request.url());
  });
  await page.goto(base);
  const nav = page.getByRole('navigation', { name: 'Основная навигация', exact: true });
  await nav.waitFor();
  await page.getByRole('heading', { name: 'Проекты', exact: true }).waitFor();
  await nav.locator('.workshop-link[aria-busy="false"]').waitFor();
  if (before) {
    await page.screenshot({ path: join(output, 'before-wide.png') });
    console.log('Current navigation:', await nav.getByRole('link').allTextContents());
  } else {
    const check = async () => {
      assert.equal(await page.locator('a[href^="/feedback"]').count(), 0);
      assert.equal(await page.getByRole('heading', { name: 'Самоулучшение', exact: true }).count(), 0);
      assert.equal(await nav.getByRole('link', { name: 'Самоулучшение', exact: true }).count(), 0);
    };
    await check();
    await page.screenshot({ path: join(output, 'after-wide.png') });
    await nav.getByRole('link', { name: 'Процессы', exact: true }).click();
    await page.waitForURL('**/processes');
    await page.locator('app-process-page').waitFor();
    await page.locator('app-process-graph-toolbar').waitFor();
    assert.equal(await page.getByRole('button', { name: /Улучшить процесс с ИИ|Открыть улучшение процесса с ИИ/ }).count(), 0);
    assert.equal(await page.locator('#process-change-request').count(), 0);
    await page.waitForTimeout(2500); // Observe the interval that previously polled feedback from the process editor.
    await page.screenshot({ path: join(output, 'processes-wide.png') });
    await nav.getByRole('link', { name: /^Входящие/ }).click();
    await page.getByRole('heading', { name: 'Входящие', exact: true }).waitFor();
    assert.equal(await page.getByRole('button', { name: 'Отправить в фидбек', exact: true }).count(), 0);
    await page.screenshot({ path: join(output, 'inbox-wide.png') });
    await check();
    await page.goto(`${base}/feedback?processId=old-bookmark`);
    await page.waitForURL(url => url.pathname === '/');
    await page.getByRole('heading', { name: 'Проекты', exact: true }).waitFor();
    await check();
    await page.reload();
    await page.getByRole('heading', { name: 'Проекты', exact: true }).waitFor();
    await nav.locator('.workshop-link[aria-busy="false"]').waitFor();
    await check();
    await page.setViewportSize({ width: 390, height: 844 });
    await check();
    await page.screenshot({ path: join(output, 'after-narrow.png') });
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth > innerWidth + 1), false);
    assert.deepEqual(errors, []);
    assert.deepEqual(feedbackRequests, []);
    // Include conditional entry points that may not be present in the installed data.
    const scan = async directory => {
      for (const entry of await readdir(directory, { withFileTypes: true })) {
        const path = join(directory, entry.name);
        if (entry.isDirectory()) await scan(path);
        else if (/\.(html|ts)$/.test(entry.name)) {
          const text = await readFile(path, 'utf8');
          assert(!/routerLink="\/feedback"|feedbackUrl:/.test(text), `Retired UI entry point: ${path}`);
        }
      }
    };
    await scan(resolve(root, 'src/TodoGraph.WebApp/src/app'));
    const routes = await readFile(resolve(root, 'src/TodoGraph.WebApp/src/app/app.routes.ts'), 'utf8');
    assert(!routes.includes("import('./pages/feedback-page/feedback.page')"));
    console.log('PASS: installed UI has no self-improvement entry; old URL redirects home, reload and Processes navigation work; wide/narrow Chrome, no overflow, page errors or feedback requests; conditional UI entry points removed.');
  }
} finally {
  await browser.close();
}
