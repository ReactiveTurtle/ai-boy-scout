import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchTasksChrome } from '../TasksPluginSmoke/chrome.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.PLAYWRIGHT_MODULE) throw new Error('Use invoke-verify.ps1 + PLAYWRIGHT_MODULE.');
const [relativeOutput] = process.argv.slice(2); assert(relativeOutput);
const output = resolve(relativeOutput); await mkdir(output, { recursive: false });
const base = 'http://127.0.0.1:5207', errors = [], forbidden = [], checks = [];
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
const chrome = await launchTasksChrome(chromium, output, 'recovered-jira-chrome');
try {
  const context = await chrome.browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  await context.route('**/*', route => {
    const request = route.request();
    if (new URL(request.url()).origin !== base || request.method() !== 'GET') { forbidden.push({ method: request.method(), path: new URL(request.url()).pathname }); return route.abort(); }
    return route.continue();
  });
  const page = await context.newPage(); page.setDefaultTimeout(20000); page.on('pageerror', error => errors.push(error.message));
  await page.goto(base + '/extensions/tasks', { waitUntil: 'domcontentloaded' });
  const main = page.locator('tg-tasks'), monitor = main.locator('tg-jira-monitor');
  await monitor.locator('tg-jira-worktree').first().waitFor();
  const state = await monitor.evaluate(node => structuredClone(node.snapshot));
  assert.equal(state.monitor.problem, null); assert.equal(state.monitor.enabled, true); assert(state.monitor.revision >= 2); assert(state.monitor.items.length >= 167);
  assert(state.monitor.lastCycleAt && Date.parse(state.monitor.lastCycleAt) > Date.parse('2026-12-14T08:00:00Z'));
  assert.equal(await monitor.locator('.monitor-recovery').count(), 0);
  assert.doesNotMatch(await monitor.locator('.monitor-panel').innerText(), /Задачи Jira не обновлены|Не удалось прочитать задачи Jira/);
  checks.push({ label: 'live-recovered-monitor', totalObserved: state.monitor.items.length, visibleRows: await monitor.locator('tg-jira-worktree').count(), lastReadAt: state.monitor.lastReadAt, lastCycleAt: state.monitor.lastCycleAt, problem: null });
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  const window = await cdp.send('Browser.getWindowBounds', { windowId }); assert.equal(window.bounds.windowState, 'maximized');
  await page.screenshot({ path: join(output, 'recovered-jira.png'), fullPage: false });
  assert.deepEqual(errors, []); assert.deepEqual(forbidden, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, installed: true, readOnly: true, window, checks, errors, forbidden }, null, 2));
} catch (error) { await writeFile(join(output, 'failure.json'), JSON.stringify({ passed: false, error: error.stack, checks, errors, forbidden }, null, 2)); throw error; }
finally { await chrome.close(); }
