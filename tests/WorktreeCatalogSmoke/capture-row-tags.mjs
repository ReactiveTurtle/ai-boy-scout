import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchChrome } from '../ProjectContentSmoke/chrome.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1. Screenshot capture only, no test suite.');
const output = resolve(process.argv[2]); await mkdir(output, { recursive: false });
const project = '37db93da-0111-4b8f-ba22-db7b003d91bb', url = `http://127.0.0.1:5207/projects/${project}`;
const result = { url, captured: false, testsRun: false, screenshots: [], blockedWrites: [] };
let owned;
try {
  const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? 'C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/workshop-images-browser-itr048-dc8cee/node_modules/playwright/index.mjs'));
  owned = await launchChrome(chromium, output);
  const context = await owned.browser.newContext({ viewport: null });
  await context.route('**/api/**', route => {
    if (['GET', 'HEAD', 'OPTIONS'].includes(route.request().method())) return route.continue();
    result.blockedWrites.push(route.request().url()); return route.abort();
  });
  const page = await context.newPage(); page.setDefaultTimeout(20000);
  await page.goto(url, { waitUntil: 'domcontentloaded', timeout: 20000 });
  await page.locator('tg-worktree-catalog .branch-name').first().waitFor();
  const path = join(output, 'installed-row-tags-wide.png');
  await page.screenshot({ path, timeout: 10000 });
  result.screenshots.push(path); result.captured = true;
  const firstRow = join(output, 'installed-row-tags-first-row.png');
  await page.locator('tg-worktree-catalog .worktree-card').first().screenshot({ path: firstRow, timeout: 10000 });
  result.screenshots.push(firstRow);
  console.log('Captured installed UI, no commands or test suite: ' + path);
} catch (error) { result.error = error.message; throw error; }
finally { await writeFile(join(output, 'capture.json'), JSON.stringify(result, null, 2)); await owned?.close(); }
