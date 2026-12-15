import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchChrome } from '../ProjectContentSmoke/chrome.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const output = resolve(process.argv[2]); await mkdir(output, { recursive: false });
const base = 'http://127.0.0.1:5207', projectId = '37db93da-0111-4b8f-ba22-db7b003d91bb';
const directory = 'C:\\projects\\service-management\\.worktrees\\34756';
const url = `${base}/projects/${projectId}/worktree?${new URLSearchParams({ directory, tab: 'plugin:application-launch:tg-application-launch' })}`;
const result = { passed: false, fixture: false, gpuDisabled: process.argv.includes('--disable-gpu'), checks: [], blockedWrites: [], errors: [], screenshots: [] };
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
  await page.goto(url, { waitUntil: 'domcontentloaded', timeout: 20000 });
  const widget = page.locator('tg-application-launch');
  await widget.getByRole('heading', { name: 'Запуск приложения', exact: true }).waitFor();
  await widget.locator('.decision').first().waitFor();
  await widget.locator('.decision').first().scrollIntoViewIfNeeded();
  const file = join(output, 'installed-recovery-wide.png'); await page.screenshot({ path: file, timeout: 10000 }); result.screenshots.push(file);
  await writeFile(join(output, 'visible-text.txt'), await widget.innerText());
  assert.deepEqual(result.errors, []); result.passed = true;
  console.log('Captured installed recovery without approval/complete/Start/Stop: ' + output);
} catch (error) { result.error = error.message; throw error; }
finally { await writeFile(join(output, 'result.json'), JSON.stringify(result, null, 2)); await owned?.close(); }
