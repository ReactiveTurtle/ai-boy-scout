import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join, dirname } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const output = resolve(process.argv[2]); await mkdir(dirname(output), { recursive: true }); await mkdir(output, { recursive: false });
const module = process.env.PLAYWRIGHT_MODULE ?? 'C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/workshop-images-browser-itr048-dc8cee/node_modules/playwright/index.mjs';
const { chromium } = await import(pathToFileURL(module));
let browser; const requests = [], errors = [];
try {
  browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'], timeout: 15000 });
  const context = await browser.newContext({ viewport: null });
  const page = await context.newPage(); page.on('request', request => requests.push(request.url())); page.on('pageerror', error => errors.push(error.message));
  await page.goto('http://127.0.0.1:5207', { waitUntil: 'domcontentloaded', timeout: 15000 });
  await page.locator('.project-card').first().waitFor({ timeout: 10000 });
  await page.screenshot({ path: join(output, 'projects.png'), timeout: 5000 });
  await page.goto('http://127.0.0.1:5207/projects/58fdc758-a4ff-41f7-b9c0-dae4ed019fc1', { waitUntil: 'domcontentloaded', timeout: 15000 });
  await page.locator('tg-worktree-catalog .worktree-card').first().waitFor({ timeout: 10000 });
  await page.screenshot({ path: join(output, 'worktrees.png'), timeout: 5000 });
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, requests, errors }, null, 2));
} catch (error) {
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: false, error: error.message, requests, errors, pages: browser?.contexts().flatMap(context => context.pages()).map(page => page.url()) }, null, 2)); throw error;
} finally { await browser?.close(); }
