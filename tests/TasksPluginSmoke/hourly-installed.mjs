import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchTasksChrome } from './chrome.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.PLAYWRIGHT_MODULE) throw new Error('Use invoke-verify.ps1 + PLAYWRIGHT_MODULE.');
const [relativeOutput, project] = process.argv.slice(2);
assert(relativeOutput && /^[0-9a-f-]{36}$/i.test(project ?? ''), 'Pass NEW output and exact project.');
const output = resolve(relativeOutput); await mkdir(output, { recursive: false });
const base = 'http://127.0.0.1:5207', errors = [], forbidden = [];
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
const chrome = await launchTasksChrome(chromium, output, 'hourly-installed-chrome');
try {
  const context = await chrome.browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  await context.route('**/*', route => {
    const request = route.request();
    if (new URL(request.url()).origin !== base || request.method() !== 'GET') {
      forbidden.push({ method: request.method(), path: new URL(request.url()).pathname }); return route.abort();
    }
    return route.continue();
  });
  const page = await context.newPage(); page.setDefaultTimeout(20000);
  page.on('pageerror', error => errors.push(error.message));
  await page.goto(base + '/extensions/tasks', { waitUntil: 'domcontentloaded' });
  const main = page.locator('tg-tasks'), monitor = page.locator('tg-jira-monitor');
  await main.getByRole('combobox', { name: 'Проект задач', exact: true }).selectOption(project);
  await main.getByRole('button', { name: 'Задачи', exact: true }).click();
  const cadence = monitor.getByText('Обновление раз в час или по кнопке «Обновить задачи Jira».', { exact: true });
  await cadence.waitFor();
  const catalog = await main.evaluate(node => node.request('/api/plugins'));
  assert.equal(catalog.plugins.find(row => row.id === 'tasks')?.version, '0.1.13');
  const before = await monitor.evaluate(node => structuredClone(node.snapshot));
  const search = monitor.getByRole('searchbox'); await search.fill('TRAVELLINE');
  await monitor.evaluate(node => node.load());
  assert.equal(await search.inputValue(), 'TRAVELLINE', 'Local snapshot read cleared input.');
  const after = await monitor.evaluate(node => structuredClone(node.snapshot));
  assert.equal(after.monitor.lastReadAt, before.monitor.lastReadAt, 'Local GET must not invent a successful Jira read.');
  await search.fill(''); await cadence.scrollIntoViewIfNeeded();
  const geometry = await monitor.evaluate(node => ({
    overflow: document.documentElement.scrollWidth > innerWidth + 1,
    inputSizes: [...node.shadowRoot.querySelectorAll('input')].map(item => getComputedStyle(item).fontSize)
  }));
  assert(!geometry.overflow && geometry.inputSizes.every(size => parseFloat(size) >= 16));
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  const window = await cdp.send('Browser.getWindowBounds', { windowId });
  assert.equal(window.bounds.windowState, 'maximized');
  await page.screenshot({ path: join(output, 'hourly-installed.png'), fullPage: false });
  assert.deepEqual(errors, []); assert.deepEqual(forbidden, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, installed: true, version: '0.1.13', project,
    window, geometry, lastReadAt: after.monitor.lastReadAt, tasks: after.monitor.items.length,
    existingProblem: after.monitor.problem?.code, decisionId: after.monitor.problem?.decisionId,
    snapshotReadKeepsInput: true, noInventedJiraReadTime: true, serverWrites: false, manualButtonClicked: false,
    errors, forbidden }, null, 2));
} catch (error) {
  await writeFile(join(output, 'failure.json'), JSON.stringify({ passed: false, error: error.stack, errors, forbidden }, null, 2)); throw error;
} finally { await chrome.close(); }
