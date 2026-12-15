import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Run through scripts/invoke-verify.ps1 with a unique SessionId.');
const root = fileURLToPath(new URL('../../', import.meta.url));
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const output = resolve(root, 'artifacts/workspace-width');
await mkdir(output, { recursive: true });
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null });
const page = await context.newPage();
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
const results = [];
try {
  // Exercise the installed application without modifying projects or tasks.
  await page.route('**/api/**', route => ['GET', 'HEAD', 'OPTIONS'].includes(route.request().method()) ? route.continue() : route.abort());
  const projects = await (await page.request.get(`${base}/api/projects`)).json();
  assert(projects.length, 'A project is needed for the deployed layout check');
  const project = projects[0];
  const tasks = await (await page.request.get(`${base}/api/projects/${project.id}/tasks`)).json();
  const routes = [
    ['projects', '/', 'app-projects-page'],
    ['project', `/projects/${project.id}`, 'app-project-page'],
    ...(tasks.length ? [['task', `/projects/${project.id}/tasks/${tasks[0].id}`, 'app-task-progress-page']] : []),
    ['processes', '/processes', 'app-process-page'],
  ];
  const cdp = await context.newCDPSession(page);
  const { windowId } = await cdp.send('Browser.getWindowForTarget');
  for (const size of ['wide', 'narrow']) {
    if (size === 'narrow') {
      await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
      await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 540, height: 900 } });
      await page.waitForFunction(() => innerWidth <= 600);
    }
    for (const [name, path, selector] of routes) {
      await page.goto(base + path);
      await page.locator(selector).waitFor();
      if (name === 'projects') await page.locator('.project-card').filter({ hasText: project.name }).waitFor();
      if (name === 'task') await page.getByRole('heading', { name: tasks[0].title, exact: true }).waitFor();
      const metrics = await page.evaluate(() => {
        const main = document.querySelector('.main-shell').getBoundingClientRect();
        const host = document.querySelector('.page-host');
        const bounds = host.getBoundingClientRect();
        return {
          viewport: innerWidth, mainWidth: main.width, hostWidth: bounds.width,
          leftGap: bounds.left - main.left, rightGap: main.right - bounds.right,
          maxWidth: getComputedStyle(host).maxWidth,
          horizontalOverflow: document.documentElement.scrollWidth > innerWidth + 1,
          bodyFontSize: getComputedStyle(document.body).fontSize,
        };
      });
      assert(Math.abs(metrics.mainWidth - metrics.hostWidth) < 2, `${name} ${size}: workspace fills main shell`);
      assert(Math.abs(metrics.leftGap) < 2 && Math.abs(metrics.rightGap) < 2, `${name} ${size}: no centering gutters`);
      assert.equal(metrics.maxWidth, 'none');
      assert.equal(metrics.horizontalOverflow, false);
      assert.equal(metrics.bodyFontSize, '16px');
      if (size === 'wide') assert(metrics.hostWidth > 1440, 'Wide check must exercise the removed 1440px cap');
      results.push({ name, size, ...metrics });
      await page.screenshot({ path: resolve(output, `${name}-${size}.png`) });
    }
  }
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  await writeFile(resolve(output, 'results.json'), JSON.stringify(results, null, 2));
  console.log('PASS installed workspace width:', JSON.stringify(results));
} finally {
  await browser.close();
}
