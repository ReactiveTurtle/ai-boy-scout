import assert from 'node:assert/strict';
import { writeFile } from 'node:fs/promises';
import { join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchTasksChrome } from '../TasksPluginSmoke/chrome.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.PLAYWRIGHT_MODULE) throw new Error('Use invoke-verify + PLAYWRIGHT_MODULE.');
const [base, project, output] = process.argv.slice(2);
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
const chrome = await launchTasksChrome(chromium, output, 'worktree-actions-chrome');
const errors = [], posts = [], checks = [];
try {
  const context = await chrome.browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  await context.tracing.start({ screenshots: true, snapshots: true });
  await context.route('**/*', route => new URL(route.request().url()).origin === base ? route.continue() : route.abort());
  const page = await context.newPage(); page.setDefaultTimeout(20000); page.on('pageerror', error => errors.push(error.message));
  page.on('request', request => { if (request.method() === 'POST') posts.push({ path: new URL(request.url()).pathname, body: request.postDataJSON() }); });
  try { await page.goto(base + '/extensions/tasks', { waitUntil: 'domcontentloaded' }); }
  catch (error) { await context.tracing.stop({ path: join(output, 'failed-navigation-trace.zip') }); throw error; }
  const main = page.locator('tg-tasks'), monitor = page.locator('tg-jira-monitor');
  await main.getByRole('combobox', { name: 'Проект задач', exact: true }).selectOption(project);
  await main.getByRole('button', { name: 'Задачи', exact: true }).click();
  const node = id => monitor.locator(`[data-jira-id="${id}"] tg-jira-worktree`);
  await node('9001').getByRole('link', { name: 'Открыть worktree', exact: false }).waitFor();
  assert.match(await node('9004').locator('section.jira-worktree').innerText(), /Worktree не привязан/);
  assert.equal(await node('9004').evaluate(value => value.catalog), null, 'Unrequested catalog/candidate discovery');
  await node('9004').getByRole('button', { name: 'Выбрать существующий', exact: false }).click();
  const dialog = node('9004').getByRole('dialog');
  await dialog.getByRole('combobox', { name: 'Worktree задачи Jira', exact: true }).waitFor();
  await page.waitForFunction(() => { const main = document.querySelector('tg-tasks'); const monitor = main?.shadowRoot?.querySelector('tg-jira-monitor'); return monitor?.shadowRoot?.querySelector('[data-jira-id="9004"] tg-jira-worktree')?.catalog?.loaded; });
  const select = dialog.getByRole('combobox', { name: 'Worktree задачи Jira', exact: true });
  const options = await select.locator('option').evaluateAll(nodes => nodes.map(node => node.value).filter(Boolean)); assert(options.length >= 3);
  await select.selectOption(options[0]); await shot('fixture-link-dialog-wide.png');
  const linkPath = `${base}/api/plugins/tasks/projects/${project}/jira/issues/9004/worktree`;
  await page.route(linkPath, async route => { const response = await route.fetch(); assert.equal(response.status(), 200); await route.abort('failed'); });
  await dialog.getByRole('button', { name: 'Сохранить связь', exact: true }).click();
  await dialog.getByText('Действие не подтверждено', { exact: true }).waitFor();
  await page.waitForFunction(() => !document.querySelector('tg-tasks')?.shadowRoot?.querySelector('tg-jira-monitor')?.shadowRoot?.querySelector('[data-jira-id="9004"] tg-jira-worktree')?.busy);
  await page.unroute(linkPath); await page.reload({ waitUntil: 'domcontentloaded' }); await main.getByRole('button', { name: 'Задачи', exact: true }).click();
  await node('9004').getByRole('link', { name: 'Открыть worktree', exact: false }).waitFor();
  assert.equal(posts.filter(row => row.path.endsWith('/jira/issues/9004/worktree')).length, 1, 'Lost ACK caused another POST');
  await node('9007').getByRole('button', { name: 'Создать worktree', exact: false }).click();
  const owner = node('9007').locator('tg-worktree-create');
  const create = owner.getByRole('dialog', { name: 'Создание worktree', exact: true });
  await create.getByRole('textbox', { name: 'Задача для нового worktree', exact: true }).fill('Создай отдельную рабочую копию, код не меняй.');
  await create.getByRole('button', { name: 'Создать с ИИ', exact: true }).waitFor({ state: 'visible' });
  await page.waitForFunction(() => !!document.querySelector('tg-tasks')?.shadowRoot?.querySelector('tg-jira-monitor')?.shadowRoot?.querySelector('[data-jira-id="9007"] tg-jira-worktree')?.shadowRoot?.querySelector('tg-worktree-create')?.model);
  await geometry(create, 'create-wide'); await shot('fixture-create-ai-wide.png');
  await create.getByRole('button', { name: 'Создать с ИИ', exact: true }).click();
  await node('9007').getByRole('link', { name: 'Открыть worktree', exact: false }).waitFor();
  assert.match(await node('9007').locator('section.jira-worktree').innerText(), /Worktree создан и привязан/);
  await node('9007').scrollIntoViewIfNeeded(); await shot('fixture-bound-wide.png');
  await node('9009').getByRole('button', { name: 'Выбрать существующий', exact: false }).click();
  const linkDialog = node('9009').getByRole('dialog'); await linkDialog.getByRole('combobox', { name: 'Worktree задачи Jira' }).waitFor();
  await geometry(linkDialog, 'link-wide'); await shot('fixture-link-wide.png');
  await linkDialog.getByRole('button', { name: 'Закрыть', exact: true }).click();
  await node('9007').scrollIntoViewIfNeeded(); await shot('fixture-final-wide.png');
  assert.deepEqual(errors, []); await writeFile(join(output, 'browser-result.json'), JSON.stringify({ passed: true, installed: false, actualPrivateApis: true, realGit: true, fakePlanner: true, explicitLink: true, lostAckReceiptOnly: true, creationLinksResult: true, noAutoSuggestions: true, checks, errors, posts }, null, 2));
  await context.tracing.stop({ path: join(output, 'browser-trace.zip') });
  async function shot(name) { await page.screenshot({ path: join(output, name), fullPage: false }); }
  async function geometry(dialog, label) { const result = await dialog.evaluate(element => { const root = element.getRootNode(); return { overflow: document.documentElement.scrollWidth > innerWidth + 1, bad: [...root.querySelectorAll('dialog input,dialog textarea,dialog select,dialog button')].filter(node => { const r = node.getBoundingClientRect(); return r.width && (r.left < -1 || r.right > innerWidth + 1); }).map(node => node.tagName), inputSizes: [...root.querySelectorAll('dialog textarea,dialog select')].map(node => getComputedStyle(node).fontSize) }; }); assert(!result.overflow && !result.bad.length, label + ': overflow'); assert(result.inputSizes.every(value => parseFloat(value) >= 16)); checks.push({ label, ...result }); }
} finally { await chrome.close(); }
