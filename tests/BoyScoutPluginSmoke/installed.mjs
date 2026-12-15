import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.PLAYWRIGHT_MODULE) throw new Error('Use invoke-verify.ps1 with PLAYWRIGHT_MODULE.');
const [projectId, reportId, destination] = process.argv.slice(2), base = 'http://127.0.0.1:5207', output = resolve(destination);
await mkdir(output, { recursive: false });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const errors = [], writes = [];
try {
  const context = await browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  const page = await context.newPage(); page.setDefaultTimeout(25000); page.on('pageerror', error => errors.push(error.message));
  await context.route('**/*', route => {
    const request = route.request(); if (!['GET', 'HEAD', 'OPTIONS'].includes(request.method())) { writes.push(request.url()); return route.abort(); }
    return route.continue();
  });
  await page.goto(base + '/extensions/boy-scout'); const panel = page.locator('tg-boy-scout');
  await panel.getByRole('combobox', { name: 'Проект Boy Scout', exact: true }).waitFor();
  await panel.getByRole('combobox', { name: 'Проект Boy Scout', exact: true }).selectOption(projectId);
  await panel.locator('.row').first().waitFor();
  await panel.getByRole('searchbox').fill(reportId); await panel.getByRole('button', { name: 'Найти', exact: true }).click();
  await panel.locator('.row').filter({ hasText: reportId }).click();
  await page.waitForFunction(id => document.querySelector('tg-boy-scout')?.detail?.id === id, reportId);
  await panel.locator('.prose').first().waitFor();
  await page.screenshot({ path: join(output, 'wide.png'), fullPage: false });
  await panel.locator('.detail').scrollIntoViewIfNeeded(); await page.screenshot({ path: join(output, 'wide-report.png'), fullPage: false });
  await panel.getByRole('button', { name: 'История', exact: true }).click();
  await panel.getByRole('heading', { name: 'Сохранённая прежняя история', exact: true }).waitFor();
  await page.screenshot({ path: join(output, 'history.png'), fullPage: false });
  await panel.getByRole('button', { name: 'Наблюдение и проверка', exact: true }).click();
  const cdp = await context.newCDPSession(page); const { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } }); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } });
  await page.waitForFunction(() => innerWidth < 600); await panel.locator('.detail').scrollIntoViewIfNeeded();
  const geometry = await panel.evaluate(node => ({ width: innerWidth, overflow: document.documentElement.scrollWidth > innerWidth + 1, localOverflow: node.scrollWidth > node.clientWidth + 1,
    controls: [...node.shadowRoot.querySelectorAll('input,textarea,select')].map(item => parseFloat(getComputedStyle(item).fontSize)) }));
  assert(!geometry.overflow && !geometry.localOverflow); assert(geometry.controls.every(size => size >= 16));
  await page.screenshot({ path: join(output, 'narrow.png'), fullPage: false });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } }); await cdp.detach(); await page.waitForFunction(() => innerWidth > 900);
  await panel.evaluate(node => { for (let parent = node.parentElement; parent; parent = parent.parentElement) if (parent.scrollHeight > parent.clientHeight) parent.scrollTop = 0; });
  await page.screenshot({ path: join(output, 'final.png'), fullPage: false });
  assert.deepEqual(errors, []); assert.deepEqual(writes, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, installed: true, readOnly: true, projectId, reportId, errors, writes, geometry }, null, 2));
  console.log('PASS installed Boy Scout: original report/history, read-only browser, wide/narrow, no mutation or AI start. ' + output);
} catch (error) { for (const page of browser.contexts().flatMap(item => item.pages())) await page.screenshot({ path: join(output, 'failure.png') }).catch(() => {}); throw error; }
finally { await browser.close(); }
