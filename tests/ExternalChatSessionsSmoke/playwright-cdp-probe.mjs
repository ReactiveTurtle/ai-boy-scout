import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const output = resolve(process.argv[2] ?? '');
assert(output.includes('installed-feed-'), 'Use the owned diagnostic profile only.');
const [port, path] = (await readFile(resolve(output, 'normal-chrome-profile/DevToolsActivePort'), 'utf8')).trim().split(/\r?\n/);
const response = await fetch(`http://127.0.0.1:${Number(port)}/json/version`, { signal: AbortSignal.timeout(5000) });
const version = await response.json(); assert.equal(new URL(version.webSocketDebuggerUrl).pathname, path);
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/workshop-images-browser-itr048-dc8cee/node_modules/playwright/index.mjs')));
const browser = await chromium.connectOverCDP(`http://127.0.0.1:${Number(port)}`, { timeout: 15000 });
try { console.log('Connected: ' + browser.version() + ', contexts=' + browser.contexts().length); }
finally { await browser.close(); }
