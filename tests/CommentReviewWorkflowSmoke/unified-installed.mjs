import assert from 'node:assert/strict';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { checkChatPresentation } from './chat-presentation.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const [projectArg, directoryArg, outputArg, playwrightArg] = process.argv.slice(2);
const target = projectArg && directoryArg ? { projectId: projectArg, directory: directoryArg } : JSON.parse(await readFile('artifacts/gitlab-comments/installed/target.json', 'utf8'));
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207', output = resolve(outputArg ?? 'artifacts/remarks-ui/unified-installed'); await mkdir(output, { recursive: true });
const { chromium } = await import(pathToFileURL(playwrightArg ?? process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(60000);
const errors = [], writes = [], checks = [], layouts = [], dialogues = []; let historyScreenshotSaved = false;
await context.addInitScript(() => {
  globalThis.reviewClipboard = [];
  Object.defineProperty(navigator, 'clipboard', { configurable: true, value: { async writeText(text) { globalThis.reviewClipboard.push(text); } } });
});
page.on('pageerror', error => errors.push(error.message));
await context.route('**/*', route => {
  const request = route.request(), url = new URL(request.url());
  if (!['127.0.0.1', 'localhost', '[::1]'].includes(url.hostname)) return route.abort();
  if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method()) && !url.pathname.endsWith('/line-sources')) { writes.push(url.pathname); return route.abort(); }
  return route.continue();
});
const localUrl = `${base}/api/projects/${target.projectId}/git/review/comments?${new URLSearchParams({ directory: target.directory })}`;
const sourceUrl = `${base}/api/plugins/gitlab-comments/projects/${target.projectId}/worktree?${new URLSearchParams({ directory: target.directory })}`;
const root = page.locator('.remarks:visible'), cards = root.locator('.remark'), source = page.locator('tg-gitlab-remarks-source');
const waitRows = count => page.waitForFunction(count => [...document.querySelectorAll('.remarks')].find(node => node.getClientRects().length)?.querySelectorAll('.remark').length === count, count);
async function cardLayout(name, narrow = false) {
  const result = await cards.evaluateAll(cards => cards.map(card => {
    const source = card.querySelector('.remark-source-column'), answer = card.querySelector('.remark-answer-column'), actions = card.querySelector('.remark-actionbar');
    if (!source || !answer || !actions) return { id: card.dataset.commentId, missing: true };
    const left = source.getBoundingClientRect(), right = answer.getBoundingClientRect(), footer = actions.getBoundingClientRect();
    return { id: card.dataset.commentId, source: card.dataset.sourceId, missing: false,
      columns: left.right <= right.left && Math.abs(left.top - right.top) < 2,
      stacked: right.top >= left.bottom && Math.abs(right.left - left.left) < 2,
      actionsBelow: footer.top >= Math.max(left.bottom, right.bottom) - 1,
      answerMounted: !!answer.querySelector('[remark-details]'), actionsMounted: !!actions.querySelector('[remark-footer]') };
  }));
  layouts.push({ name, result });
  assert(result.every(item => !item.missing && item.actionsBelow && item.answerMounted && item.actionsMounted), 'Every open card has separate answer and lower action areas');
  assert(result.every(item => narrow ? item.stacked : item.columns), narrow ? 'Narrow cards stack source, then answer, then actions' : 'Wide cards put source left and AI right, with actions below');
}
async function localMetadata(scale = 1) {
  const result = await root.locator('.remark[data-source-id="local"] .remark-footer').evaluateAll(footers => footers.map(footer => {
    const actions = footer.querySelector('.remark-actions'), origin = footer.querySelector('.comment-origin'), path = origin.querySelector('.remark-path');
    return { gap: origin.getBoundingClientRect().top - actions.getBoundingClientRect().bottom,
      pathMargin: getComputedStyle(path).margin, pathSize: parseFloat(getComputedStyle(path).fontSize), path: path.textContent.trim() };
  }));
  assert(result.every(item => item.gap >= 0 && item.gap <= 12 && item.pathMargin === '0px' && item.pathSize >= 14 * scale && item.path), 'Local metadata sits directly below actions without stacked margins or hidden paths');
  return result;
}
async function screenshot(name, scale = 1) {
  await localMetadata(scale);
  await checkChatPresentation(root, scale);
  await page.evaluate(async () => { await document.fonts.load('20px "Material Symbols Rounded"'); await document.fonts.ready; });
  const metrics = await root.evaluate(root => {
    const roots = [root]; for (let index = 0; index < roots.length; index++) for (const node of roots[index].querySelectorAll('*')) if (node.shadowRoot) roots.push(node.shadowRoot);
    const controls = roots.flatMap(node => [...node.querySelectorAll('button,select,textarea')]).filter(node => node.getClientRects().length);
    return { width: innerWidth, overflow: document.documentElement.scrollWidth > innerWidth + 1,
      clipped: controls.filter(node => node.scrollWidth > node.clientWidth + 3 || node.scrollHeight > node.clientHeight + 3).map(node => node.getAttribute('aria-label') ?? node.textContent),
      buttons: controls.filter(node => node.tagName === 'BUTTON').map(node => parseFloat(getComputedStyle(node).fontSize)) };
  });
  assert.equal(metrics.overflow, false, name); assert.deepEqual(metrics.clipped, [], name); assert(metrics.buttons.every(size => size >= 14 * scale));
  checks.push({ name, ...metrics }); await page.screenshot({ path: join(output, name + '.png') });
}
try {
  const preflight = await page.request.get(sourceUrl); assert(preflight.ok(), 'An enabled already-bound GitLab source is required for this read-only check');
  const beforeRemote = await preflight.json();
  assert(beforeRemote.isCurrent && beforeRemote.subscription, 'Use an already-bound worktree: this check must not auto-connect an MR or change settings');
  const beforeLocal = await (await page.request.get(localUrl)).json();
  const catalog = await (await page.request.get(base + '/api/plugins')).json();
  assert(catalog.plugins.find(item => item.id === 'gitlab-comments')?.contributions.some(item => item.slot === 'worktree.remarks'), 'Installed manifest must expose the new source slot');
  await page.goto(`${base}/projects/${target.projectId}/worktree?${new URLSearchParams({ directory: target.directory, tab: 'comments' })}`, { waitUntil: 'commit' });
  await page.getByRole('navigation', { name: 'Разделы рабочей копии', exact: true }).getByRole('button', { name: /^Замечания/ }).waitFor();
  await root.waitFor(); await source.waitFor();
  await page.waitForFunction(() => document.querySelector('tg-gitlab-remarks-source')?.readRemarks().loaded && document.querySelector('.remarks .review-info time'));
  assert.equal(await page.getByRole('navigation', { name: 'Разделы рабочей копии', exact: true }).getByRole('button', { name: 'GitLab review', exact: true }).count(), 0);
  const filter = root.getByRole('combobox', { name: 'Фильтр замечаний', exact: true }), toggle = root.getByRole('checkbox', { name: 'Показывать локальные', exact: true });
  await filter.selectOption('all');
  const projection = await source.evaluate(node => node.readRemarks()), sourceId = 'gitlab-comments:tg-gitlab-remarks-source';
  const unrequestedLoaders = await source.evaluate(node => node.readRemarks().items.filter(item => {
    if (item.code?.state !== 'loading') return false;
    for (const subscription of node.subscriptions) for (const discussion of subscription.snapshot?.discussions ?? []) {
      if (subscription.id + ':' + discussion.id !== item.key) continue;
      return !['Queued', 'Checking'].includes(subscription.codeRefresh?.[discussion.id]?.state) && !node.codeContexts.pendingKeys.has(item.key);
    }
    return true;
  }).map(item => item.key));
  assert.deepEqual(unrequestedLoaders, [], 'An unavailable quote must not pretend that a source read is running');
  const expected = [...beforeLocal.items.map(item => ({ id: item.id, source: 'local', createdAt: item.createdAt })), ...projection.items.map(item => ({ id: item.key, source: sourceId, createdAt: item.createdAt }))]
    .sort((left, right) => Date.parse(right.createdAt) - Date.parse(left.createdAt) || JSON.stringify([left.source, left.id]).localeCompare(JSON.stringify([right.source, right.id])));
  await waitRows(expected.length); assert.deepEqual(await cards.evaluateAll(nodes => nodes.map(node => node.dataset.commentId)), expected.map(item => item.id));
  assert.equal(await root.getByRole('button', { name: /Раскрыть замечание|Разбор и действия|Читать ответ ИИ/ }).count(), 0);
  await cardLayout('two-column-wide');
  assert.equal(await source.evaluate(node => typeof node.createRemarkCardPanel), 'function', 'The installed GitLab adapter supports source-owned split panels');
  const metadata = await localMetadata(); assert(metadata.length > 0);
  const localEditor = root.locator('.remark[data-source-id="local"] app-comment-discussion').getByRole('textbox', { name: 'Сообщение координатору', exact: true }).first();
  await localEditor.waitFor();
  assert.equal(await root.locator('.remark[data-source-id="local"] .remark-actionbar app-comment-discussion').count(), 0, 'The dialogue must not be detached into the full-width action footer');
  assert(await localEditor.evaluate(node => !!node.closest('.remark-answer-column')), 'The reply composer stays with the AI dialogue beside the original comment');
  assert.equal(await localEditor.getAttribute('placeholder'), 'Напишите ответ, уточнение или решение…');
  assert.equal(await localEditor.inputValue(), '', 'The placeholder is not a draft or submitted text');
  const presentation = await cards.evaluateAll(cards => cards.map(card => {
    const label = card.querySelector('.source-label'), code = card.querySelector('app-review-code'), comment = card.querySelector('.comment-text');
    const style = getComputedStyle(label);
    const luminance = color => color.match(/[\d.]+/g).slice(0, 3).map(Number).map(value => value / 255).map(value => value <= .04045 ? value / 12.92 : ((value + .055) / 1.055) ** 2.4).reduce((sum, value, index) => sum + value * [.2126, .7152, .0722][index], 0);
    const light = [luminance(style.color), luminance(style.backgroundColor)].sort((a, b) => b - a);
    return { source: card.dataset.sourceId, label: label.textContent.trim(), icon: label.querySelector('app-icon')?.textContent.trim(), contrast: (light[0] + .05) / (light[1] + .05),
      color: style.color, background: style.backgroundColor, fontSize: parseFloat(style.fontSize),
      codeBeforeComment: code ? !!(code.compareDocumentPosition(comment) & Node.DOCUMENT_POSITION_FOLLOWING) && code.getBoundingClientRect().bottom <= comment.getBoundingClientRect().top : null };
  }));
  const localLabels = presentation.filter(item => item.source === 'local'), externalLabels = presentation.filter(item => item.source === sourceId);
  assert(localLabels.every(item => item.icon === 'sticky_note_2' && item.label.includes('Локальное') && item.fontSize >= 14));
  assert(externalLabels.every(item => item.icon === 'merge_type' && item.label.includes('GitLab') && item.fontSize >= 14));
  assert(presentation.every(item => item.contrast >= 4.5), 'Both source labels keep readable text contrast');
  if (localLabels.length && externalLabels.length) {
    assert.notEqual(localLabels[0].color, externalLabels[0].color); assert.notEqual(localLabels[0].background, externalLabels[0].background);
  }
  assert(presentation.every(item => item.codeBeforeComment !== false), 'The original code must precede the full comment in both DOM and visual order');
  assert.equal(await root.locator('.remark[data-source-id^="gitlab-comments:"] .remark-answer-column tg-gitlab-remark-panel').count(), projection.items.length);
  assert.equal(await root.locator('.remark[data-source-id^="gitlab-comments:"] .remark-actionbar tg-gitlab-remark-panel').count(), projection.items.length);
  const remoteCard = root.locator(`.remark[data-comment-id="${projection.items[0].key}"]`);
  const answerPanel = remoteCard.locator('.remark-answer-column tg-gitlab-remark-panel'), actionsPanel = remoteCard.locator('.remark-actionbar tg-gitlab-remark-panel');
  await answerPanel.evaluate(node => node.dataset.fixtureIdentity = 'same-answer-panel');
  await actionsPanel.evaluate(node => node.dataset.fixtureIdentity = 'same-actions-panel');
  await remoteCard.getByRole('button', { name: 'Ответить', exact: true }).click();
  const editor = remoteCard.getByRole('textbox').first(); await editor.fill('Проверка адресного черновика без отправки');
  await editor.evaluate(node => node.dataset.fixtureIdentity = 'same-source-editor');
  const sourceRead = url => url.pathname === `/api/plugins/gitlab-comments/projects/${target.projectId}/worktree`;
  await page.route(sourceRead, route => route.fulfill({ status: 503, json: { error: 'Split panels read-only failure check' } }));
  await source.getByRole('button', { name: 'Перечитать состояние', exact: true }).click();
  await root.getByRole('button', { name: 'Повторить чтение GitLab', exact: true }).waitFor();
  assert.equal(await editor.inputValue(), 'Проверка адресного черновика без отправки');
  assert.equal(await answerPanel.getAttribute('data-fixture-identity'), 'same-answer-panel');
  assert.equal(await actionsPanel.getAttribute('data-fixture-identity'), 'same-actions-panel');
  assert.equal(await toggle.isEnabled(), true, 'One failed source does not block independent filters');
  await screenshot('split-source-read-error');
  await page.unroute(sourceRead); await root.getByRole('button', { name: 'Повторить чтение GitLab', exact: true }).click();
  await root.getByRole('button', { name: 'Повторить чтение GitLab', exact: true }).waitFor({ state: 'detached' });
  assert.equal(await editor.getAttribute('data-fixture-identity'), 'same-source-editor');
  assert.equal(await editor.inputValue(), 'Проверка адресного черновика без отправки');
  await editor.fill(''); await remoteCard.getByRole('button', { name: 'Ответить', exact: true }).click();
  const sourceBoundary = expected.findIndex((item, index) => index < expected.length - 1 && expected[index + 1].source !== item.source);
  if (sourceBoundary >= 0) {
    await cards.nth(sourceBoundary).evaluate(node => node.scrollIntoView({ block: 'start' }));
    await screenshot('source-labels-wide');
  }
  for (const item of beforeLocal.items) {
    const card = root.locator(`.remark[data-comment-id="${item.id}"]`); assert.equal(await card.locator('.comment-text').textContent(), item.text);
    await card.locator('.comment-note-heading').getByText('Замечание', { exact: true }).waitFor();
    await card.locator('.local-status').waitFor();
    assert.equal(await card.locator('.local-status').getAttribute('aria-label'), 'Локальная отметка: ' + (item.resolved ? 'У нас: закрыто' : 'У нас: открыто'));
    if (item.latestReply) {
      const discussionResponse = await page.request.get(`${base}/api/plugins/git-changes/projects/${target.projectId}/comments/${item.id}/discussion?${new URLSearchParams({ directory: target.directory })}`);
      assert(discussionResponse.ok()); const discussionData = await discussionResponse.json();
      const discussion = card.locator('.remark-answer-column app-comment-discussion'); await discussion.waitFor();
      const latestExecution = discussionData.items.findLast(action => action.execution);
      const previousSequences = [...new Set(discussionData.items.map(action => action.request.replySequence))].filter(sequence => sequence !== item.latestReply.sequence).sort((left, right) => left - right);
      const visibleSequences = new Set(previousSequences.filter((sequence, index) => index === 0 || index >= previousSequences.length - 6 || discussionData.items.some(action => action.request.replySequence === sequence && (action === latestExecution || ['Queued', 'CreatingChat', 'Running', 'Uncertain'].includes(action.execution?.status) || !action.receipt && !action.error))));
      const currentItems = discussionData.items.filter(action => action.request.replySequence === item.latestReply.sequence || visibleSequences.has(action.request.replySequence));
      await page.waitForFunction(({ id, count }) => document.querySelector(`.remark[data-comment-id="${id}"] .remark-answer-column app-comment-discussion`)?.querySelectorAll('.action').length === count, { id: item.id, count: currentItems.length });
      assert.equal(await discussion.getByRole('button', { name: /Текущее состояние|История диалога/ }).count(), 0);
      assert.deepEqual((await discussion.locator('.action').evaluateAll(nodes => nodes.map(node => node.dataset.requestId))).sort(), currentItems.map(action => action.request.requestId).sort());
      if (previousSequences.length) assert.equal(Number(await discussion.locator('.dialogue-turn').first().getAttribute('data-reply-sequence')), previousSequences[0], 'The initial saved exchange is retained in the default chat');
      const localDraft = discussion.getByRole('textbox', { name: 'Сообщение координатору', exact: true });
      await localDraft.fill('Не потерять уточнение при просмотре истории'); await localDraft.evaluate(node => node.dataset.fixtureIdentity = 'same-local-composer');
      while (await discussion.getByRole('button', { name: /^Предыдущие сообщения/ }).count()) await discussion.getByRole('button', { name: /^Предыдущие сообщения/ }).click();
      await page.waitForFunction(({ id, count }) => document.querySelector(`.remark[data-comment-id="${id}"] .remark-answer-column app-comment-discussion`)?.querySelectorAll('.action').length === count, { id: item.id, count: discussionData.items.length });
      const turns = await discussion.locator('.dialogue-turn').evaluateAll(nodes => nodes.map(node => ({ sequence: Number(node.dataset.replySequence),
        actions: [...node.querySelectorAll('.action')].map(action => action.dataset.requestId),
        answerVisible: !!node.querySelector('app-markdown')?.getClientRects().length,
        answerBeforeActions: [...node.querySelectorAll('.action')].every(action => !!(node.querySelector('app-markdown').compareDocumentPosition(action) & Node.DOCUMENT_POSITION_FOLLOWING)) })));
      const sequences = [...new Set([...discussionData.items.map(action => action.request.replySequence), item.latestReply.sequence])].sort((left, right) => left - right);
      assert.deepEqual(turns.map(turn => turn.sequence), sequences);
      for (const turn of turns) { assert(turn.answerVisible && turn.answerBeforeActions); assert.deepEqual(turn.actions, discussionData.items.filter(action => action.request.replySequence === turn.sequence).map(action => action.request.requestId)); }
      for (const action of discussionData.items) {
        const human = discussion.locator(`.action[data-request-id="${action.request.requestId}"]`);
        assert.equal(await human.getAttribute('data-author'), 'human'); await human.getByText('Вы', { exact: true }).waitFor();
        if (action.request.text) assert.equal(await human.locator('.human-text').textContent(), action.request.text, 'Chat preserves exact saved human messages, not an agent summary');
      }
      for (const action of discussionData.items.filter(action => action.execution)) {
        const execution = discussion.locator(`.execution-message[data-request-id="${action.request.requestId}"][data-execution-id="${action.execution.id}"]`);
        await execution.getByText('Исполнитель', { exact: true }).waitFor();
        assert(await execution.evaluate(node => !node.closest('.action') && node.parentElement.classList.contains('dialogue-turn')));
        const background = await execution.evaluate(node => getComputedStyle(node).backgroundColor);
        assert.notEqual(background, await card.locator('.reply').evaluate(node => getComputedStyle(node).backgroundColor));
        assert.equal(await execution.getAttribute('data-state'), action.execution.status);
        assert.equal(await execution.evaluate(node => Number(node.closest('.dialogue-turn').dataset.replySequence)), action.request.replySequence);
        if (action.execution.result?.evidence) { await execution.getByRole('region', { name: 'Проверки и ограничения исправления', exact: true }).waitFor(); assert.equal(await execution.locator('details').count(), 0); }
      }
      assert.equal(await discussion.getByText('Ответ ИИ, к которому относится решение', { exact: true }).count(), 0);
      if (!historyScreenshotSaved && discussionData.items.length > currentItems.length) { await card.evaluate(node => node.scrollIntoView({ block: 'start' })); await screenshot('local-dialogue-history-wide'); historyScreenshotSaved = true; }
      assert.equal(await localDraft.getAttribute('data-fixture-identity'), 'same-local-composer');
      assert.equal(await localDraft.inputValue(), 'Не потерять уточнение при просмотре истории'); await localDraft.fill('');
      dialogues.push({ id: item.id, turns, currentActionIds: currentItems.map(action => action.request.requestId), executions: discussionData.items.filter(action => action.execution).length });
      const reply = card.getByRole('region', { name: 'Ответ ИИ', exact: true }); await reply.waitFor();
      assert(await reply.evaluate(node => !!node.closest('.remark-answer-column')), 'The saved answer is in the AI column');
      if (item.latestReply.reply) {
        const answer = reply.locator('app-markdown'); await answer.waitFor();
        assert.equal(await answer.getAttribute('hidden'), null, 'A saved AI answer is visible without expanding its card');
      }
    } else await card.getByText('Ещё не передано на обработку', { exact: true }).waitFor();
    if (item.target.line) assert.equal((await card.locator('.code-source').allTextContents()).join('\n'), item.target.line.text);
  }
  for (const item of projection.items) if (item.code?.state === 'ready') assert.equal((await root.locator(`.remark[data-comment-id="${item.key}"] .code-source`).allTextContents()).join('\n'), item.code.text);
  for (const item of projection.items) {
    const localMark = root.locator(`.remark[data-comment-id="${item.key}"] .local-status`); await localMark.waitFor();
    assert.equal(await localMark.getAttribute('aria-label'), 'Локальная отметка: ' + (item.closedLocally ? 'У нас: закрыто' : 'У нас: открыто'));
    const discussionId = item.key.slice(beforeRemote.subscription.id.length + 1), reviews = beforeRemote.subscription.reviews.filter(job => job.discussionId === discussionId);
    if (reviews.length) {
      const analysis = root.locator(`.remark[data-comment-id="${item.key}"]`).getByRole('region', { name: `Ревью ИИ ${discussionId}`, exact: true });
      await analysis.waitFor();
      const panel = root.locator(`.remark[data-comment-id="${item.key}"] .remark-answer-column app-remark-source-panel`); await panel.waitFor();
      if (reviews.at(-1).reply) await analysis.locator('.analysis-answer .review-reply').last().waitFor();
    }
  }
  const localWithAnswer = beforeLocal.items.find(item => item.id === dialogues.find(dialogue => dialogue.executions > 0)?.id) ?? beforeLocal.items.find(item => item.latestReply?.reply);
  if (localWithAnswer) { await root.locator(`.remark[data-comment-id="${localWithAnswer.id}"]`).evaluate(node => node.scrollIntoView({ block: 'start' })); await screenshot('two-column-local-wide'); }
  if (localWithAnswer) { await root.locator(`.remark[data-comment-id="${localWithAnswer.id}"] .remark-footer`).evaluate(node => node.scrollIntoView({ block: 'start' })); await screenshot('two-column-local-footer-wide'); }
  if (localWithAnswer && await root.locator(`.remark[data-comment-id="${localWithAnswer.id}"] .execution-message`).count()) { await root.locator(`.remark[data-comment-id="${localWithAnswer.id}"] .execution-message`).last().evaluate(node => node.scrollIntoView({ block: 'center' })); await screenshot('local-agent-current-wide'); }
  if (localWithAnswer) { await root.locator(`.remark[data-comment-id="${localWithAnswer.id}"] .chat-composer`).evaluate(node => node.scrollIntoView({ block: 'center' })); await screenshot('chat-composer-wide'); }
  await root.evaluate(node => node.scrollIntoView({ block: 'start' })); await screenshot('unified-installed-wide');
  await toggle.uncheck(); await waitRows(projection.items.length); assert.equal(await root.locator('.remark[data-source-id="local"]').count(), 0); assert.equal(await cards.count(), projection.items.length);
  await filter.selectOption('resolved'); await waitRows(projection.items.filter(item => item.closedLocally).length); assert.equal(await cards.count(), projection.items.filter(item => item.closedLocally).length);
  await filter.selectOption('open'); await waitRows(projection.items.filter(item => !item.closedLocally).length); assert.equal(await cards.count(), projection.items.filter(item => !item.closedLocally).length);
  await toggle.check(); await filter.selectOption('all'); await waitRows(expected.length);
  const example = root.locator('.remark').filter({ has: page.locator('app-review-code') }).first();
  if (await example.count()) {
    await example.evaluate(node => node.scrollIntoView({ block: 'start' })); await screenshot('code-first-wide');
    const exact = (await example.locator('.code-source').allTextContents()).join('\n');
    await example.getByRole('button', { name: 'Скопировать исходный код', exact: true }).click();
    await example.getByRole('status').filter({ hasText: 'Исходный код скопирован.' }).waitFor();
    assert.deepEqual(await page.evaluate(() => globalThis.reviewClipboard), [exact]);
    assert.equal(await example.getByRole('button', { name: /Контекст|Открыть исходный контекст/ }).count(), 0, 'The unclear Context control is absent');
    await screenshot('unified-installed-copy');
  }
  await page.evaluate(() => document.documentElement.style.fontSize = '125%'); await cardLayout('two-column-125'); await screenshot('unified-installed-125', 1.25); await page.evaluate(() => document.documentElement.style.fontSize = '');
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } }); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } });
  await page.waitForFunction(() => innerWidth < 650); await root.evaluate(node => node.scrollIntoView({ block: 'start' })); await screenshot('unified-installed-narrow');
  await cardLayout('stacked-narrow', true);
  if (await example.count()) { await example.evaluate(node => node.scrollIntoView({ block: 'start' })); await screenshot('unified-installed-code-narrow'); }
  if (localWithAnswer) { await root.locator(`.remark[data-comment-id="${localWithAnswer.id}"]`).evaluate(node => node.scrollIntoView({ block: 'start' })); await screenshot('two-column-local-narrow'); }
  if (localWithAnswer) { await root.locator(`.remark[data-comment-id="${localWithAnswer.id}"] .remark-footer`).evaluate(node => node.scrollIntoView({ block: 'start' })); await screenshot('two-column-local-footer-narrow'); }
  if (localWithAnswer && await root.locator(`.remark[data-comment-id="${localWithAnswer.id}"] .execution-message`).count()) { await root.locator(`.remark[data-comment-id="${localWithAnswer.id}"] .execution-message`).last().evaluate(node => node.scrollIntoView({ block: 'start' })); await screenshot('local-agent-current-narrow'); }
  if (localWithAnswer) { await root.locator(`.remark[data-comment-id="${localWithAnswer.id}"] .chat-composer`).evaluate(node => node.scrollIntoView({ block: 'center' })); await screenshot('chat-composer-narrow'); }
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  await root.evaluate(node => node.scrollIntoView({ block: 'start' })); await screenshot('unified-installed-final');
  const afterLocal = await (await page.request.get(localUrl)).json(), afterRemote = await (await page.request.get(sourceUrl)).json();
  assert.deepEqual(afterLocal.items.map(item => [item.id, item.resolved, item.revision]), beforeLocal.items.map(item => [item.id, item.resolved, item.revision]));
  assert.equal(afterRemote.subscription.id, beforeRemote.subscription.id); assert.deepEqual(afterRemote.subscription.marks, beforeRemote.subscription.marks);
  assert.deepEqual(afterRemote.subscription.reviews.map(item => item.id), beforeRemote.subscription.reviews.map(item => item.id));
  assert.deepEqual(errors, []); assert.deepEqual(writes, []);
  await writeFile(join(output, 'unified-installed-result.json'), JSON.stringify({ passed: true, target, localItems: beforeLocal.items.length, gitlabItems: projection.items.length,
    checks, layouts, presentation, metadata, dialogues, localAnswerPlaceholder: true, splitSourceReadErrorRecovery: true, splitPanelDraftPreserved: true, errors, writes, actualOsClipboard: false, liveAiOrExternalWrites: false, noSettingsOrRemarkChanges: true }, null, 2));
  console.log('PASS installed unified remarks read-only: ' + output);
} catch (error) { await writeFile(join(output, 'unified-installed-diagnostics.json'), JSON.stringify({ message: error.message, errors, writes, checks, layouts }, null, 2)); await page.screenshot({ path: join(output, 'unified-installed-failure.png'), fullPage: true }).catch(() => {}); throw error; }
finally { await browser.close(); }
