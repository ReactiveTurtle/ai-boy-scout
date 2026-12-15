import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

const [base, projectId, directory, root] = process.argv.slice(2);
const output = join(root, 'quiescent-recovery-browser'); await mkdir(output);
const endpoint = `${base}/api/projects/${projectId}/worktree/application?${new URLSearchParams({ directory })}`;
const before = await (await fetch(endpoint)).json();
const siblings = Object.fromEntries(before.services.filter(service => ['Api', 'Web'].includes(service.name)).map(service => [service.name, service.processIds]));
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/sidebar-concept-browser-82d47/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const errors = [];
try {
  const context = await browser.newContext({ viewport: null, reducedMotion: 'reduce' }), page = await context.newPage();
  page.on('pageerror', error => errors.push(error.message)); page.setDefaultTimeout(30000);
  await page.goto(`${base}/projects/${projectId}/worktree?${new URLSearchParams({ directory, tab: 'plugin:application-launch:tg-application-launch' })}`, { waitUntil: 'domcontentloaded' });
  const widget = page.locator('tg-application-launch');
  const recovery = widget.getByRole('region', { name: 'Восстановление потерянной попытки', exact: true });
  await recovery.getByRole('button', { name: 'Проверить восстановление', exact: true }).click();
  await recovery.getByRole('button', { name: 'Отправить запрос восстановления', exact: true }).waitFor();
  assert.match(await recovery.innerText(), /Исходный intent и история сохранятся/);
  await recovery.scrollIntoViewIfNeeded();
  await page.screenshot({ path: join(output, 'preview-wide.png'), fullPage: true });
  await recovery.getByRole('button', { name: 'Отправить запрос восстановления', exact: true }).click();
  await recovery.getByRole('button', { name: 'Эффекты проверены — согласен', exact: true }).click();
  await recovery.getByRole('button', { name: 'Завершить эту попытку', exact: true }).click();
  await widget.getByText('Учёт исходной попытки завершён с сохранением истории. Запуск не повторялся.', { exact: true }).waitFor();
  await recovery.waitFor({ state: 'detached' });
  await page.screenshot({ path: join(output, 'completed-wide.png'), fullPage: true });
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 950 } });
  await page.waitForFunction(() => innerWidth < 700);
  assert.equal(await widget.evaluate(node => node.scrollWidth > node.clientWidth + 1), false);
  await page.screenshot({ path: join(output, 'completed-narrow.png'), fullPage: true });
  const after = await (await fetch(endpoint)).json();
  assert.equal(after.services.find(service => service.name === 'Tools').canStart, true);
  for (const [name, pids] of Object.entries(siblings)) {
    const sibling = after.services.find(service => service.name === name);
    assert.equal(sibling.state, 'Running'); assert.deepEqual(sibling.processIds, pids);
  }
  assert.deepEqual(errors, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, visibleChrome: true, viewport: null,
    maximizedPrimaryWindow: true, wideAndNarrowChecked: true, sameRuntimeUnknownRecovered: true,
    siblingPidsPreserved: true, noAutoStart: true, realAInbox: false, realServiceManagement: false, errors }, null, 2));
} finally { await browser.close(); }
