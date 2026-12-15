import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { readFile, mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { execFileSync } from 'node:child_process';
import { randomUUID } from 'node:crypto';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const output = resolve(process.argv[2] ?? `artifacts/remarks-ui/plugin-chat-${randomUUID()}`);
await mkdir(output, { recursive: true });
for (const id of ['remarks', 'git-changes']) execFileSync(process.execPath, ['scripts/build-plugin-ui.mjs', join(output, 'packages'), '--package', `src/Plugins/${id === 'remarks' ? 'Remarks' : 'GitChanges'}`], { stdio: 'inherit' });
const packages = Object.fromEntries(await Promise.all(['remarks', 'git-changes'].map(async id => [id, await readFile(join(output, 'packages', id, 'ui/main.js'))])));
const manifest = JSON.parse(await readFile('src/Plugins/GitChanges/plugin.json', 'utf8'));
const contribution = manifest.contributions.find(item => item.slot === 'worktree.remarks');
assert(contribution, 'Use the actual declared local remark source');
const fontPath = '/fonts/material-symbols-rounded-10ecc147.woff2';
const font = await readFile('src/TodoGraph.WebApp/public' + fontPath);
const projectId = '11111111-1111-1111-1111-111111111111', directory = 'C:/fixture/compact-remark-chat', id = '22222222-2222-2222-2222-222222222222';
const original = 'Почему изменение условий не отражено в названии callback?\n\nСохранить исходную реплику целиком.';
const originalCode = 'on-conditions-changed="handlePricingConditionsChanged()"';
const item = { id, text: original, createdAt: '2026-11-26T08:00:00Z', resolved: false, revision: 0,
  target: { path: 'src/price-card.xml', comparison: 'Unstaged', line: { side: 'New', number: 6, text: originalCode } },
  latestReply: { sequence: 11, status: 'Answered', reply: 'Правка проверена. Нужно отдельно подтвердить runtime-поведение, прежде чем закрывать замечание.', completedAt: '2026-11-26T09:00:00Z' } };
const discussion = { items: Array.from({ length: 10 }, (_, index) => ({ request: { requestId: randomUUID(), action: index === 9 ? 'Accept' : 'Reply', replySequence: index + 1, text: index === 9 ? 'Выполнить согласованную правку' : `Реплика человека ${index + 1}`, model: 'fixture/model', variant: 'careful' }, createdAt: '2026-11-26T08:30:00Z', replyText: `Исходный разбор ${index + 1}. ` + 'Проверить фактический код и сохранить несвязанные изменения. '.repeat(3), receipt: { id: index + 1 }, error: null,
    execution: index === 9 ? { id: 10, revision: 1, status: 'Completed', result: { summary: 'Переименование проверено в текущем коде.', evidence: 'Это сохранённые данные контролируемого UI fixture, не результат живой модели.\n\n' + 'Ограничения проверки сохраняются полностью. '.repeat(6) } } : null })), runId: null };
const writes = [], errors = [], geometry = [], receipts = new Map(); let answerReady = false, failedRead = false;
const summary = { id: manifest.id, name: manifest.name, version: manifest.version, ownerProjectId: null, available: true, reason: null, contractVersion: manifest.api?.contractVersion ?? null, contributionSlots: ['worktree.remarks'] };
const server = createServer(async (request, response) => {
  const url = new URL(request.url, 'http://127.0.0.1');
  const json = (value, status = 200) => { response.writeHead(status, { 'Content-Type': 'application/json', 'Cache-Control': 'no-store' }); response.end(JSON.stringify(value)); };
  try {
    if (url.pathname === '/') {
      response.writeHead(200, { 'Content-Type': 'text/html' });
      return response.end(`<!doctype html><html lang="ru"><meta charset="utf-8"><title>Compact chat — controlled source UI fixture</title><style>@font-face{font-family:'Material Symbols Rounded';font-style:normal;font-weight:100 700;src:url('${fontPath}')}html{font-size:100%}body{margin:20px;background:#f4f6f3;font-family:Arial,sans-serif}main{max-width:1500px;margin:auto}</style><main><tg-remarks></tg-remarks></main><script type="module">import '/api/plugins/remarks/assets/ui/main.js'; document.querySelector('tg-remarks').context=${JSON.stringify({ projectId, directory, epoch: 1, active: true })};</script></html>`);
    }
    if (url.pathname === fontPath) { response.writeHead(200, { 'Content-Type': 'font/woff2' }); return response.end(font); }
    for (const [key, code] of Object.entries(packages)) if (url.pathname === `/api/plugins/${key}/assets/ui/main.js`) { response.writeHead(200, { 'Content-Type': 'text/javascript' }); return response.end(code); }
    if (url.pathname === '/api/plugin-catalog') return json({ slots: [{ id: 'worktree.remarks' }], plugins: [summary] });
    if (url.pathname === '/api/plugin-catalog/git-changes') return json({ ...summary, api: manifest.api, contributions: [{ ...contribution, entry: '/api/plugins/git-changes/assets/ui/main.js?v=fixture' }] });
    if (url.pathname === '/api/opencode/models') return json([{ id: 'fixture/model', variants: ['careful'] }]);
    if (url.pathname.endsWith('/ai-profiles/remarks')) return json({ profile: { model: 'fixture/model', variant: 'careful' }, revision: 1, hasOverride: true, source: 'case' });
    const prefix = `/api/plugins/git-changes/projects/${projectId}/`;
    if (url.pathname === prefix + 'review/comments') {
      if (failedRead) return json({ error: 'Controlled source read failure' }, 503);
      if (answerReady && item.latestReply.status === 'Pending') item.latestReply = { ...item.latestReply, status: 'Answered', reply: 'Закрывать рано: runtime-проверка ещё не подтверждена. Новые правки не запускались.' };
      return json({ items: [item], nextBefore: null, totalCount: 1, openCount: 1, activeJob: null, latestJob: null });
    }
    if (url.pathname === prefix + `review/comments/${id}`) return json({ comment: item, patch: null });
    if (url.pathname === prefix + `comments/${id}/discussion`) return json(discussion);
    if (url.pathname === prefix + `comments/${id}/actions` && request.method === 'POST') {
      let body = ''; for await (const chunk of request) body += chunk; const action = JSON.parse(body); writes.push(action);
      if (receipts.has(action.requestId)) { assert.deepEqual(receipts.get(action.requestId).request, action); return json(receipts.get(action.requestId).receipt); }
      assert.equal(action.action, 'Reply', 'The UI scenario must not create another executor or close the remark');
      assert.equal(action.replySequence, item.latestReply.sequence);
      const receipt = { requestId: action.requestId, jobId: randomUUID(), commentIds: [id] };
      discussion.items.push({ request: action, createdAt: new Date().toISOString(), replyText: item.latestReply.reply, receipt, error: null, execution: null });
      receipts.set(action.requestId, { request: action, receipt });
      item.latestReply = { sequence: item.latestReply.sequence + 1, status: 'Pending', reply: null };
      return json(receipt);
    }
    return json({ error: 'No fixture route: ' + url.pathname }, 404);
  } catch (error) { errors.push(error.message); return json({ error: error.message }, 500); }
});
await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
const base = `http://127.0.0.1:${server.address().port}`;
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/sidebar-concept-browser-82d47/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null });
await context.addInitScript(() => {
  const Native = ResizeObserver; globalThis.__chatObservers = new Set();
  globalThis.ResizeObserver = class extends Native { observe(...args) { super.observe(...args); globalThis.__chatObservers.add(this); } disconnect() { super.disconnect(); globalThis.__chatObservers.delete(this); } };
});
const page = await context.newPage(); page.setDefaultTimeout(30000); page.on('pageerror', error => errors.push(error.message));
await context.route('**/*', route => ['127.0.0.1', 'localhost'].includes(new URL(route.request().url()).hostname) ? route.continue() : route.abort());
const root = page.locator('tg-remarks'), source = page.locator('tg-local-remarks-source'), card = page.locator('tg-remarks-card'), panel = card.locator('tg-local-remark-panel').filter({ has: page.locator('.discussion') });
const editor = panel.getByRole('textbox', { name: 'Сообщение координатору', exact: true }), transcript = panel.getByRole('region', { name: 'Сообщения чата', exact: true });
const refresh = () => root.getByRole('button', { name: 'Перечитать источник', exact: true }).click();
async function layout(name, scale = 1) {
  await page.evaluate(async () => { await document.fonts.load('20px "Material Symbols Rounded"'); await document.fonts.ready; });
  const result = await panel.evaluate(panel => {
    const shadow = panel.shadowRoot, history = shadow.querySelector('.chat-transcript'), messages = shadow.querySelector('.chat-messages').getBoundingClientRect(), composer = shadow.querySelector('.chat-composer'), decisions = shadow.querySelector('.proposal-decision');
    return { width: innerWidth, transcriptHeight: history.clientHeight, cap: Math.min(parseFloat(getComputedStyle(document.documentElement).fontSize) * 22, innerHeight * .45),
      innerScroll: history.scrollHeight > history.clientHeight, horizontalOverflow: history.scrollWidth > history.clientWidth + 1, pageOverflow: document.documentElement.scrollWidth > innerWidth + 1,
      inputSize: parseFloat(getComputedStyle(composer.querySelector('textarea')).fontSize), rows: composer.querySelector('textarea').rows,
      composerHeight: composer.getBoundingClientRect().height, composerBorder: getComputedStyle(composer).borderTopWidth,
      visibleLabelCount: composer.querySelectorAll('label').length, sendText: composer.querySelector('.send-message').textContent.trim(),
      sameComposerRow: Math.abs(composer.querySelector('textarea').getBoundingClientRect().bottom - composer.querySelector('.send-message').getBoundingClientRect().bottom) <= 2,
      separate: !history.contains(composer) && !history.contains(decisions),
      messages: [...shadow.querySelectorAll('[data-author]')].map(node => { const rect = node.getBoundingClientRect(); return { author: node.dataset.author, left: rect.left - messages.left, right: messages.right - rect.right, icon: node.querySelector('.role-avatar .material-symbols-rounded')?.textContent.trim() }; }),
      clippedControls: [...shadow.querySelectorAll('button,textarea')].filter(node => node.getClientRects().length && (node.scrollWidth > node.clientWidth + 3 || node.scrollHeight > node.clientHeight + 3)).map(node => node.textContent.trim()),
      buttons: [...shadow.querySelectorAll('button')].map(node => parseFloat(getComputedStyle(node).fontSize)) };
  });
  assert(result.innerScroll && result.separate); assert(result.transcriptHeight <= result.cap + 2); assert.equal(result.horizontalOverflow || result.pageOverflow, false);
  assert.equal(result.inputSize, 16 * scale); assert.equal(result.rows, 1); assert.deepEqual(result.clippedControls, []); assert(result.buttons.every(size => size >= 14 * scale));
  assert(result.composerHeight <= 48 * scale && result.sameComposerRow, 'Empty composer remains a single compact row at every screen size');
  assert.equal(result.composerBorder, '0px'); assert.equal(result.visibleLabelCount, 0); assert.equal(result.sendText, 'send');
  for (const message of result.messages) {
    assert.equal(message.icon, { human: 'person', coordinator: 'forum', executor: 'build' }[message.author]);
    if (message.author === 'human') assert(message.left >= 10 && Math.abs(message.right) <= 2); else assert(Math.abs(message.left) <= 2 && message.right >= 10);
  }
  geometry.push({ name, ...result }); await card.evaluate(node => node.scrollIntoView({ block: 'start' })); await page.screenshot({ path: join(output, name + '.png') });
}
try {
  await page.goto(base, { waitUntil: 'commit' }); await editor.waitFor();
  const sourceHandle = await source.elementHandle();
  await page.waitForFunction(node => node.profile?.ready, sourceHandle);
  await page.waitForFunction(({ node, id }) => node.controllers.get(id)?.loaded, { node: sourceHandle, id });
  assert.equal(await card.locator('.comment-text').textContent(), original); await card.getByText('Замечание', { exact: true }).waitFor();
  assert.equal(await card.locator('.comment-author-name').textContent(), 'Автор не указан', 'The current local source has no saved author; the UI must not invent one');
  assert.equal(await card.locator('.comment-block').getAttribute('data-author-known'), 'false');
  assert.equal(await card.locator('tg-remarks-code').locator('.line-code').textContent(), originalCode, 'The exact original code remains before the note');
  const emptyHeight = await editor.evaluate(node => node.getBoundingClientRect().height);
  await editor.fill('Первая строка\nВторая строка\nТретья строка\nЧетвёртая строка');
  assert(await editor.evaluate(node => node.getBoundingClientRect().height) > emptyHeight, 'The compact field grows for multiline text');
  const longDraft = 'Длинное сообщение без потери текста\n'.repeat(100);
  await editor.fill(longDraft);
  assert.equal(await editor.inputValue(), longDraft);
  assert(await editor.evaluate(node => node.getBoundingClientRect().height <= 130 && node.scrollHeight > node.clientHeight), 'Long input scrolls within its bounded field');
  await editor.fill('');
  assert.equal(await editor.evaluate(node => node.getBoundingClientRect().height), emptyHeight, 'Empty field returns to its compact height');
  await editor.fill('Проверка фокуса'); await editor.focus(); await page.keyboard.press('Tab');
  assert(await panel.getByRole('button', { name: 'Отправить', exact: true }).evaluate(node => node.matches(':focus-visible')), 'The icon-only send button has a keyboard-visible focus');
  await editor.fill('');
  await transcript.evaluate(node => { node.scrollTop = 0; node.dispatchEvent(new Event('scroll')); });
  await panel.getByRole('button', { name: 'К последним сообщениям', exact: true }).waitFor();
  assert(await panel.getByRole('button', { name: 'Принять и выполнить', exact: true }).isDisabled(), 'Reading an older answer cannot accidentally accept the latest proposal');
  assert.equal(await panel.locator('.dialogue-turn').first().locator('.plain').first().textContent(), 'Реплика человека 1');
  await editor.fill('Черновик при чтении начала'); await editor.evaluate(node => node.dataset.fixtureIdentity = 'same-composer');
  const before = await panel.locator('.human-turn').count(); await panel.getByRole('button', { name: /^Предыдущие сообщения/ }).click();
  assert(await panel.locator('.human-turn').count() > before); assert.equal(await editor.inputValue(), 'Черновик при чтении начала');
  const readPosition = await transcript.evaluate(node => node.scrollTop);
  await refresh();
  await page.waitForFunction(node => !node.loading, sourceHandle);
  assert.equal(await transcript.evaluate(node => node.scrollTop), readPosition, 'Refresh preserves the actual reading position after paging, not a guessed zero');
  await panel.getByRole('button', { name: 'К последним сообщениям', exact: true }).click();
  const question = 'Можно ли закрыть замечание после исправления?'; await editor.fill(question);
  const actionPattern = `**/comments/${id}/actions`; let originalRequest;
  await page.route(actionPattern, async route => { originalRequest = route.request().postDataJSON(); const response = await route.fetch(); assert(response.ok()); await route.abort('failed'); });
  await panel.getByRole('button', { name: 'Отправить', exact: true }).click();
  await panel.getByRole('button', { name: 'Проверить исходное действие', exact: true }).waitFor();
  await editor.fill('Новый черновик не теряется'); await page.unroute(actionPattern);
  assert(await panel.getByRole('button', { name: 'Отправить', exact: true }).isDisabled(), 'An unknown receipt blocks a new request even when a newer draft is present');
  await panel.getByRole('button', { name: 'Проверить исходное действие', exact: true }).click();
  await page.waitForFunction(({ node, id }) => !node.controllers.get(id).pending, { node: sourceHandle, id });
  assert.equal(await editor.getAttribute('data-fixture-identity'), 'same-composer', 'Pending reviewer does not recreate the composer');
  assert.equal(await editor.inputValue(), 'Новый черновик не теряется');
  answerReady = true; await refresh();
  await panel.locator('.current-turn .answer').getByText(/Закрывать рано: runtime/).waitFor();
  assert.equal(await panel.locator(`[data-request-id="${originalRequest.requestId}"] .plain`).textContent(), question);
  assert.equal(await editor.getAttribute('data-fixture-identity'), 'same-composer');
  assert.equal(receipts.size, 1); assert.equal(writes.length, 2); assert.deepEqual(writes[0], writes[1]); assert.equal(item.resolved, false); assert.equal(discussion.items.filter(entry => entry.execution).length, 1);
  failedRead = true; await refresh();
  await root.getByRole('alert').filter({ hasText: 'Controlled source read failure' }).waitFor();
  assert.equal(await editor.inputValue(), 'Новый черновик не теряется');
  failedRead = false; await refresh();
  await page.waitForFunction(node => !node.loading && !node.readError, sourceHandle);
  const execution = discussion.items.find(entry => entry.execution).execution;
  execution.status = 'Uncertain'; await refresh();
  const stop = panel.getByRole('button', { name: 'Остановить исполнение', exact: true }); await stop.waitFor();
  assert(await stop.evaluate(node => !node.closest('.chat-transcript')), 'Active/uncertain controls remain outside the short scrolling history');
  await panel.getByRole('button', { name: 'Проверить исходное исполнение', exact: true }).waitFor();
  await editor.fill('Не отправлять во время неизвестного исполнения');
  assert(await panel.getByRole('button', { name: 'Отправить', exact: true }).isDisabled());
  execution.status = 'Completed'; await refresh();
  await stop.waitFor({ state: 'detached' });
  await editor.fill(''); await layout('chat-wide');
  await page.evaluate(() => document.documentElement.style.fontSize = '125%'); await layout('chat-125', 1.25); await page.evaluate(() => document.documentElement.style.fontSize = '');
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } }); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } });
  await page.waitForFunction(() => innerWidth < 650); await layout('chat-narrow');
  await page.reload({ waitUntil: 'commit' }); await editor.waitFor(); assert.equal(await panel.locator(`[data-request-id="${originalRequest.requestId}"] .plain`).textContent(), question);
  await page.evaluate(() => document.querySelector('tg-remarks').remove());
  await page.waitForFunction(() => globalThis.__chatObservers.size === 0);
  assert.deepEqual(errors, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, actualPluginUi: true, controlledHttp: true, nativeModel: false, installed: false, exactReplay: true, originalRetained: true, composerIdentity: true, lifecycleCleanup: true, geometry }, null, 2));
  console.log('PASS actual plugin-owned compact chat: original note, roles/scroll, draft/replay, pending/answer, read recovery, wide/narrow/125%, observer cleanup. ' + output);
} catch (error) { await page.screenshot({ path: join(output, 'failure.png') }).catch(() => {}); await writeFile(join(output, 'failure.json'), JSON.stringify({ error: error.message, errors, writes, geometry }, null, 2)); throw error; }
finally { await browser.close(); await new Promise(resolve => server.close(resolve)); }
