import assert from 'node:assert/strict';
import { writeFile } from 'node:fs/promises';
import { join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchTasksChrome } from './chrome.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.PLAYWRIGHT_MODULE) throw new Error('Use invoke-verify.ps1 + PLAYWRIGHT_MODULE.');
const [base, project, output] = process.argv.slice(2);
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
const chrome = await launchTasksChrome(chromium, output, 'sprints-chrome');
const errors = [], checks = [];
try {
  const context = await chrome.browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  await context.route('**/*', route => new URL(route.request().url()).origin === base ? route.continue() : route.abort());
  const page = await context.newPage(); page.setDefaultTimeout(20000); page.on('pageerror', error => errors.push(error.message));
  const pendingRequests = new Set();
  page.on('request', request => pendingRequests.add(request));
  page.on('requestfinished', request => pendingRequests.delete(request)); page.on('requestfailed', request => pendingRequests.delete(request));
  const path = `${base}/api/plugins/tasks/projects/${project}/jira/monitor`;
  await page.goto(base + '/extensions/tasks', { waitUntil: 'domcontentloaded' });
  const main = page.locator('tg-tasks'), monitor = page.locator('tg-jira-monitor');
  await main.getByRole('combobox', { name: 'Проект задач', exact: true }).selectOption(project);
  await main.getByRole('button', { name: 'Задачи', exact: true }).click();
  await page.waitForFunction(() => document.querySelector('tg-tasks')?.shadowRoot?.querySelector('tg-jira-monitor')?.snapshot?.monitor?.items?.length === 51);
  const card = id => monitor.locator(`[data-jira-id="${id}"]`);
  assert.equal(await card('9001').locator('[data-sprint-state="active"]').count(), 1);
  assert.equal(await card('9002').locator('[data-sprint-state="future"]').count(), 1);
  assert.equal(await card('9003').locator('[data-sprint-state="closed"]').count(), 1);
  assert.equal(await card('9004').locator('.issue-sprints li').count(), 2);
  assert.equal(await card('9004').locator('.issue-sprints li').first().getAttribute('data-sprint-state'), 'active');
  assert.match(await card('9005').locator('.sprint-unknown').innerText(), /Спринт не подтверждён/);
  assert.match(await card('9006').locator('.sprint-none').innerText(), /Без спринта/);
  // Real fixture owner HTTP, no browser-mocked sprint states in this screenshot.
  await card('9001').scrollIntoViewIfNeeded(); await shot('sprints-fixture-wide.png'); await geometry('wide');
  const before = await monitor.evaluate(node => ({ readAt: node.snapshot.monitor.lastReadAt, id: node.snapshot.monitor.items[0].issue.id }));
  let release, entered;
  const held = new Promise(resolve => entered = resolve), resume = new Promise(resolve => release = resolve);
  await page.route(path, async route => { if (route.request().method() !== 'GET') return route.continue(); entered(); await resume; await route.continue(); });
  const refresh = monitor.evaluate(node => node.load()); await held;
  await monitor.getByRole('searchbox', { name: 'Поиск задач Jira', exact: true }).fill('9004');
  assert.equal(await monitor.locator('.monitor-row').count(), 1);
  assert.equal(await card('9004').locator('.issue-sprints li').count(), 2);
  assert.equal(await monitor.evaluate(node => node.snapshot.monitor.lastReadAt), before.readAt);
  release(); await refresh; await page.unroute(path);
  await monitor.getByRole('searchbox', { name: 'Поиск задач Jira', exact: true }).fill('');
  await page.route(path, route => route.request().method() === 'GET' ? route.fulfill({ status: 503, json: { error: 'Owned browser fixture: monitor read unavailable.' } }) : route.continue());
  await monitor.evaluate(node => node.load());
  assert.equal(await card('9001').locator('[data-sprint-state="active"]').count(), 1);
  assert.equal(await monitor.evaluate(node => node.snapshot.monitor.lastReadAt), before.readAt);
  await page.unroute(path); await monitor.evaluate(node => node.load());
  // Browser-only legacy/error/XSS projection is labelled separately from actual HTTP.
  await monitor.evaluate(node => {
    const snapshot = structuredClone(node.snapshot);
    const row = snapshot.monitor.items.find(row => row.issue.id === '9006'); delete row.issue.sprints;
    snapshot.monitor.items.find(row => row.issue.id === '9001').issue.sprints.items[0].name = '<img src=x onerror=alert(1)> Спринт';
    node.cancel(); node.snapshot = snapshot;
  });
  assert.match(await card('9006').locator('.sprint-unknown').innerText(), /Данных о спринте пока нет/);
  assert.equal(await card('9006').locator('.sprint-none').count(), 0);
  assert.match(await card('9001').locator('.sprint-name').innerText(), /<img src=x onerror=alert\(1\)>/);
  assert.equal(await card('9001').locator('img').count(), 0);
  await monitor.evaluate(node => node.load());
  const session = await context.newCDPSession(page); const { windowId } = await session.send('Browser.getWindowForTarget');
  await session.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await session.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } });
  await page.waitForFunction(() => innerWidth < 600);
  await card('9004').scrollIntoViewIfNeeded(); await geometry('narrow-long-name'); await shot('sprints-fixture-narrow.png');
  await session.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  await page.waitForFunction(() => innerWidth > 1000);
  await page.reload({ waitUntil: 'domcontentloaded' });
  await main.getByRole('button', { name: 'Задачи', exact: true }).click();
  await card('9001').locator('[data-sprint-state="active"]').waitFor(); await card('9001').scrollIntoViewIfNeeded(); await shot('sprints-fixture-final.png');
  assert.deepEqual(errors, []);
  await writeFile(join(output, 'sprints-browser-result.json'), JSON.stringify({ passed: true, installed: false, actualOwnerApi: true, states: ['active', 'future', 'closed', 'none', 'unknown', 'multiple'], errorRetainsRows: true, delayedReadKeepsSearchAndFreshness: true, legacyAndXssProjection: 'browser-only-labelled', checks, errors }, null, 2));
  async function shot(name) {
    try { await page.screenshot({ path: join(output, name), fullPage: false }); }
    catch (error) {
      const diagnostic = await page.evaluate(() => ({ fontsStatus: document.fonts.status, faces: [...document.fonts].map(face => ({ family: face.family, status: face.status, weight: face.weight })),
        resources: performance.getEntriesByType('resource').filter(entry => /font|woff/.test(entry.name)).map(entry => ({ name: new URL(entry.name).pathname, duration: entry.duration, transferSize: entry.transferSize })) }));
      await writeFile(join(output, 'font-diagnostic.json'), JSON.stringify({ ...diagnostic, pendingRequests: [...pendingRequests].map(request => new URL(request.url()).pathname), error: error.message }, null, 2));
      const control = await context.newCDPSession(page); const capture = await control.send('Page.captureScreenshot', { format: 'png', captureBeyondViewport: false });
      await writeFile(join(output, 'diagnostic-font-blocked.png'), Buffer.from(capture.data, 'base64')); throw error;
    }
  }
  async function geometry(label) {
    const result = await monitor.evaluate(node => ({ overflow: document.documentElement.scrollWidth > innerWidth + 1,
      bad: [...node.shadowRoot.querySelectorAll('.issue-sprints,.issue-sprints li,.sprint-name,.sprint-state')].filter(item => { const r = item.getBoundingClientRect(); return r.width && (r.left < -1 || r.right > innerWidth + 1 || item.scrollWidth > item.clientWidth + 1); }).map(item => item.className),
      nameSizes: [...node.shadowRoot.querySelectorAll('.sprint-name')].map(item => getComputedStyle(item).fontSize),
      stateSizes: [...node.shadowRoot.querySelectorAll('.sprint-state')].map(item => getComputedStyle(item).fontSize) }));
    assert(!result.overflow && !result.bad.length, label + ': overflow ' + JSON.stringify(result));
    assert(result.nameSizes.every(value => parseFloat(value) >= 16) && result.stateSizes.every(value => parseFloat(value) >= 14)); checks.push({ label, ...result });
  }
} finally { await chrome.close(); }
