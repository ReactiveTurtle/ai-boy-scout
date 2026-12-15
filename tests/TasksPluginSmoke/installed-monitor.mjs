import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchTasksChrome } from './chrome.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.PLAYWRIGHT_MODULE) throw new Error('Use invoke-verify.ps1 and PLAYWRIGHT_MODULE.');
const [relativeOutput, project] = process.argv.slice(2);
if (!relativeOutput || !/^[0-9a-f-]{36}$/i.test(project ?? '')) throw new Error('Pass NEW output and exact projectId.');
const output = resolve(relativeOutput); await mkdir(output, { recursive: false });
const base = 'http://127.0.0.1:5207';
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
const chrome = await launchTasksChrome(chromium, output, 'installed-monitor-chrome');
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
  await page.waitForFunction(id => { const node = document.querySelector('tg-tasks'); return node?.projectId === id && !!node.jira; }, project);
  await main.getByRole('button', { name: 'Задачи', exact: true }).click();
  await page.waitForFunction(() => !!document.querySelector('tg-tasks')?.shadowRoot?.querySelector('tg-jira-monitor')?.snapshot?.monitor?.lastCycleAt);
  const catalog = await main.evaluate(node => node.request('/api/plugins')); assert.equal(catalog.plugins.find(row => row.id === 'tasks')?.version, '0.1.6');
  const summary = await monitor.evaluate(node => ({ enabled: node.snapshot.monitor.enabled, count: node.snapshot.monitor.items.length, lastReadAt: node.snapshot.monitor.lastReadAt, lastCycleAt: node.snapshot.monitor.lastCycleAt, problem: node.snapshot.monitor.problem?.code ?? null }));
  assert(summary.enabled && !summary.problem, 'Installed monitoring is not running cleanly: ' + JSON.stringify(summary));
  await geometry('installed-wide'); await shot('installed-monitor-wide.png');
  await monitor.getByRole('button', { name: 'Ранее на мне', exact: false }).click(); await shot('installed-previous-wide.png');
  await monitor.getByRole('button', { name: 'На мне', exact: false }).click();
  const session = await context.newCDPSession(page); const { windowId } = await session.send('Browser.getWindowForTarget');
  await session.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await session.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } });
  await geometry('installed-narrow'); await shot('installed-monitor-narrow.png');
  await session.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  await monitor.evaluate(node => node.load()); await shot('installed-monitor-final.png');
  assert.deepEqual(errors, []); assert.deepEqual(forbidden, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, installed: true, version: '0.1.6', project, summary, checks, errors, forbidden, browserWrites: false, actualJiraReassignmentNotForced: true }, null, 2));
  async function shot(name) { await page.screenshot({ path: join(output, name), fullPage: false }); }
  async function geometry(label) {
    const result = await monitor.evaluate(node => ({ overflow: document.documentElement.scrollWidth > innerWidth + 1,
      bad: [...node.shadowRoot.querySelectorAll('input,button,h2,h3,p,a')].filter(item => { const rect = item.getBoundingClientRect(); return rect.width && (rect.left < -1 || rect.right > innerWidth + 1); }).map(item => item.tagName),
      inputSizes: [...node.shadowRoot.querySelectorAll('input')].map(item => getComputedStyle(item).fontSize) }));
    assert(!result.overflow && !result.bad.length, label + ': overflow ' + JSON.stringify(result)); assert(result.inputSizes.every(value => parseFloat(value) >= 16), 'Input text too small'); checks.push({ label, ...result });
  }
} finally { await chrome.close(); }
