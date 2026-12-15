import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
import path from 'node:path';
import os from 'node:os';
import fs from 'node:fs/promises';

assert(process.env.BOY_SCOUT_VERIFY_SESSION, 'Run through scripts/invoke-verify.ps1');
const require = createRequire(import.meta.url);
const { chromium } = require(process.argv[2] ?? path.join(os.tmpdir(), 'opencode', 'node_modules', 'playwright'));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null });
const page = await context.newPage();
const errors = [];
page.on('pageerror', error => errors.push(error.message));
const base = 'http://127.0.0.1:5207';
const output = path.join(os.tmpdir(), 'opencode', 'v2-migration-9f7c');
await fs.mkdir(output, { recursive: true });
try {
  await page.goto(base, { waitUntil: 'networkidle', timeout: 30_000 });
  await page.getByRole('link', { name: 'Проекты', exact: true }).first().waitFor();
  assert.equal((await page.request.get(`${base}/api/opencode/models`)).status(), 200);
  await page.getByRole('link', { name: /^Входящие/ }).click();
  await page.waitForURL('**/inbox');
  assert.equal((await page.request.get(`${base}/api/inbox`)).status(), 200);
  await page.screenshot({ path: path.join(output, 'deployed-inbox.png'), fullPage: true });
  await page.getByRole('link', { name: 'Процессы', exact: true }).click();
  await page.waitForURL('**/processes');
  await page.locator('app-process-page, .process-page, .process-workspace').first().waitFor({ timeout: 15_000 }).catch(async () => {
    assert((await page.locator('main').innerText()).length > 100, 'Process page did not render');
  });
  await page.screenshot({ path: path.join(output, 'deployed-processes.png'), fullPage: true });
  assert.deepEqual(errors, [], 'Browser runtime errors');
  console.log(`PASS: visible maximized Google Chrome, TodoGraph navigation/Inbox/process page and native models; screenshots: ${output}`);
} finally {
  await browser.close();
}
