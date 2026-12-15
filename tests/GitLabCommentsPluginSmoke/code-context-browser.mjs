import assert from 'node:assert/strict';
import { writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [base, projectId, folder] = process.argv.slice(2), output = resolve(folder);
assert(output.includes(join('artifacts', 'gitlab-comments')), 'Fixture only');
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(45000);
const errors = [], checks = []; page.on('pageerror', error => errors.push(error.message));
await context.route('**/*', route => new URL(route.request().url()).origin === new URL(base).origin ? route.continue() : route.abort());
const widget = page.locator('tg-gitlab-comments'), thread = widget.getByRole('article', { name: 'Обсуждение d-1', exact: true });
const region = thread.getByRole('region', { name: 'Актуальность кода d-1', exact: true });
const settled = () => page.waitForFunction(() => { const node = document.querySelector('tg-gitlab-comments'); return node?.worktree && !node.busy && !node.loading && !node.refreshing && !node.connectionLoading && !node.analysis.loading && !node.codeContexts.pendingKeys.size; });
const mode = async name => assert((await page.request.post(base + '/fixture/code-mode/' + name)).ok());
async function refresh() {
  await widget.getByRole('button', { name: 'Перечитать состояние', exact: true }).click(); await settled();
}
async function capture(name) {
  await region.scrollIntoViewIfNeeded();
  const geometry = await widget.evaluate(node => {
    const elements = [...node.shadowRoot.querySelectorAll('*')].filter(el => el.getClientRects().length);
    return { overflow: document.documentElement.scrollWidth > innerWidth + 1,
      inputs: elements.filter(el => el.matches('input,textarea,select')).map(el => parseFloat(getComputedStyle(el).fontSize)),
      buttons: elements.filter(el => el.matches('button')).map(el => parseFloat(getComputedStyle(el).fontSize)),
      clipped: elements.filter(el => el.matches('button,label,summary') && el.scrollWidth > el.clientWidth + 3).map(el => el.textContent.trim()) };
  });
  assert(!geometry.overflow); assert(geometry.inputs.every(size => size >= 16)); assert(geometry.buttons.every(size => size >= 14)); assert.deepEqual(geometry.clipped, []);
  checks.push({ name, ...geometry }); await page.screenshot({ path: join(output, name + '.png') }); await region.screenshot({ path: join(output, name + '-detail.png') });
}
let release, releaseConnection; const delayed = new Promise(resolve => release = resolve); let held = false;
try {
  let connectionArrived;
  const connectionHeld = new Promise(resolve => releaseConnection = resolve), connectionStarted = new Promise(resolve => connectionArrived = resolve);
  await context.route('**/api/plugins/gitlab-comments/projects/*/connection', async route => {
    connectionArrived(); await connectionHeld;
    await route.fulfill({ status: 503, contentType: 'application/json', body: JSON.stringify({ error: 'Controlled connection read failure' }) });
  }, { times: 1 });
  await page.goto(base); await connectionStarted;
  await page.waitForFunction(() => { const node = document.querySelector('tg-gitlab-comments'); return node?.subscriptions?.length && !node.loading && !node.refreshing; });
  await widget.evaluate(host => clearInterval(host.timer));
  await widget.getByRole('status', { name: 'Чтение подключения GitLab', exact: true }).waitFor();
  assert(await thread.getByRole('button', { name: 'Ответить', exact: true }).isEnabled(), 'Ready discussions must not wait for connection');
  await thread.getByRole('button', { name: 'Ответить', exact: true }).click();
  const replyDraft = 'Черновик остаётся при ошибке подключения';
  await thread.getByRole('textbox', { name: 'Текст ответа d-1', exact: true }).fill(replyDraft);
  assert(await thread.getByRole('button', { name: 'Отправить ответ', exact: true }).isDisabled());
  await widget.evaluate(host => { const item = host.subscriptions[0]; return host.sendReply(item, item.snapshot.discussions.find(d => d.id === 'd-1')); });
  assert.equal(await widget.evaluate(host => host.replyPending), null, 'Unconfirmed connection must not create a write intent');
  await widget.locator('.workspace').evaluate(node => node.scrollIntoView({ block: 'start' }));
  await page.screenshot({ path: join(output, 'connection-pending-ready-discussions.png') });
  releaseConnection(); await settled();
  await widget.getByRole('alert').filter({ hasText: 'Controlled connection read failure' }).waitFor();
  assert.equal(await thread.getByRole('textbox', { name: 'Текст ответа d-1', exact: true }).inputValue(), replyDraft);
  const projectionReads = [];
  const recordProjection = request => { if (request.url().includes('/worktree?')) projectionReads.push(request.url()); };
  page.on('request', recordProjection);
  await widget.getByRole('button', { name: 'Повторить загрузку подключения', exact: true }).click(); await settled();
  page.off('request', recordProjection); assert.deepEqual(projectionReads, [], 'Connection retry must not reload ready discussions');
  assert.equal(await widget.evaluate(host => host.replyDrafts[host.replyKey(host.subscriptions[0], { id: 'd-1' })]), replyDraft);
  assert.equal(await widget.evaluate(host => host.connectionError), '');
  await widget.locator('.workspace').evaluate(node => node.scrollIntoView({ block: 'start' }));
  await page.screenshot({ path: join(output, 'connection-recovered-ready-discussions.png') });
  // A response from an earlier read must not overwrite a later confirmed read.
  let lateArrived, releaseLate;
  const lateStarted = new Promise(resolve => lateArrived = resolve), lateHeld = new Promise(resolve => releaseLate = resolve);
  await context.route('**/api/plugins/gitlab-comments/projects/*/connection', async route => {
    lateArrived(); await lateHeld;
    await route.fulfill({ status: 503, contentType: 'application/json', body: JSON.stringify({ error: 'Old read must be discarded' }) });
  }, { times: 1 });
  const lateRead = widget.evaluate(host => host.loadConnection()); await lateStarted;
  await widget.evaluate(host => host.loadConnection()); releaseLate(); await lateRead; await settled();
  assert.equal(await widget.evaluate(host => host.connectionError), '', 'Late error must not replace newer success');
  const before = await (await page.request.get(base + '/fixture/code-stats')).json();
  await thread.locator('.thread-details > summary').click();
  let releaseRead, readEntered;
  const heldRead = new Promise(resolve => releaseRead = resolve), arrivedRead = new Promise(resolve => readEntered = resolve);
  await context.route('**/api/plugins/gitlab-comments/projects/*/worktree?*', async route => { readEntered(); await heldRead; await route.continue(); }, { times: 1 });
  const reading = widget.evaluate(host => host.load()); await arrivedRead;
  await widget.getByRole('status', { name: 'Обновление обсуждений', exact: true }).waitFor();
  assert(await thread.getByRole('button', { name: 'Ответить', exact: true }).isEnabled(), 'Polling must not disable discussion controls');
  assert.equal(await thread.getByRole('button', { name: 'Ответить', exact: true }).getAttribute('aria-expanded'), 'true');
  releaseRead(); await reading; await settled();
  await region.getByText('Снимок устарел', { exact: false }).waitFor();
  await context.route('**/subscriptions/*/code-context', async route => {
    if (!held) { held = true; const response = await route.fetch(); await delayed; return route.fulfill({ response }); }
    return route.continue();
  });
  await region.getByRole('button', { name: 'Проверить код', exact: true }).press('Enter');
  await region.getByRole('status', { name: 'Проверка актуальности кода', exact: true }).waitFor();
  assert(await region.getByRole('button', { name: 'Проверить код', exact: true }).isDisabled(), 'Same addressed check cannot duplicate');
  const other = widget.getByRole('article', { name: 'Обсуждение d-2', exact: true });
  await other.locator('.thread-details > summary').click();
  assert(await other.getByRole('button', { name: 'Проверить код', exact: true }).isEnabled(), 'Unrelated code check remains available');
  assert(await other.getByRole('button', { name: 'Ответить', exact: true }).isEnabled(), 'Unrelated thread remains interactive');
  await other.getByRole('button', { name: 'Ответить', exact: true }).click();
  assert.equal(await widget.evaluate(host => host.busy), false, 'Programmatic check does not set global write busy');
  assert.equal(await region.getAttribute('aria-busy'), 'true'); await capture('code-context-loading-wide'); release(); await settled();
  await region.getByText('Рабочий файл: Файл сохранён', { exact: true }).waitFor(); await capture('code-context-preserved-wide');
  await mode('changed'); await refresh();
  await region.getByText('Снимок устарел', { exact: false }).waitFor();
  await region.getByRole('button', { name: 'Проверить код', exact: true }).click(); await settled();
  await region.getByText('MR: Файл сохранён', { exact: true }).waitFor(); await region.getByText('Рабочий файл: Контекст изменён', { exact: true }).waitFor();
  await region.getByText('Сравнить версии и ограничения', { exact: true }).click();
  await region.getByText('Рабочий файл · Контекст изменён', { exact: true }).click();
  await region.locator('pre').filter({ hasText: '+return local_value;' }).waitFor(); await capture('code-context-changed-wide');
  await page.reload(); await settled(); await thread.locator('.thread-details > summary').click(); await region.getByText('Рабочий файл: Контекст изменён', { exact: true }).waitFor();
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } }); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 920 } });
  await page.waitForFunction(() => innerWidth < 650); await capture('code-context-changed-narrow');
  await mode('deleted'); await region.getByRole('button', { name: 'Проверить код', exact: true }).click(); await settled();
  await region.getByText('Рабочий файл: Файл отсутствует', { exact: true }).waitFor(); await capture('code-context-deleted-narrow');
  await mode('original'); await region.getByRole('button', { name: 'Проверить код', exact: true }).click(); await settled();
  assert.deepEqual(await (await page.request.get(base + '/fixture/code-stats')).json(), before, 'Checking code launched native work');
  assert.deepEqual(errors, []); await writeFile(join(output, 'code-context-browser-result.json'), JSON.stringify({ passed: true, checks, errors, noAiLaunch: true, delayedLoading: true, backgroundReadInteractive: true, independentConnectionRead: true, connectionErrorRetryDraftPreserved: true, lateConnectionErrorDiscarded: true, scopedCheckOnly: true, stale: true, reload: true, localDiffVisible: true }, null, 2));
  console.log('PASS visible Chrome original/MR/local context, delayed check, local stale/diff/deletion/reload, wide/narrow. ' + output);
} catch (error) {
  await page.screenshot({ path: join(output, 'code-context-browser-failure.png') });
  await writeFile(join(output, 'code-context-browser-failure.json'), JSON.stringify({ error: error.message, errors,
    state: await widget.evaluate(host => ({ loading: host.loading, refreshing: host.refreshing, connectionLoading: host.connectionLoading,
      analysisLoading: host.analysis?.loading, pendingKeys: [...host.codeContexts.pendingKeys], error: host.error, connectionError: host.connectionError })).catch(() => null) }, null, 2)); throw error;
} finally { releaseConnection?.(); release(); await browser.close(); }
