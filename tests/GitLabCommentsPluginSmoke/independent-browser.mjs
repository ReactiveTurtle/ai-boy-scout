import assert from 'node:assert/strict';
import { saveAiProfile } from '../Fixtures/ai-profile-browser.mjs';
import { writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [base, projectId, folder] = process.argv.slice(2), output = resolve(folder);
assert(output.includes(join('artifacts', 'gitlab-comments')));
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(60000);
const errors = [], requests = [], checks = [], responses = []; page.on('pageerror', error => errors.push(error.message));
page.on('response', response => { if (response.url().includes('/api/')) { responses.push({ url: new URL(response.url()).pathname, status: response.status() }); if (responses.length > 40) responses.shift(); } });
await context.route('**/*', route => new URL(route.request().url()).origin === new URL(base).origin ? route.continue() : route.abort());
page.on('request', request => { if (request.method() === 'POST' && /\/subscriptions\/[^/]+\/reviews$/.test(new URL(request.url()).pathname)) requests.push(request.postDataJSON()); });
const widget = page.locator('tg-gitlab-comments'), thread = id => widget.getByRole('article', { name: `Обсуждение d-${id}`, exact: true });
const settled = () => page.waitForFunction(() => { const node = document.querySelector('tg-gitlab-comments'); return node?.worktree && !node.loading && !node.busy; }, null, { polling: 250 });
const stats = async () => (await page.request.get(base + '/fixture/independent-stats')).json();
async function answered(id) {
  await page.waitForFunction(id => { const node = document.querySelector('tg-gitlab-comments'); return node?.subscriptions?.[0]?.reviews.filter(j => j.discussionId === `d-${id}`).at(-1)?.status === 'Answered'; }, id, { polling: 250 });
}
async function capture(name) {
  await thread(1).scrollIntoViewIfNeeded();
  const geometry = await widget.evaluate(node => {
    const elements = [...node.shadowRoot.querySelectorAll('*')].filter(el => el.getClientRects().length);
    return { overflow: document.documentElement.scrollWidth > innerWidth + 1,
      clipped: elements.filter(el => el.matches('button,label,summary') && el.scrollWidth > el.clientWidth + 3).map(el => el.textContent.trim()),
      controls: elements.filter(el => el.matches('button,input,textarea,select')).map(el => ({ tag: el.tagName, size: parseFloat(getComputedStyle(el).fontSize) })) };
  });
  assert.equal(geometry.overflow, false); assert.deepEqual(geometry.clipped, []); assert(geometry.controls.every(({ tag, size }) => size >= (tag === 'BUTTON' ? 14 : 16)));
  checks.push({ name, ...geometry }); await page.screenshot({ path: join(output, name + '.png') }); await thread(1).screenshot({ path: join(output, name + '-detail.png') });
}
let release; const responseGate = new Promise(resolve => release = resolve); let delayed = false;
let releaseFollow; const followGate = new Promise(resolve => releaseFollow = resolve); let delayFollow = false, followDelayed = false;
try {
  await page.goto(base); await settled();
  await thread(1).locator('.gitlab-thread-state').getByText('GitLab: открыто', { exact: true }).waitFor();
  await thread(2).locator('.gitlab-thread-state').getByText('GitLab: закрыто', { exact: true }).waitFor();
  await thread(3).locator('.gitlab-thread-state').getByText('GitLab: обычный комментарий', { exact: true }).waitFor();
  assert.equal(await thread(2).getAttribute('data-collapsed'), 'true');
  assert.equal(await thread(2).locator('.thread-notes, .analysis-thread').count(), 0, 'Resolved discussion was not collapsed to a minimal row');
  await thread(2).getByRole('button', { name: 'Развернуть решённое обсуждение d-2', exact: true }).click();
  await thread(1).getByRole('button', { name: 'Закрыть в GitLab…', exact: true }).waitFor();
  const originalCode = thread(1).getByRole('region', { name: 'Исходный код комментария 1', exact: true });
  await originalCode.locator('[data-original-line="12"][data-highlight="true"] code').getByText('return value;', { exact: true }).waitFor();
  assert.equal(await originalCode.getAttribute('data-code-revision'), '2'.repeat(40));
  assert.equal(await originalCode.locator('img, script').count(), 0, 'Code HTML was interpreted instead of escaped');
  assert.equal(await page.evaluate(() => globalThis.codeInjected), undefined);
  await thread(2).getByRole('button', { name: 'Переоткрыть в GitLab…', exact: true }).waitFor();
  assert.equal(await thread(3).getByRole('button', { name: 'Закрыть в GitLab…', exact: true }).count(), 0, 'Standalone note offered unsupported resolve');
  await thread(3).getByLabel('Актуальность замечания: Не оценено', { exact: true }).waitFor();
  if (!(await widget.evaluate(node => !!node.model))) {
    await thread(1).getByRole('button', { name: 'Разобрать с ИИ', exact: true }).click();
    await thread(1).getByRole('combobox', { name: 'Модель разбора', exact: true }).selectOption('fixture/reviewer');
    await thread(1).getByRole('combobox', { name: 'Режим разбора', exact: true }).selectOption('exact'); await saveAiProfile(thread(1));
  }
  await page.waitForFunction(() => !!document.querySelector('tg-gitlab-comments').model);
  const before = await stats(); await page.request.post(base + '/fixture/ai-mode/Hold');
  await context.route('**/subscriptions/*/reviews', async route => {
    if (delayFollow && route.request().postDataJSON()?.parentReviewId && !followDelayed) {
      followDelayed = true; const response = await route.fetch(); await followGate; try { await route.fulfill({ response }); } catch {} return;
    }
    if (!delayed) { delayed = true; const response = await route.fetch(); await responseGate; try { await route.fulfill({ response }); } catch {} return; }
    return route.continue();
  });
  await thread(1).getByRole('button', { name: 'Разобрать с ИИ', exact: true }).click();
  await thread(1).getByRole('status', { name: 'Сохранение запроса разбора', exact: true }).waitFor();
  assert(await thread(2).getByRole('button', { name: 'Разобрать с ИИ', exact: true }).isEnabled(), 'Another discussion was blocked by the first submission');
  await thread(2).getByRole('button', { name: 'Разобрать с ИИ', exact: true }).click();
  assert.equal(await widget.evaluate(node => node.busy), false, 'AI enqueue set a workspace-wide lock');
  await thread(3).getByRole('button', { name: 'Ответить', exact: true }).click();
  const draft = thread(3).getByRole('textbox', { name: 'Текст ответа d-3', exact: true }); await draft.fill('Черновик третьего обсуждения — независим от двух разборов');
  await page.waitForFunction(async ({ base, before }) => { const value = await (await fetch(base + '/fixture/independent-stats')).json(); return value.creates >= before.creates + 2 && value.prompts >= before.prompts + 2; }, { base, before }, { polling: 300 });
  assert.equal(new Set(requests.slice(0, 2).map(r => r.requestId)).size, 2); release();
  await page.request.post(base + '/fixture/complete'); await answered(1); await answered(2);
  await thread(1).getByLabel('Актуальность замечания: Актуально', { exact: true }).waitFor();
  assert.equal(await draft.inputValue(), 'Черновик третьего обсуждения — независим от двух разборов');
  for (const [mode, label] of [['Partial', 'Частично'], ['Verify', 'Неясно']]) {
    await page.request.post(base + '/fixture/ai-mode/' + mode);
    await thread(2).getByRole('button', { name: 'Разобрать с ИИ', exact: true }).click();
    await thread(2).getByLabel(`Актуальность замечания: ${label}`, { exact: true }).waitFor();
  }
  assert.equal(await widget.locator('.local-mark select').count(), 0, 'Status selector remained');
  assert.equal(await thread(1).getByRole('region', { name: 'Актуальность кода d-1', exact: true }).count(), 0, 'Routine background code check remained in the normal card');
  // Clarifications, not just first-time analyses, are independent per thread.
  const followBefore = await stats(); delayFollow = true; await page.request.post(base + '/fixture/ai-mode/Hold');
  for (const id of [1, 2]) {
    await thread(id).getByRole('button', { name: 'Ответить ИИ', exact: true }).click();
    await thread(id).getByRole('textbox', { name: `Уточнение анализа d-${id}`, exact: true }).fill(`Уточнение ${id}: проверь именно смысл замечания, не изменение строки.`);
  }
  await thread(1).getByRole('button', { name: 'Отправить уточнение ИИ', exact: true }).click();
  await thread(1).getByRole('status', { name: 'Сохранение запроса разбора', exact: true }).waitFor();
  assert(await thread(2).getByRole('button', { name: 'Отправить уточнение ИИ', exact: true }).isEnabled(), 'A clarification blocked another comment');
  await thread(2).getByRole('textbox', { name: 'Уточнение анализа d-2', exact: true }).fill('Уточнение 2: независимый ввод пока отправляется первое уточнение.');
  await thread(2).getByRole('button', { name: 'Отправить уточнение ИИ', exact: true }).click();
  assert.equal(await widget.evaluate(node => node.busy), false, 'Clarification set a global busy lock');
  await draft.fill('Черновик третьего обсуждения — независим от двух разборов');
  await page.waitForFunction(async ({ base, before }) => { const value = await (await fetch(base + '/fixture/independent-stats')).json(); return value.creates >= before.creates + 2 && value.prompts >= before.prompts + 2; }, { base, before: followBefore });
  const follows = requests.filter(r => r.parentReviewId);
  assert.equal(follows.length, 2); assert.equal(new Set(follows.map(r => r.requestId)).size, 2); assert.notEqual(follows[0].parentReviewId, follows[1].parentReviewId);
  releaseFollow(); await page.request.post(base + '/fixture/complete'); await answered(1); await answered(2);
  const followAfter = await stats();
  const subscription = await widget.evaluate(node => node.subscriptions[0].id);
  const replay = await page.request.post(`${base}/api/plugins/gitlab-comments/projects/${projectId}/subscriptions/${subscription}/reviews`, { data: follows[0] });
  assert(replay.ok()); assert.equal((await stats()).creates, followAfter.creates); assert.equal((await stats()).prompts, followAfter.prompts);
  assert.equal(await draft.inputValue(), 'Черновик третьего обсуждения — независим от двух разборов');
  await thread(1).getByRole('button', { name: 'Вернуть в открытые', exact: true }).click();
  await page.waitForFunction(() => document.querySelector('tg-gitlab-comments').shadowRoot.querySelector('article[aria-label="Обсуждение d-1"]').dataset.localState === 'New');
  await page.request.post(base + '/fixture/ai-mode/Resolve'); await thread(1).getByRole('button', { name: 'Разобрать с ИИ', exact: true }).click();
   await thread(1).locator('.analysis-thread > .analysis-turn .analysis-meta strong').filter({ hasText: 'ИИ · можно закрыть у нас' }).waitFor();
   // Latest human decision: the full reply is visible immediately, without a reason paraphrase.
   await thread(1).locator('.analysis-thread > .analysis-turn .review-reply').waitFor({ state: 'visible' });
   assert.equal(await thread(1).locator('.analysis-summary, details.analysis-full').count(), 0, 'A short summary or full-answer disclosure remained');
  await thread(1).getByLabel('Актуальность замечания: Неактуально', { exact: true }).waitFor();
  assert.equal(await thread(1).getByRole('button', { name: 'Исправить с ИИ', exact: true }).count(), 0, 'Resolve recommendation offered a code mutation');
  await thread(1).getByRole('button', { name: 'Закрыть у нас', exact: true }).click();
  await page.waitForFunction(() => document.querySelector('tg-gitlab-comments').shadowRoot.querySelector('article[aria-label="Обсуждение d-1"]').dataset.localState === 'Done');
  await thread(1).getByRole('button', { name: 'Вернуть в открытые', exact: true }).waitFor();
  assert.equal((await stats()).resolutionWrites, 0); assert.equal((await stats()).replyWrites, 0);
   await thread(1).locator('.analysis-thread > .analysis-turn .review-reply').waitFor({ state: 'visible' });
  await capture('independent-compact-wide');
  await thread(1).locator('details.thread-details > summary').click();
  assert.equal(await thread(1).locator('.code-context').count(), 0, 'Old technical panel remained behind Details');
  const evidence = thread(1).locator('details.code-evidence');
  await evidence.locator(':scope > summary').click(); await thread(1).getByRole('button', { name: 'Обновить исходные данные', exact: true }).waitFor();
  await evidence.locator(':scope > summary').click();
  await thread(1).locator('details.thread-details > summary').click();
  await page.reload(); await settled(); await thread(1).getByRole('button', { name: 'Вернуть в открытые', exact: true }).waitFor();
  assert.equal(await thread(2).getAttribute('data-collapsed'), 'true', 'Resolved discussion was not collapsed after reload');
  assert.equal(await draft.inputValue(), 'Черновик третьего обсуждения — независим от двух разборов');
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } }); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 920 } });
  await page.waitForFunction(() => innerWidth < 650); await capture('independent-compact-narrow');
  await page.request.post(base + '/fixture/local-edit');
  await thread(1).getByLabel('Актуальность замечания: Перепроверить', { exact: true }).waitFor();
  assert.equal(await originalCode.locator('[data-original-line="12"] code').innerText(), 'return value;', 'Current working code replaced the original comment line');
  await capture('independent-relevance-stale-narrow');
  assert.deepEqual(errors, []); await writeFile(join(output, 'independent-browser-result.json'), JSON.stringify({ passed: true, errors, checks, requestIds: requests.map(r => r.requestId),
    independentAiClicks: true, parallelClarifications: true, clarificationReplay: true, relevanceAutoApplied: true, relevanceStale: true,
    immediateFeedback: true, thirdDraftPreserved: true, localOnlyClose: true, noStatusSelect: true, noCodeStatusPanel: true, detailsAvailable: true, reload: true }, null, 2));
  console.log('PASS visible Chrome: parallel analyses AND clarifications, independent draft, typed relevance/stale, GitLab states, local close/reload, no technical status panel, wide/narrow. ' + output);
} catch (error) { await page.screenshot({ path: join(output, 'independent-browser-failure.png') }); await writeFile(join(output, 'independent-browser-failure.json'), JSON.stringify({ error: error.message, errors, requests, responses,
  state: await widget.evaluate(node => ({ loading: node.loading, busy: node.busy, refreshing: node.refreshing, stale: node.stale, error: node.error, hasWorktree: !!node.worktree, subscriptions: node.subscriptions?.length,
    scope: node.scopeAddress, address: node.address, ticket: node.ticket, analysisLoading: node.analysis.loading, connectionLoading: node.connectionLoading,
    visibility: document.visibilityState, focused: document.hasFocus(), reviews: node.subscriptions?.[0]?.reviews.map(job => ({ id: job.id, discussionId: job.discussionId, status: job.status, phase: job.phase })) })).catch(() => null) }, null, 2)); throw error; }
finally { release(); releaseFollow(); await browser.close(); }
