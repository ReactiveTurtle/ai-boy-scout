import { createServer } from 'node:http';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const software = process.argv.includes('--software-rendering');
const output = resolve('artifacts/coordinator-chrome-probe-' + Date.now()); await mkdir(output, { recursive: true });
const steps = [], errors = [], requests = [];
const record = async (step, detail = {}) => { steps.push({ step, at: new Date().toISOString(), ...detail }); await writeFile(resolve(output, 'result.json'), JSON.stringify({ software, steps, errors, requests }, null, 2)); console.log(step, JSON.stringify(detail)); };
const server = createServer((request, response) => { requests.push(request.url); response.writeHead(200, { 'Content-Type': 'text/html; charset=utf-8' }); response.end('<!doctype html><html lang="ru"><meta charset="utf-8"><title>Проверка Chrome</title><body><h1>Проверка видимого Chrome</h1><p>Локальная страница без TodoGraph, плагинов и модели.</p></body></html>'); });
await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
const url = 'http://127.0.0.1:' + server.address().port;
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/workshop-images-browser-itr048-dc8cee/node_modules/playwright/index.mjs')));
let browser;
try {
  await record('starting', { url, output });
  browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized', ...(software ? ['--disable-gpu'] : [])], timeout: 30000 });
  await record('launched', { version: browser.version() });
  const context = await browser.newContext({ viewport: null }), page = await context.newPage();
  await record('page-created');
  await page.goto(url, { waitUntil: 'domcontentloaded', timeout: 15000 });
  await record('document-loaded', { title: await page.title(), viewport: await page.evaluate(() => ({ width: innerWidth, height: innerHeight })) });
  await page.screenshot({ path: resolve(output, 'probe.png'), timeout: 15000 });
  await record('passed');
} catch (error) { errors.push(error.stack); await record('failed'); throw error; }
finally { await browser?.close().catch(() => {}); await new Promise(resolve => server.close(resolve)); }
