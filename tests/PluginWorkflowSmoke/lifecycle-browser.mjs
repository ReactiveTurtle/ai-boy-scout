import assert from 'node:assert/strict';
import { writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [base, output] = process.argv.slice(2);
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
try {
  const context = await browser.newContext({ viewport: null }); const page = await context.newPage(); const errors = [];
  page.on('pageerror', error => errors.push(error.message));
  await page.goto(base + '/extensions/late-page');
  await page.getByRole('heading', { name: 'Поздно установленная страница', exact: true }).waitFor();
  await page.locator('late-proof-page').getByText('Независимый пакет подключён без пересборки ядра', { exact: true }).waitFor();
  await page.getByRole('link', { name: 'Поздно установленная страница', exact: true }).waitFor();
  await page.screenshot({ path: join(output, 'late-installed-page.png'), fullPage: true });
  assert.deepEqual(errors, []); await writeFile(join(output, 'lifecycle-browser.json'), JSON.stringify({ passed: true, errors, newPageAndNavigation: true }));
  console.log('PASS visible Chrome: independently added page and navigation without rebuilding host.');
} finally { await browser.close(); }
