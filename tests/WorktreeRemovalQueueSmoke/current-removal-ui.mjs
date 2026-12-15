import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1. Read-only installed UI; no removal/retry/Start/Stop/build.');
const output = resolve(process.argv[2]), version = process.argv[3]; await mkdir(output, { recursive: false });
const base = 'http://127.0.0.1:5207', projectId = '37db93da-0111-4b8f-ba22-db7b003d91bb';
let context, page; const checks = [], errors = [], blockedWrites = [], screenshots = [];
try {
  const plugins = await (await fetch(base + '/api/plugins')).json();
  assert.equal(plugins.plugins.find(item => item.id === 'git-worktrees')?.version, version);
  const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? 'C:/Users/denis.aktuganov/AppData/Local/npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs'));
  context = await chromium.launchPersistentContext(join(output, 'owned-profile'), { channel: 'chrome', headless: false, viewport: null, args: ['--start-maximized'] });
  await context.route('**/api/**', route => {
    if (!['GET', 'HEAD', 'OPTIONS'].includes(route.request().method())) { blockedWrites.push({ method: route.request().method(), url: route.request().url() }); return route.abort(); }
    return route.continue();
  });
  page = context.pages()[0]; page.setDefaultTimeout(20000); page.on('pageerror', error => errors.push(error.message));
  const shot = async name => { const file = join(output, name + '.png'); await page.screenshot({ path: file, timeout: 10000 }); screenshots.push(file); };
  await page.goto(`${base}/projects/${projectId}`, { waitUntil: 'domcontentloaded', timeout: 60000 });
  const catalog = page.locator('tg-worktree-catalog'), search = catalog.getByRole('searchbox', { name: 'Поиск worktree' });
  await search.fill('docs-agent-jira-sentry-context');
  const row = catalog.locator('.worktree-card[data-tree]').filter({ hasText: 'docs-agent-jira-sentry-context' });
  await row.first().waitFor(); assert.equal(await row.count(), 1);
  const pin = row.locator('.pin-action');
  assert(await pin.evaluate(node => node.classList.contains('copy-value') && node.nextElementSibling?.classList.contains('worktree-name')));
  assert.equal((await pin.innerText()).replace('push_pin', '').trim(), '');
  const removal = row.locator('tg-worktree-remove'), decision = removal.locator('.row-decision .removal-decision');
  await decision.getByRole('button', { name: 'Повторить', exact: true }).waitFor();
  assert(await decision.getByRole('button', { name: 'Повторить', exact: true }).isEnabled());
  const text = await decision.innerText();
  assert(!text.includes('AInbox')); assert(text.includes('Сохранён ваш выбор удалить локальную ветку'));
  await decision.getByRole('button', { name: 'Отменить продолжение', exact: true }).waitFor();
  await row.scrollIntoViewIfNeeded(); await shot('retry-real-no-action');
  await removal.getByRole('button', { name: 'Текущая операция', exact: true }).click();
  const removalDialog = removal.locator('dialog.removal-dialog');
  assert.equal(await removalDialog.locator('h2').innerText(), 'Удалить worktree?');
  await shot('retry-dialog-real-no-action');
  await removalDialog.getByRole('button', { name: 'Закрыть', exact: true }).click();
  checks.push('Real pending original operation: visible enabled retry/cancel, no AInbox footer, deleteBranch=true warning preserved; neither action executed');
  await search.fill('34756');
  const launchRow = catalog.locator('.worktree-card[data-tree]').filter({ hasText: '34756' }).first(), summary = launchRow.locator('tg-application-launch-summary');
  await summary.waitFor();
  await page.waitForFunction(node => !node.reading && node.state?.launchPresentation?.length === 5, await summary.elementHandle(), { timeout: 60000 });
  const expected = ['ExtranetApi', 'ExtranetWeb', 'InternalApi', 'PublicApi', 'nginx'];
  assert.deepEqual(await summary.locator('.service-dot').evaluateAll(nodes => nodes.map(node => node.dataset.component)), expected);
  const group = summary.locator('.indicator-group');
  assert.equal(await group.evaluate(node => getComputedStyle(node).borderTopWidth), '1px');
  await shot('five-dots-and-pin-real');
  await group.focus(); await page.keyboard.press('Space');
  const popover = summary.locator('.launch-popover'); await popover.waitFor();
  await popover.getByRole('button', { name: 'Пересобрать UI', exact: true }).waitFor();
  for (const component of expected) assert((await popover.innerText()).includes(component));
  await shot('five-app-controls-real'); await page.keyboard.press('Escape'); await popover.waitFor({ state: 'hidden' });
  assert(await group.evaluate(node => node.getRootNode().activeElement === node));
  checks.push('Five installed ordered dots incl nginx, 1px contour, actual popover and rebuild-UI control, Space/Escape/focus; no Start/Stop/build executed');
  assert.deepEqual(errors, []); assert.deepEqual(blockedWrites, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, installed: true, version, checks, screenshots, errors, blockedWrites, nativeCommands: false, numericViewport: false }, null, 2));
  console.log('PASS real installed retry/pin/five-dot display, visible maximized Chrome; read-only: ' + output);
} catch (error) {
  try { await page?.screenshot({ path: join(output, 'failure-actual.png'), timeout: 5000 }); } catch {}
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: false, error: error.message, checks, screenshots, errors, blockedWrites }, null, 2)); throw error;
} finally { await context?.close(); }
