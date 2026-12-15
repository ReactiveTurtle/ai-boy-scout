import assert from 'node:assert/strict';
import { saveAiProfile } from '../Fixtures/ai-profile-browser.mjs';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [base, projectId, first, second, fresh, folder] = process.argv.slice(2), output = resolve(folder);
assert(output.includes(join('artifacts', 'gitlab-comments')), 'Mutations are isolated fixture only'); await mkdir(output, { recursive: true });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(45000);
const errors = [], posts = [], checks = []; page.on('pageerror', error => errors.push(error.message));
page.on('request', request => { if (request.method() === 'POST') posts.push(new URL(request.url()).pathname); });
await context.route('**/*', route => new URL(route.request().url()).origin === new URL(base).origin ? route.continue() : route.abort());
const widget = page.locator('tg-gitlab-comments'), panel = widget.getByRole('region', { name: 'GitLab review', exact: true });
const settled = () => page.waitForFunction(() => { const node = document.querySelector('tg-gitlab-comments'); return node?.worktree && !node.loading && !node.busy && !node.modelLoading; });
async function open() { await settled(); await panel.waitFor(); }
async function switchTo(directory) { await widget.evaluate((node, directory) => { node.context = { ...node.context, directory }; }, directory); await page.waitForFunction(directory => document.querySelector('tg-gitlab-comments')?.worktree?.directory === directory, directory); await open(); }
async function geometry(name) {
  await page.evaluate(() => scrollTo(0, 0));
  const result = await panel.evaluate(node => {
    const nodes = [...node.querySelectorAll('*')].filter(node => node.getClientRects().length);
    return { overflow: document.documentElement.scrollWidth > innerWidth + 1 || node.scrollWidth > node.clientWidth + 2,
      inputs: nodes.filter(node => node.matches('input,select,textarea')).map(node => getComputedStyle(node).fontSize),
      buttons: nodes.filter(node => node.matches('button')).map(node => getComputedStyle(node).fontSize),
      clipped: nodes.filter(node => node.matches('button,label,select') && node.scrollWidth > node.clientWidth + 3).map(node => node.textContent.trim()) };
  });
  assert.equal(result.overflow, false); assert(result.inputs.every(size => parseFloat(size) >= 16)); assert(result.buttons.every(size => parseFloat(size) >= 14)); assert.deepEqual(result.clipped, []);
  checks.push({ name, ...result }); await page.screenshot({ path: join(output, name + '.png') });
}
let release; const delayed = new Promise(resolve => release = resolve);
try {
  await page.goto(base); await open();
  assert.equal(await widget.locator('section[aria-label="MR 11"]').count(), 1);
  assert.equal(await widget.locator('section[aria-label="MR 8"]').count(), 0, 'Other worktree MR is displayed as current');
  await widget.getByRole('combobox', { name: 'Модель разбора', exact: true }).selectOption('fixture/reviewer');
  await widget.getByRole('combobox', { name: 'Режим разбора', exact: true }).selectOption('exact');
  await saveAiProfile(widget);
  await widget.getByRole('button', { name: 'Изменить MR', exact: true }).click();
  const input = widget.getByRole('textbox', { name: 'URL merge request', exact: true });
  const current = await widget.evaluate(node => node.worktree.subscription.url), wrong = current.replace(/\/11$/, '/8');
  await input.fill(wrong); page.once('dialog', dialog => dialog.accept());
  await widget.getByRole('button', { name: 'Подключить MR', exact: true }).click(); await settled();
  await widget.getByRole('alert').filter({ hasText: 'Source-ветка MR не совпадает' }).waitFor();
  assert.equal(await input.inputValue(), wrong, 'Correctable error lost URL draft');
  await widget.getByRole('button', { name: 'Перечитать состояние', exact: true }).click(); await settled();
  await input.fill(current);
  await widget.getByRole('button', { name: 'Подключить MR', exact: true }).click(); await settled();
  assert.equal(await widget.locator('section[aria-label="MR 11"]').count(), 1);
  await widget.getByText('Прежние и непривязанные MR', { exact: false }).click();
  await switchTo(fresh);
  await widget.getByText('Указать ссылку вручную', { exact: true }).click();
  const connection = widget.getByRole('form', { name: 'Подключение MR', exact: true });
  await connection.waitFor(); assert.equal(await widget.locator('[data-review-settings]').count(), 0, 'AI settings must not precede the initial MR connection');
  await geometry('mr-connect-empty-wide');
  const initialCdp = await context.newCDPSession(page), { windowId: initialWindow } = await initialCdp.send('Browser.getWindowForTarget');
  await initialCdp.send('Browser.setWindowBounds', { windowId: initialWindow, bounds: { windowState: 'normal' } });
  await initialCdp.send('Browser.setWindowBounds', { windowId: initialWindow, bounds: { width: 560, height: 920 } });
  await page.waitForFunction(() => innerWidth < 650); await geometry('mr-connect-empty-narrow');
  await initialCdp.send('Browser.setWindowBounds', { windowId: initialWindow, bounds: { windowState: 'maximized' } }); await page.waitForFunction(() => innerWidth > 1000);
  await connection.getByRole('textbox', { name: 'URL merge request', exact: true }).fill(wrong);
  await connection.getByRole('button', { name: 'Подключить MR', exact: true }).click(); await settled();
  await connection.getByRole('alert').filter({ hasText: 'Source-ветка MR не совпадает' }).waitFor();
  assert.equal(await connection.getByRole('textbox', { name: 'URL merge request', exact: true }).inputValue(), wrong);
  await widget.getByRole('button', { name: 'Перечитать состояние', exact: true }).click(); await settled();
  await connection.getByRole('textbox', { name: 'URL merge request', exact: true }).fill(current.replace(/\/11$/, '/12'));
  await connection.getByRole('button', { name: 'Подключить MR', exact: true }).click(); await settled();
  await widget.locator('section[aria-label="MR 12"]').waitFor();
  assert.equal(await connection.count(), 0, 'Successful connection must reveal the MR, not leave the initial form');
  await geometry('mr-connected-wide');
  assert.equal(await widget.getByText('История, отметки и сессии сохранены.', { exact: false }).count(), 1);
  await widget.getByText('Прежние и непривязанные MR', { exact: false }).click();
  await switchTo(second);
  assert.equal(await widget.locator('section[aria-label="MR 8"]').count(), 1);
  assert.equal(await widget.getByRole('combobox', { name: 'Модель разбора', exact: true }).inputValue(), 'fixture/reviewer', 'A new worktree should inherit the project default');
  await widget.getByRole('combobox', { name: 'Режим разбора', exact: true }).selectOption('');
  await saveAiProfile(widget);
  await switchTo(first);
  assert.equal(await widget.getByRole('combobox', { name: 'Модель разбора', exact: true }).inputValue(), 'fixture/reviewer');
  assert.equal(await widget.getByRole('combobox', { name: 'Режим разбора', exact: true }).inputValue(), 'exact', 'An explicit worktree override must survive changes to another worktree override');
  // Old project-scoped pending intent survives an update. Merely opening another
  // worktree does not launch it; its actual receipt later closes the old record.
  const legacyView = await (await page.request.get(base + `/api/plugins/gitlab-comments/projects/${projectId}/worktree?${new URLSearchParams({ directory: second })}`)).json();
  const legacyJob = legacyView.subscription.reviews.at(-1), legacyKey = `todograph:gitlab-review-intent:v1:${projectId}`;
  await page.evaluate(({ key, subscriptionId, job }) => sessionStorage.setItem(key, JSON.stringify({ subscriptionId, request: {
    requestId: job.id, discussionId: job.discussionId, expectedVersion: job.version, expectedBinding: job.binding, model: job.model, variant: job.variant
  } })), { key: legacyKey, subscriptionId: legacyView.subscription.id, job: legacyJob });
  await page.reload(); await open();
  assert(await widget.evaluate(node => !!node.reviewPending), 'Legacy pending intent disappeared before its receipt was available');
  await switchTo(second);
  assert.equal(await widget.evaluate(node => node.reviewPending), null, 'Existing legacy receipt did not reconcile the pending intent');
  assert.equal(await page.evaluate(key => sessionStorage.getItem(key), legacyKey), null);
  await switchTo(first);
  let held = false;
  await context.route('**/worktree?**', async route => {
    if (!held && new URL(route.request().url()).searchParams.get('directory') === first) { held = true; await delayed; }
    return route.continue();
  });
  await widget.getByRole('button', { name: 'Перечитать состояние', exact: true }).click();
  await page.waitForFunction(() => document.querySelector('tg-gitlab-comments')?.loading);
  await switchTo(second); release(); await settled();
  assert.equal(await widget.locator('section[aria-label="MR 8"]').count(), 1, 'Late response retargeted another worktree');
  await geometry('worktree-mr-wide');
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } }); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 920 } });
  await page.waitForFunction(() => innerWidth < 650); await geometry('worktree-mr-narrow');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  await page.reload(); await open(); assert.equal(await widget.locator('section[aria-label="MR 11"]').count(), 1);
  assert(!posts.some(path => path.endsWith('/reviews')), 'Connecting/context switch launched review automatically');
  assert.deepEqual(errors, []);
  await writeFile(join(output, 'worktree-browser-result.json'), JSON.stringify({ passed: true, checks, errors, posts, sameMrOnReload: true, lateResponseIgnored: true, worktreeModelPreference: true, legacyPendingReconciled: true, wrongSourceRejectedViaUi: true }, null, 2));
  console.log('PASS visible Chrome own MR from current worktree, isolated context/preferences, wrong source, late response/reload, wide/narrow. ' + output);
} catch (error) {
  await writeFile(join(output, 'worktree-browser-failure.json'), JSON.stringify({ error: error.message, errors, posts, state: await widget.evaluate(node => ({ error: node.error, worktree: node.worktree, loading: node.loading })).catch(() => null) }, null, 2));
  await page.screenshot({ path: join(output, 'worktree-browser-failure.png') }); throw error;
} finally { release(); await browser.close(); }
