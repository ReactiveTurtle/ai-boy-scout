import assert from 'node:assert/strict';
import { saveAiProfile } from '../Fixtures/ai-profile-browser.mjs';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [base, projectId, folder] = process.argv.slice(2), output = resolve(folder);
assert(output.includes(join('artifacts', 'gitlab-comments')), 'Review mutations are isolated-fixture only'); await mkdir(output, { recursive: true });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(45000);
const errors = [], requests = []; page.on('pageerror', error => errors.push(error.message));
page.on('request', request => { const url = new URL(request.url()); if (url.pathname.startsWith('/api/')) requests.push({ method: request.method(), path: url.pathname, body: request.method() === 'POST' && url.pathname.endsWith('/reviews') ? request.postDataJSON() : undefined }); });
await context.route('**/*', route => new URL(route.request().url()).origin === new URL(base).origin ? route.continue() : route.abort());
const widget = page.locator('tg-gitlab-comments'), panel = widget.getByRole('region', { name: 'GitLab review', exact: true });
const settled = () => page.waitForFunction(() => { const node = document.querySelector('tg-gitlab-comments'); return node?.subscriptions && !node.loading && !node.busy && !node.modelLoading; });
const stats = async () => (await page.request.get(base + '/fixture/review-stats')).json();
async function open() { await widget.evaluate(node => node.context = { ...node.context, active: true }); await panel.waitFor(); await settled(); }
async function geometry(name) {
  const result = await panel.evaluate(node => {
    const nodes = [...node.querySelectorAll('*')].filter(node => node.getClientRects().length);
    return { overflow: document.documentElement.scrollWidth > innerWidth + 1,
      inputs: nodes.filter(node => node.matches('input,select,textarea')).map(node => getComputedStyle(node).fontSize),
      buttons: nodes.filter(node => node.matches('button')).map(node => getComputedStyle(node).fontSize),
      clipped: nodes.filter(node => node.matches('button,select,label') && node.scrollWidth > node.clientWidth + 3).map(node => node.getAttribute('aria-label') ?? node.textContent.trim()) };
  });
  assert.equal(result.overflow, false, name); assert(result.inputs.every(size => parseFloat(size) >= 16), name); assert(result.buttons.every(size => parseFloat(size) >= 14), name); assert.deepEqual(result.clipped, [], name);
  await page.screenshot({ path: join(output, name + '.png') }); return { name, ...result };
}
try {
  await page.goto(base); await open();
  const catalog = await (await page.request.get(base + '/api/plugins')).json();
  assert(catalog.plugins[0].contributions.every(ui => ui.slot !== 'page'), 'No main-menu contribution');
  assert(catalog.plugins[0].contributions.some(ui => ui.slot === 'worktree.tab'), 'Review entry belongs to a plugin-owned worktree tab');
  const before = await stats();
  const area = widget.getByRole('article', { name: 'Обсуждение d-15', exact: true });
  assert.equal(await area.getByRole('button', { name: 'Разобрать с ИИ', exact: true }).count(), 1);
  await area.getByRole('button', { name: 'Разобрать с ИИ', exact: true }).press('Enter');
  const model = area.getByRole('combobox', { name: 'Модель разбора', exact: true });
  await model.waitFor(); assert(await model.evaluate(node => node === node.getRootNode().activeElement), 'Model picker did not receive focus');
  assert.deepEqual(await stats(), before, 'Opening model picker launched AI');
  await model.selectOption('fixture/reviewer');
  await area.getByRole('combobox', { name: 'Режим разбора', exact: true }).selectOption('exact');
  await saveAiProfile(area);
  await area.getByRole('combobox', { name: 'Отметка d-15', exact: true }).selectOption('Selected'); await settled();
  assert.deepEqual(await stats(), before, 'Model selection/local mark must not create native work');
  await page.request.post(base + '/fixture/hold-review');
  await area.screenshot({ path: join(output, 'review-model-selection.png') });
  await area.getByRole('button', { name: 'Разобрать с ИИ', exact: true }).click(); await settled();
  await area.getByRole('status', { name: 'Выполняется ревью', exact: true }).waitFor();
  assert.equal(await area.getByRole('button', { name: 'Разобрать с ИИ', exact: true }).isDisabled(), true);
  await area.screenshot({ path: join(output, 'review-running-thread.png') });
  await page.waitForFunction(async ({ base, count }) => (await (await fetch(base + '/fixture/review-stats')).json()).prompts > count, { base, count: before.prompts });
  await widget.evaluate(node => node.context = { ...node.context, active: false });
  const whileClosed = await stats();
  const completion = await page.request.post(base + '/fixture/complete-review'); assert(completion.ok(), 'Fixture completion endpoint failed'); await open();
  await area.locator('.review-reply').waitFor();
  assert.equal(await area.getByRole('combobox', { name: 'Отметка d-15', exact: true }).inputValue(), 'NeedsFix', 'AI should apply only the proposed local status, never Done');
  assert.deepEqual(await stats(), { creates: before.creates + 1, prompts: before.prompts + 1 });
  assert(whileClosed.creates <= before.creates + 1 && whileClosed.prompts <= before.prompts + 1);
  await page.reload(); await open(); await area.locator('.review-reply').waitFor();
  assert.equal(await widget.getByRole('combobox', { name: 'Модель разбора', exact: true }).inputValue(), 'fixture/reviewer');
  assert.equal(await widget.getByRole('combobox', { name: 'Режим разбора', exact: true }).inputValue(), 'exact');
  const beforeLost = await stats(); let dropped = false;
  await context.route('**/subscriptions/*/reviews', async route => {
    if (route.request().method() === 'POST' && !dropped) { dropped = true; await route.fetch(); return route.abort('failed'); }
    return route.continue();
  });
  const second = widget.getByRole('article', { name: 'Обсуждение d-16', exact: true });
  await second.getByRole('button', { name: 'Разобрать с ИИ', exact: true }).click();
  await page.waitForFunction(() => !document.querySelector('tg-gitlab-comments')?.busy);
  if (await widget.evaluate(node => !!node.reviewPending)) await widget.getByRole('button', { name: 'Проверить исходный запуск', exact: true }).click();
  await second.locator('.review-reply').waitFor();
  assert.deepEqual(await stats(), { creates: beforeLost.creates + 1, prompts: beforeLost.prompts + 1 }, 'Lost HTTP response/replay created another native chat/input');
  const posts = requests.filter(request => request.body?.discussionId === 'd-16');
  assert(posts.length >= 1 && posts.every(request => JSON.stringify(request.body) === JSON.stringify(posts[0].body)), 'Pending replay changed original RequestId/arguments');
  await area.scrollIntoViewIfNeeded(); await area.screenshot({ path: join(output, 'review-result-thread-wide.png') });
  const checks = [await geometry('review-wide')];
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 920 } });
  await page.waitForFunction(() => innerWidth < 650); checks.push(await geometry('review-narrow'));
  await area.screenshot({ path: join(output, 'review-result-thread-narrow.png') });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  await page.waitForFunction(() => innerWidth > 1000);
  assert.deepEqual(errors, []);
  await writeFile(join(output, 'review-browser-result.json'), JSON.stringify({ passed: true, checks, errors, requests,
    explicitlyLaunchedOnly: true, backgroundResultAfterClose: true, marksPreserved: true, unknownHttpRegistrationReconciled: true, modelPreferencePreserved: true }, null, 2));
  console.log('PASS visible Chrome explicit GitLab review: scoped plugin dialog, selected model, separate sessions/results, close/reload, original intent replay, wide/narrow. ' + output);
} catch (error) {
  await writeFile(join(output, 'review-browser-failure.json'), JSON.stringify({ error: error.message, errors, requests,
    wire: await (await page.request.get(base + '/fixture/review-debug')).json().catch(() => null),
    state: await widget.evaluate(node => ({ error: node.error, modelError: node.modelError, pending: node.reviewPending, subscriptions: node.subscriptions })).catch(() => null) }, null, 2));
  await page.screenshot({ path: join(output, 'review-browser-failure.png') }); throw error;
} finally { await browser.close(); }
