import { mkdir, writeFile } from 'node:fs/promises';
import { join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
import { execFileSync } from 'node:child_process';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1');
const out = resolve(process.argv[2]); await mkdir(out, { recursive: false });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? join(process.env.LOCALAPPDATA, 'npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
try {
  const context = await browser.newContext({ viewport: null }); const page = await context.newPage();
  const errors = [], pluginRequests = []; page.on('pageerror', error => errors.push(error.message));
  page.on('request', request => { const url = new URL(request.url()); if (url.pathname.startsWith('/api/plugin')) pluginRequests.push(url.pathname); });
  const base = process.argv[3] ?? 'http://127.0.0.1:28894/';
  const pair = execFileSync('opencode', ['pair', '--url', base], { encoding: 'utf8', windowsHide: true }).replace(/\x1b\[[0-9;]*m/g, '');
  const links = pair.match(/https?:\/\/[^\s\x1b]+/g) ?? [];
  const link = links.find(value => value.startsWith(base.replace(/\/$/, '')) && value !== base);
  if (!link) throw new Error('Local pairing link missing; pairing output is intentionally not logged.');
  try { await page.goto(link, { waitUntil: 'domcontentloaded' }); }
  catch { throw new Error('Local browser pairing failed; credential URL is intentionally not logged.'); }
  await page.waitForFunction(() => !document.body.innerText.includes('Paste the pairing link'));
  await page.goto(base, { waitUntil: 'domcontentloaded' });
  await page.getByText('Подключиться к серверу', { exact: true }).waitFor({ state: 'hidden' });
  await page.getByRole('button').first().waitFor();
  if (['--settings', '--extensions'].includes(process.argv[4])) {
    await page.getByRole('button', { name: 'Настройки', exact: true }).click();
    await page.waitForURL(/settings/);
    if (process.argv[4] === '--extensions') {
      await page.getByText('Расширения', { exact: true }).click();
      await page.getByText('Плагины', { exact: true }).click();
    }
  }
  if (['--session', '--queue'].includes(process.argv[4])) {
    await page.getByText('Wish 11: Очередь OpenCode вместо TodoGraph', { exact: true }).click();
    await page.waitForURL(/ses_d7d04f6b4ffeCbNTs7bUBSmULY/);
    await page.getByRole('textbox').first().waitFor();
    if (process.argv[4] === '--queue') {
      try {
        await page.getByRole('button', { name: 'boy-scout / boy-scout-wish-000011', exact: true }).click();
        await page.getByText('Очередь задач', { exact: true }).waitFor({ timeout: 10000 });
        await page.getByText('Очередь задач', { exact: true }).click();
        await page.locator('.wishes-queue article').first().waitFor();
      } catch {
        await page.screenshot({ path: join(out, 'failure.png'), fullPage: false });
        await writeFile(join(out, 'failure.txt'), await page.locator('body').innerText());
        await writeFile(join(out, 'plugin-requests.json'), JSON.stringify({ pluginRequests, errors }, null, 2));
        throw new Error('Queue menu or panel was not found. See saved local browser evidence.');
      }
    }
  }
  await page.screenshot({ path: join(out, 'opencode.png'), fullPage: false });
  const body = await page.locator('body').innerText();
  const buttons = await page.getByRole('button').evaluateAll(nodes => nodes.map(node => ({ text: node.textContent, label: node.getAttribute('aria-label'), title: node.getAttribute('title') })));
  await writeFile(join(out, 'inspect.json'), JSON.stringify({ url: page.url(), body, buttons, errors, pluginRequests }, null, 2));
  console.log(body.slice(0, 10000)); console.log('Screenshot: ' + join(out, 'opencode.png'));
} finally { await browser.close(); }
