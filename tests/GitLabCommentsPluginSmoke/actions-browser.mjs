import assert from 'node:assert/strict';
import { writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [base, projectId, folder] = process.argv.slice(2), output = resolve(folder);
assert(output.includes(join('artifacts', 'gitlab-comments')));
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(60000);
const errors = [], checks = []; page.on('pageerror', error => errors.push(error.message));
await context.route('**/*', route => new URL(route.request().url()).origin === new URL(base).origin ? route.continue() : route.abort());
const widget = page.locator('tg-gitlab-comments'), thread = widget.getByRole('article', { name: 'Обсуждение d-1', exact: true }), other = widget.getByRole('article', { name: 'Обсуждение d-2', exact: true });
const region = thread.getByRole('region', { name: 'Закрытие обсуждения d-1', exact: true });
const settled = () => page.waitForFunction(() => { const node = document.querySelector('tg-gitlab-comments'); return node?.worktree && !node.busy && !node.loading && !node.resolution.running; });
const stats = async () => (await page.request.get(base + '/fixture/action-stats')).json();
async function capture(name) {
  await thread.scrollIntoViewIfNeeded();
  const layout = await thread.evaluate(node => ({ overflow: document.documentElement.scrollWidth > innerWidth + 1,
    clipped: [...node.querySelectorAll('button,summary')].filter(el => el.getClientRects().length && el.scrollWidth > el.clientWidth + 3).map(el => el.textContent.trim()),
    controlSizes: [...node.querySelectorAll('button,select,textarea')].filter(el => el.getClientRects().length).map(el => ({ tag: el.tagName, size: parseFloat(getComputedStyle(el).fontSize) })) }));
  assert.equal(layout.overflow, false); assert.deepEqual(layout.clipped, []); assert(layout.controlSizes.every(({ tag, size }) => size >= (['TEXTAREA', 'SELECT'].includes(tag) ? 16 : 14)));
  checks.push({ name, ...layout }); await page.screenshot({ path: join(output, name + '.png') }); await thread.screenshot({ path: join(output, name + '-detail.png') });
}
let release; const held = new Promise(resolve => release = resolve); let delay = false;
try {
  await page.goto(base); await settled();
  assert.equal(await thread.getAttribute('data-collapsed'), 'true');
  await capture('actions-resolved-minimum-wide');
  await thread.getByRole('button', { name: 'Развернуть решённое обсуждение d-1', exact: true }).click();
  const expandOther = other.getByRole('button', { name: 'Развернуть решённое обсуждение d-2', exact: true });
  if (await expandOther.count()) await expandOther.click();
  const before = await stats();
  page.once('dialog', dialog => dialog.dismiss()); await thread.getByRole('button', { name: 'Переоткрыть в GitLab…', exact: true }).click();
  assert.deepEqual(await stats(), before, 'Cancel sent PUT');
  await context.route('**/subscriptions/*/resolutions', async route => { if (delay) { const response = await route.fetch(); await held; return route.fulfill({ response }); } return route.continue(); });
  delay = true; page.once('dialog', dialog => dialog.accept()); await thread.getByRole('button', { name: 'Переоткрыть в GitLab…', exact: true }).click();
  await region.getByRole('status', { name: 'Действие с обсуждением GitLab', exact: true }).waitFor();
  assert(await widget.getByRole('button', { name: 'Настроить подключение', exact: true }).isEnabled(), 'Local resolution blocked independent settings');
  await other.getByRole('button', { name: 'Ответить', exact: true }).click(); await other.getByRole('textbox', { name: 'Текст ответа d-2', exact: true }).fill('Независимый черновик во время задержанного PUT');
  release(); await settled(); delay = false;
  await region.getByText('GitLab подтвердил действие', { exact: true }).waitFor();
  assert.equal((await stats()).resolutionWrites, before.resolutionWrites + 1);
  assert.equal(await other.getByRole('textbox', { name: 'Текст ответа d-2', exact: true }).inputValue(), 'Независимый черновик во время задержанного PUT');
  await thread.getByRole('button', { name: 'Закрыть у нас', exact: true }).click();
  await thread.getByRole('button', { name: 'Вернуть в открытые', exact: true }).waitFor();
  assert.equal((await stats()).resolutionWrites, before.resolutionWrites + 1, 'Local close wrote to GitLab');
  const marksBeforeRemote = await widget.evaluate(node => JSON.stringify(node.subscriptions[0].marks));
  page.once('dialog', dialog => dialog.accept()); await thread.getByRole('button', { name: 'Закрыть в GitLab…', exact: true }).click();
  await settled(); await thread.getByRole('button', { name: 'Развернуть решённое обсуждение d-1', exact: true }).waitFor();
  assert.equal((await stats()).resolutionWrites, before.resolutionWrites + 2);
  assert.equal(await widget.evaluate(node => JSON.stringify(node.subscriptions[0].marks)), marksBeforeRemote, 'Remote resolve changed local marks');
  assert.equal(await thread.locator('.thread-notes, .analysis-thread, .thread-actions').count(), 0, 'Resolved thread did not collapse to a minimal row');
  assert.equal(await other.getAttribute('data-collapsed'), 'false', 'Remote-resolved thread hid an independent draft');
  await capture('actions-wide');
  // Missing opt-in must remain an actionable wait, including after reload.
  const connectionPath = `${base}/api/plugins/gitlab-comments/projects/${projectId}/connection`;
  const connection = await (await page.request.get(connectionPath)).json();
  const configured = await page.request.put(connectionPath, { data: { serverUrl: connection.serverUrl, token: null, expectedRevision: connection.revision, allowResolveDiscussions: false, allowWrites: true } });
  assert(configured.ok()); await widget.evaluate(async node => { await node.loadConnection(); await node.load(); });
  await thread.getByRole('button', { name: 'Развернуть решённое обсуждение d-1', exact: true }).click();
  const writesBeforeWait = (await stats()).resolutionWrites;
  page.once('dialog', dialog => dialog.accept()); await thread.getByRole('button', { name: 'Переоткрыть в GitLab…', exact: true }).click();
  await region.getByText('Ожидается решение в AInbox', { exact: true }).waitFor();
  assert.equal((await stats()).resolutionWrites, writesBeforeWait);
  await page.reload(); await settled();
  await region.getByText('Ожидается решение в AInbox', { exact: true }).waitFor();
  assert.equal(await thread.getAttribute('data-collapsed'), 'false', 'A waiting remote action was hidden after reload');
  assert.equal(await other.getByRole('textbox', { name: 'Текст ответа d-2', exact: true }).inputValue(), 'Независимый черновик во время задержанного PUT');
  await capture('actions-waiting-wide');
  await region.getByRole('button', { name: 'Отложить', exact: true }).click(); await region.getByText('Отложено', { exact: true }).waitFor();
  page.once('dialog', dialog => dialog.accept()); await region.getByRole('button', { name: 'Отменить дальнейшее действие…', exact: true }).click();
  await settled(); await thread.getByRole('button', { name: 'Развернуть решённое обсуждение d-1', exact: true }).waitFor();
  assert.equal((await stats()).resolutionWrites, writesBeforeWait, 'Wait/defer/cancel sent a PUT');
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } }); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 920 } });
  await page.waitForFunction(() => innerWidth < 650); await capture('actions-narrow');
  assert.deepEqual(errors, []); await writeFile(join(output, 'actions-browser-result.json'), JSON.stringify({ passed: true, checks, errors, cancelNoPut: true, directRemoteResolveReopen: true,
    remoteDoesNotChangeLocal: true, resolvedMinimum: true, waitingAndDraftStayOpen: true, permissionWaitReloadDeferCancel: true, delayedIndependentDraft: true, reloadDraft: true }, null, 2));
  console.log('PASS visible Chrome direct GitLab resolve/reopen, separate local marks, resolved minimum, independent draft, permission wait/reload/defer/cancel and wide/narrow. ' + output);
} catch (error) {
  await page.screenshot({ path: join(output, 'actions-browser-failure.png') }); await writeFile(join(output, 'actions-browser-failure.json'), JSON.stringify({ error: error.message, errors }, null, 2)); throw error;
} finally { release(); await browser.close(); }
