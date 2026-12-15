import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchChrome } from '../ProjectContentSmoke/chrome.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1. Read-only screenshot capture, no test suite.');
const output = resolve(process.argv[2]); await mkdir(output, { recursive: false });
const url = 'http://127.0.0.1:5207/projects/37db93da-0111-4b8f-ba22-db7b003d91bb';
const result = { url, fixture: false, gpuDisabled: process.argv.includes('--disable-gpu'), captured: false, screenshots: [], blockedWrites: [] };
let owned;
try {
  const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? 'C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/workshop-images-browser-itr048-dc8cee/node_modules/playwright/index.mjs'));
  owned = await launchChrome(chromium, output, { disableGpu: result.gpuDisabled });
  const context = await owned.browser.newContext({ viewport: null });
  const catalogResponse = await fetch('http://127.0.0.1:5207/api/plugins/git-worktrees/projects/37db93da-0111-4b8f-ba22-db7b003d91bb/catalog', { signal: AbortSignal.timeout(15000) });
  const catalog = await catalogResponse.json();
  result.unavailableInSnapshot = catalog.snapshot?.worktrees?.filter(tree => !tree.exists || tree.prunable || tree.summary?.accessible === false).length;
  await context.route('**/api/**', route => {
    if (['GET', 'HEAD', 'OPTIONS'].includes(route.request().method())) return route.continue();
    result.blockedWrites.push(route.request().url()); return route.abort();
  });
  const page = await context.newPage(); page.setDefaultTimeout(20000);
  await page.goto(url, { waitUntil: 'domcontentloaded', timeout: 20000 });
  await page.locator('tg-worktree-catalog .branch-name').first().waitFor();
  const alert = page.locator('tg-worktree-catalog tg-alert.worktree-path-alert').first();
  result.pathAlertCount = await alert.count();
  const targets = [['installed-path-wide', page]];
  if (await alert.isVisible()) { await alert.scrollIntoViewIfNeeded(); targets.push(['installed-path-alert', alert]); }
  for (const [name, target] of targets) {
    const path = join(output, name + '.png'); await target.screenshot({ path, timeout: 10000 }); result.screenshots.push(path);
  }
  result.captured = true;
  console.log('Captured installed path explanation, no fixture or commands: ' + output);
} catch (error) { result.error = error.message; throw error; }
finally { await writeFile(join(output, 'capture.json'), JSON.stringify(result, null, 2)); await owned?.close(); }
