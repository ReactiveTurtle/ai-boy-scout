import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchChrome } from '../ProjectContentSmoke/chrome.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const output = resolve(process.argv[2]); await mkdir(output, { recursive: false });
const base = 'http://127.0.0.1:5207', project = '37db93da-0111-4b8f-ba22-db7b003d91bb';
const result = { passed: false, fixture: false, gpuDisabled: process.argv.includes('--disable-gpu'), checks: [], blockedWrites: [], errors: [], screenshots: [] };
const check = (condition, name) => { assert.ok(condition, name); result.checks.push(name); };
let owned;
try {
  const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? 'C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/workshop-images-browser-itr048-dc8cee/node_modules/playwright/index.mjs'));
  owned = await launchChrome(chromium, output, { disableGpu: result.gpuDisabled });
  const context = await owned.browser.newContext({ viewport: null });
  await context.route('**/api/**', route => {
    if (['GET', 'HEAD', 'OPTIONS'].includes(route.request().method())) return route.continue();
    result.blockedWrites.push(route.request().url()); return route.abort();
  });
  const page = await context.newPage(); page.setDefaultTimeout(20000);
  page.on('pageerror', error => result.errors.push(error.message));
  await page.goto(`${base}/projects/${project}`, { waitUntil: 'domcontentloaded' });
  const catalog = page.locator('tg-worktree-catalog');
  const hint = catalog.getByText('Размеры считаются в фоне раз в 30 минут, по одной папке.', { exact: false });
  await hint.waitFor();
  check(await hint.isVisible(), 'Installed UI explains 30-minute cadence and sequential measurement');
  await catalog.locator('.branch-name').first().waitFor();
  const capture = async name => {
    const file = join(output, name + '.png'); await page.screenshot({ path: file, timeout: 10000 }); result.screenshots.push(file);
    const geometry = await hint.evaluate(element => {
      const rect = element.getBoundingClientRect(), style = getComputedStyle(element);
      return { x: rect.x, right: rect.right, width: innerWidth, font: parseFloat(style.fontSize), overflow: element.scrollWidth > element.clientWidth + 1 };
    });
    check(geometry.x >= 0 && geometry.right <= geometry.width + 1 && !geometry.overflow && geometry.font >= 12, name + ': readable hint inside viewport');
  };
  await capture('installed-cadence-wide');
  // Only the explicit narrow-screen check uses an artificial viewport.
  await page.setViewportSize({ width: 504, height: 980 }); await capture('installed-cadence-narrow');
  for (const part of ['catalog', 'sizes']) {
    const response = await fetch(`${base}/api/plugins/git-worktrees/projects/${project}/${part}`, { signal: AbortSignal.timeout(15000) });
    check(response.ok, part + ': actual public API available');
    const state = await response.json(); await writeFile(join(output, part + '.json'), JSON.stringify(state, null, 2));
    check(state.intervalSeconds === (part === 'sizes' ? 1800 : 30), part + ': independent advertised period');
    check(state.storageError === null, part + ': no stale global storage warning');
  }
  check(result.blockedWrites.length === 0, 'No API writes attempted');
  check(result.errors.length === 0, 'No browser page errors');
  result.passed = true;
  console.log('PASS installed cadence API/UI wide/narrow: ' + output);
} catch (error) { result.error = error.message; throw error; }
finally { await writeFile(join(output, 'result.json'), JSON.stringify(result, null, 2)); await owned?.close(); }
