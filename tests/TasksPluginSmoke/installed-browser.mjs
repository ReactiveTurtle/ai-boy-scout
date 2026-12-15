import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.PLAYWRIGHT_MODULE) throw new Error('Use invoke-verify.ps1 and PLAYWRIGHT_MODULE.');
const output = resolve(process.argv[2] ?? '');
if (!process.argv[2]) throw new Error('Pass new evidence output directory.');
await mkdir(output, { recursive: false });
const base = 'http://127.0.0.1:5207';
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const errors = [], writes = [];
try {
  const context = await browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  await context.route('**/*', route => {
    const request = route.request();
    if (new URL(request.url()).origin !== base) return route.abort();
    if (request.method() !== 'GET') { writes.push({ method: request.method(), path: new URL(request.url()).pathname }); return route.abort(); }
    return route.continue();
  });
  const page = await context.newPage(); page.setDefaultTimeout(45000); page.on('pageerror', error => errors.push(error.message));
  await page.goto(base + '/extensions/tasks');
  const menu = page.getByRole('link', { name: 'Задачи', exact: true }); await menu.waitFor(); assert.equal(await menu.getAttribute('href'), '/extensions/tasks');
  await menu.click();
  const panel = page.locator('tg-tasks');
  await page.waitForFunction(() => { const node = document.querySelector('tg-tasks'); return node?.projects?.length > 0 && Array.isArray(node.items) && !!node.jira; });
  assert.equal(await page.getByRole('heading', { name: 'Задачи', exact: true }).count(), 1);
  await panel.locator('.task-list').waitFor(); await geometry('tasks'); await page.screenshot({ path: join(output, 'installed-tasks.png') });
  const observed = await panel.evaluate(node => ({ projectId: node.projectId, projectCount: node.projects.length, taskCount: node.items.length,
    jiraRevision: node.jira.revision, tokenConfigured: node.jira.tokenConfigured, canStoreToken: node.jira.canStoreToken,
    errors: node.errors, worktreeLoaded: !!node.catalog?.loaded, worktreeError: node.catalog?.error ?? null }));
  assert(!observed.errors.tasks && !observed.errors.jira, JSON.stringify(observed.errors));
  await panel.getByRole('button', { name: 'Подключение Jira', exact: false }).click();
  await panel.getByRole('textbox', { name: 'JIRA_BASE_URL', exact: true }).waitFor();
  assert.equal(await panel.getByLabel('JIRA_TOKEN', { exact: true }).getAttribute('type'), 'password');
  assert.equal(await panel.getByLabel('JIRA_TOKEN', { exact: true }).inputValue(), '');
  await panel.getByRole('button', { name: 'Сохранить настройки', exact: false }).waitFor();
  await panel.getByRole('button', { name: 'Проверить подключение', exact: false }).waitFor();
  await geometry('jira'); await page.screenshot({ path: join(output, 'installed-jira.png') });
  assert.deepEqual(errors, []); assert.deepEqual(writes, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, base, installed: true, readOnly: true, jiraCheckExecuted: false, errors, writes, observed }, null, 2));
  console.log('PASS installed Tasks real menu/list/Jira fields, no writes/Jira check, visible maximized Chrome. ' + output);
  async function geometry(label) {
    const view = await panel.evaluate(node => ({ width: innerWidth, overflow: document.documentElement.scrollWidth > innerWidth + 1 || node.scrollWidth > node.clientWidth + 1,
      controls: [...node.shadowRoot.querySelectorAll('input,textarea,select')].map(item => parseFloat(getComputedStyle(item).fontSize)) }));
    assert(!view.overflow && view.width > 900 && view.controls.every(size => size === 16), JSON.stringify({ label, view }));
  }
} catch (error) {
  for (const page of browser.contexts().flatMap(context => context.pages())) await page.screenshot({ path: join(output, 'failure.png') }).catch(() => {});
  throw error;
} finally { await browser.close(); }
