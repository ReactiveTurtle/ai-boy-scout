import { pathToFileURL } from 'node:url';
import { resolve } from 'node:path';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
try {
  const context = await browser.newContext({ viewport: null }), page = await context.newPage();
  const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
  await context.grantPermissions(['clipboard-read', 'clipboard-write'], { origin: new URL(base).origin });
  await page.goto(base); await page.bringToFront();
  for (const expected of ['file.txt', 'CreateService.tlui.xml', 'TodoGraph clipboard control']) {
    console.log(JSON.stringify(await page.evaluate(async expected => {
      await navigator.clipboard.writeText(expected);
      const actual = await navigator.clipboard.readText();
      return { expected, focused: document.hasFocus(), matches: actual === expected, empty: actual.length === 0 };
    }, expected)));
  }
} finally { await browser.close(); }
