import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchTasksChrome } from './chrome.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.PLAYWRIGHT_MODULE) throw new Error('Use invoke-verify.ps1 + PLAYWRIGHT_MODULE.');
const [relativeOutput, project] = process.argv.slice(2);
if (!relativeOutput || !/^[0-9a-f-]{36}$/i.test(project ?? '')) throw new Error('Pass NEW output and exact project.');
const output = resolve(relativeOutput); await mkdir(output, { recursive: false }); const base = 'http://127.0.0.1:5207';
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
const chrome = await launchTasksChrome(chromium, output, 'sprints-installed-chrome');
const errors = [], forbidden = [], checks = [];
try {
  const context = await chrome.browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  await context.route('**/*', route => {
    const request = route.request();
    if (new URL(request.url()).origin !== base || request.method() !== 'GET') { forbidden.push({ method: request.method(), path: new URL(request.url()).pathname }); return route.abort(); }
    return route.continue();
  });
  const page = await context.newPage(); page.setDefaultTimeout(20000); page.on('pageerror', error => errors.push(error.message));
  await page.goto(base + '/extensions/tasks', { waitUntil: 'domcontentloaded' });
  const main = page.locator('tg-tasks'), monitor = page.locator('tg-jira-monitor');
  await main.getByRole('combobox', { name: 'Проект задач', exact: true }).selectOption(project);
  await main.getByRole('button', { name: 'Задачи', exact: true }).click();
  await page.waitForFunction(() => !!document.querySelector('tg-tasks')?.shadowRoot?.querySelector('tg-jira-monitor')?.snapshot?.monitor?.items?.length);
  const catalog = await main.evaluate(node => node.request('/api/plugins')); assert.equal(catalog.plugins.find(row => row.id === 'tasks')?.version, '0.1.8');
  const snapshot = await monitor.evaluate(node => structuredClone(node.snapshot));
  const displayed = await monitor.locator('.monitor-row').evaluateAll(nodes => nodes.map(node => node.dataset.jiraId));
  for (const id of displayed) {
    const row = snapshot.monitor.items.find(row => row.issue.id === id), card = monitor.locator(`[data-jira-id="${id}"]`);
    if (!row.issue.sprints || row.issue.sprints.error) assert.equal(await card.locator('.sprint-unknown').count(), 1);
    else if (!row.issue.sprints.items.length) assert.equal(await card.locator('.sprint-none').count(), 1);
    else assert.equal(await card.locator('.issue-sprints li').count(), row.issue.sprints.items.length);
  }
  await monitor.locator('.monitor-row').first().scrollIntoViewIfNeeded(); await geometry('installed-wide'); await shot('installed-sprints-wide.png');
  const session = await context.newCDPSession(page); const { windowId } = await session.send('Browser.getWindowForTarget');
  await session.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await session.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } });
  await page.waitForFunction(() => innerWidth < 600);
  await monitor.locator('.monitor-row').first().scrollIntoViewIfNeeded(); await geometry('installed-narrow'); await shot('installed-sprints-narrow.png');
  await session.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  await page.waitForFunction(() => innerWidth > 1000);
  await monitor.locator('.monitor-row').first().scrollIntoViewIfNeeded(); await shot('installed-sprints-final.png');
  assert.deepEqual(errors, []); assert.deepEqual(forbidden, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, installed: true, version: '0.1.8', project, browserWrites: false, displayedRows: displayed.length,
    total: snapshot.monitor.items.length, knownSprintData: snapshot.monitor.items.filter(row => row.issue.sprints && !row.issue.sprints.error).length,
    legacyUnknown: snapshot.monitor.items.filter(row => !row.issue.sprints).length, existingProblem: snapshot.monitor.problem?.code, decisionId: snapshot.monitor.problem?.decisionId,
    freshJiraReadByBrowser: false, checks, errors, forbidden }, null, 2));
  async function shot(name) { await page.screenshot({ path: join(output, name), fullPage: false }); }
  async function geometry(label) {
    const result = await monitor.evaluate(node => ({ overflow: document.documentElement.scrollWidth > innerWidth + 1,
      bad: [...node.shadowRoot.querySelectorAll('.issue-sprints,.issue-sprints li,.sprint-name,.sprint-state,.sprint-none,.sprint-unknown')].filter(item => { const r = item.getBoundingClientRect(); return r.width && (r.left < -1 || r.right > innerWidth + 1 || item.scrollWidth > item.clientWidth + 1); }).map(item => item.className) }));
    assert(!result.overflow && !result.bad.length, label + ': overflow ' + JSON.stringify(result)); checks.push({ label, ...result });
  }
} finally { await chrome.close(); }
