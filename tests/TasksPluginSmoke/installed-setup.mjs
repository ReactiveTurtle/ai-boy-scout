import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchTasksChrome } from './chrome.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.PLAYWRIGHT_MODULE) throw new Error('Use invoke-verify.ps1 and PLAYWRIGHT_MODULE.');
const [relativeOutput, projectId, sourceUrl] = process.argv.slice(2);
if (!relativeOutput || !/^[0-9a-f-]{36}$/i.test(projectId ?? '') || !sourceUrl) throw new Error('Pass NEW output, exact projectId and sourceUrl.');
const output = resolve(relativeOutput); await mkdir(output, { recursive: false });
const base = 'http://127.0.0.1:5207', prefix = `${base}/api/plugins/tasks/projects/${projectId}`;
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
const chrome = await launchTasksChrome(chromium, output, 'installed-setup');
const errors = [], forbidden = [], checks = [], commands = [];
try {
  const context = await chrome.browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  await context.route('**/*', route => {
    const request = route.request();
    if (new URL(request.url()).origin !== base) return route.abort();
    if (request.method() !== 'GET') {
      if (request.method() !== 'POST' || request.url() !== prefix + '/jira/check') { forbidden.push({ method: request.method(), path: new URL(request.url()).pathname }); return route.abort(); }
      commands.push('jira/check (upstream GET only)');
    }
    return route.continue();
  });
  const page = await context.newPage(); page.setDefaultTimeout(20000); page.on('pageerror', error => errors.push(error.message));
  await page.goto(base + '/extensions/tasks');
  const main = page.locator('tg-tasks'), panel = page.locator('tg-jira-source');
  await page.waitForFunction(() => !!document.querySelector('tg-tasks')?.jira);
  await main.getByRole('combobox', { name: 'Проект задач', exact: true }).selectOption(projectId);
  await page.waitForFunction(id => { const node = document.querySelector('tg-tasks'); return node?.projectId === id && !!node.jira && !node.loading.jira && Array.isArray(node.items); }, projectId);
  const catalog = await main.evaluate(node => node.request('/api/plugins'));
  assert.equal(catalog.plugins.find(plugin => plugin.id === 'tasks')?.version, '0.1.5');
  const configured = await main.evaluate(node => !!node.jira.setupCompleted);
  assert.equal(await main.evaluate(node => node.view), configured ? 'tasks' : 'jira');
  if (configured) { assert.equal(await main.locator('.setup-steps').count(), 0); await shot('installed-default-tasks.png'); await main.getByRole('button', { name: 'Настройки', exact: true }).click(); }
  assert.equal(await main.getByLabel('JIRA_TOKEN', { exact: true }).inputValue(), '');
  assert.equal(await main.getByLabel('JIRA_TOKEN', { exact: true }).getAttribute('type'), 'password');
  if (!configured) assert(await main.getByRole('button', { name: 'Источник спринта', exact: false }).isDisabled());
  const before = await main.evaluate(node => ({ taskCount: node.items.length, jiraRevision: node.jira.revision, setupCompleted: node.jira.setupCompleted, sourceUrl: node.jira.sourceUrl }));
  await geometry('installed-connection-wide'); await shot('installed-connection-wide.png');
  if (!configured) await main.getByRole('button', { name: 'Продолжить', exact: false }).click();
  const input = panel.getByRole('textbox', { name: 'Ссылка на доску Jira с быстрым фильтром', exact: true });
  await input.waitFor(); await input.fill(sourceUrl);
  const filterResponse = page.waitForResponse(response => response.url().startsWith(prefix + '/jira/source/filter?'));
  await panel.getByRole('button', { name: 'Проверить источник', exact: false }).click();
  const response = await filterResponse; const filter = await response.json();
  assert.equal(response.status(), 200, 'Real Jira exact filter failed: ' + (filter.error ?? response.status()));
  const params = new URL(sourceUrl).searchParams;
  assert.equal(filter.boardId, Number(params.get('rapidView'))); assert.equal(filter.quickFilterId, Number(params.get('quickFilter')));
  await panel.locator('.source-jql').waitFor(); assert.equal(await panel.locator('.source-jql').textContent(), filter.jql);
  await page.waitForFunction(() => { const node = document.querySelector('tg-tasks')?.shadowRoot?.querySelector('tg-jira-source'); return !!node?.sprints && !node.loading.sprints; });
  const sprints = await panel.evaluate(node => ({ boardId: node.sprints.boardId, count: node.sprints.items.length, nextStartAt: node.sprints.nextStartAt }));
  assert.equal(sprints.boardId, filter.boardId);
  await geometry('installed-source-wide'); await shot('installed-source-wide.png');
  await resize(false); await geometry('installed-source-narrow'); await shot('installed-source-narrow.png');
  await page.addStyleTag({ content: 'html { font-size:125% !important; }' }); await geometry('installed-source-large-text', 1.25); await shot('installed-source-large-text.png');
  await page.addStyleTag({ content: 'html { font-size:100% !important; }' });
  if (!configured) await panel.getByRole('button', { name: 'К подключению', exact: false }).click();
  await main.getByLabel('JIRA_TOKEN', { exact: true }).waitFor();
  await geometry('installed-connection-narrow'); await shot('installed-connection-narrow.png');
  if (!configured) await main.getByRole('button', { name: 'Продолжить', exact: false }).click();
  await input.waitFor(); assert.equal(await input.inputValue(), sourceUrl, 'Source draft lost on back/next');
  await main.getByRole('button', { name: 'Задачи', exact: true }).click(); await main.locator('.task-list').waitFor();
  assert.equal(await main.evaluate(node => node.items.length), before.taskCount, 'Read-only setup changed local tasks');
  assert.equal(await main.evaluate(node => node.jira.revision), before.jiraRevision, 'Reusing configured settings saved a new revision');
  await main.getByRole('button', { name: 'Настройки', exact: true }).click();
  if (!configured) await main.getByRole('button', { name: 'Источник спринта', exact: false }).click();
  await panel.locator('.source-jql').waitFor();
  await resize(true); await shot('installed-source-final.png');
  assert.deepEqual(errors, []); assert.deepEqual(forbidden, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, installed: true, version: '0.1.5', projectId, exactBoard: filter.boardId, exactFilter: filter.quickFilterId,
    filterName: filter.name, realFilterRead: true, sprints, before, firstRunPending: !configured, completionSaved: false, checks, commands, errors, forbidden, jiraWrites: false, settingsSaved: false, imported: false }, null, 2));
  console.log('PASS installed Tasks guided setup: configured credential reuse, real exact filter/sprints, back/next/local tasks, wide/narrow/125%; no settings/Jira writes. ' + output);

  async function shot(name) { await main.evaluate(node => { for (let parent = node.parentElement; parent; parent = parent.parentElement) if (parent.scrollHeight > parent.clientHeight) parent.scrollTop = 0; }); await page.screenshot({ path: join(output, name) }); }
  async function geometry(label, scale = 1) {
    const result = await main.evaluate(node => { const source = node.shadowRoot.querySelector('tg-jira-source'); return { width: innerWidth,
      overflow: document.documentElement.scrollWidth > innerWidth + 1 || node.scrollWidth > node.clientWidth + 1 || source.scrollWidth > source.clientWidth + 1,
      controls: [...node.shadowRoot.querySelectorAll('input,textarea,select'), ...source.shadowRoot.querySelectorAll('input')].map(input => parseFloat(getComputedStyle(input).fontSize)) }; });
    assert(!result.overflow && result.controls.every(size => size === 16 * scale), JSON.stringify({ label, result })); checks.push({ label, ...result });
  }
  async function resize(wide) { const cdp = await context.newCDPSession(page); const { windowId } = await cdp.send('Browser.getWindowForTarget'); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: wide ? 'maximized' : 'normal' } }); if (!wide) await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } }); await cdp.detach(); await page.waitForFunction(value => value ? innerWidth > 900 : innerWidth < 600, wide); }
} catch (error) {
  for (const context of chrome.browser.contexts()) for (const page of context.pages()) await page.screenshot({ path: join(output, 'failure.png') }).catch(() => {});
  throw error;
} finally { await chrome.close(); }
