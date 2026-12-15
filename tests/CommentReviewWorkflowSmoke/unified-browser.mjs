import assert from 'node:assert/strict';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join, sep } from 'node:path';
import { pathToFileURL } from 'node:url';
import { saveAiProfile } from '../Fixtures/ai-profile-browser.mjs';
import { saveUnifiedFailure, measureRemarks, waitForLocalSymbols } from './unified-browser-support.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const [base, projectId, directory, folder] = process.argv.slice(2), output = resolve(folder);
assert(resolve(directory).startsWith(output + sep), 'Writes are restricted to the Program.cs isolated fixture, never an installed application');
assert(['127.0.0.1', 'localhost', '[::1]'].includes(new URL(base).hostname), 'Only the owned loopback fixture is supported');
await mkdir(output, { recursive: true });

// The old browser.mjs / compact-list-browser.mjs still describe the removed
// Angular screen. --browser --unified-only selects THIS dynamic-package scenario;
// do not silently run the obsolete scripts as evidence for the extracted UI.
const prefix = `/api/plugins/gitlab-comments/projects/${projectId}`;
const localPrefix = `/api/plugins/git-changes/projects/${projectId}/review`;
const localOwner = `/api/plugins/git-changes/projects/${projectId}`;
const profilePath = `${localOwner}/ai-profiles/remarks`;
const localSourceId = JSON.stringify(['git-changes', 'worktree.remarks', 'tg-local-remarks-source']);
const remoteSourceId = JSON.stringify(['gitlab-comments', 'worktree.remarks', 'tg-gitlab-remarks-source']);
const canonicalTab = 'plugin:remarks:tg-remarks';
const target = tab => `${base}/projects/${projectId}/worktree?${new URLSearchParams({ directory, tab })}`;
const stages = [], errors = [], writes = [], blocked = [], routeErrors = [], geometry = [], requests = [], consoleMessages = [];
const releases = new Set(), explicitWrites = new Set();
let successfulSourceReads = 0, originalError = null;
async function stage(name) {
  stages.push({ name, at: new Date().toISOString() });
  await writeFile(join(output, 'unified-progress.json'), JSON.stringify(stages, null, 2));
  console.log('Unified browser stage: ' + name);
}
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null });
await context.addInitScript(() => {
  const clipboard = { writtenText: [] }; globalThis.__unifiedClipboard = clipboard;
  Object.defineProperty(navigator, 'clipboard', { configurable: true, value: { async writeText(text) { clipboard.writtenText.push(text); } } });
});
const page = await context.newPage(); page.setDefaultTimeout(60000);
page.on('pageerror', error => errors.push({ message: error.message, stack: error.stack }));
page.on('console', message => { if (['error', 'warning'].includes(message.type())) consoleMessages.push({ type: message.type(), text: message.text(), location: message.location() }); });
page.on('request', request => requests.push({ method: request.method(), path: new URL(request.url()).pathname }));
page.on('response', response => { if (new URL(response.url()).pathname === prefix + '/worktree' && response.ok()) successfulSourceReads++; });
const requestFailures = [];
page.on('requestfailed', request => requestFailures.push({ method: request.method(), path: new URL(request.url()).pathname, error: request.failure()?.errorText }));
await context.route('**/*', route => {
  const request = route.request(), url = new URL(request.url());
  if (url.origin !== new URL(base).origin) { blocked.push({ method: request.method(), path: url.href, reason: 'outside owned fixture origin' }); return route.abort(); }
  if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) {
    const entry = { method: request.method(), path: url.pathname }; writes.push(entry);
    // The actual line-relevance source API is a read-only POST. Nothing else may
    // mutate on mount. Every intentional UI write below is admitted by exact path.
    const readOnlyLines = request.method() === 'POST' && url.pathname === localOwner + '/line-sources';
    if (!readOnlyLines && !explicitWrites.has(`${request.method()} ${url.pathname}`)) { blocked.push(entry); return route.abort(); }
  }
  return route.continue();
});

const root = page.locator('tg-remarks:visible');
const localSource = root.locator('tg-local-remarks-source'), remoteSource = root.locator('tg-gitlab-remarks-source');
const cards = root.locator('tg-remarks-card:visible');
const card = (key, visible = true) => root.locator(`tg-remarks-card${visible ? ':visible' : ''}`).filter({ has: page.locator(`article.remark[data-comment-id="${key}"]`) });
const sourceBox = title => root.locator('.source-box').filter({ has: page.getByRole('heading', { name: title, exact: true }) });
const filter = root.getByRole('combobox', { name: 'Фильтр замечаний', exact: true });
const localToggle = root.getByRole('checkbox', { name: 'Показывать локальные', exact: true });
const commentsNav = page.getByRole('navigation', { name: 'Разделы рабочей копии', exact: true }).getByRole('button', { name: 'Замечания', exact: true });
async function json(path) {
  const response = await page.request.get(base + path);
  assert(response.ok(), `${path}: HTTP ${response.status()}`);
  assert.match(response.headers()['content-type'] ?? '', /application\/json/, `${path}: real JSON API required, not SPA fallback`);
  return response.json();
}
const getLocal = () => json(`${localPrefix}/comments?${new URLSearchParams({ directory })}`);
const getRemote = () => json(`${prefix}/worktree?${new URLSearchParams({ directory })}`);
const getDiscussion = id => json(`${localOwner}/comments/${id}/discussion?${new URLSearchParams({ directory })}`);
const waitRows = count => page.waitForFunction(count => {
  const root = document.querySelector('tg-remarks');
  return !!root?.shadowRoot && [...root.shadowRoot.querySelectorAll('tg-remarks-card')].filter(node => !node.hidden).length === count;
}, count);
const visibleKeys = () => cards.evaluateAll(nodes => nodes.map(node => node.row.item.key));
async function waitSource(locator) {
  await locator.waitFor();
  await locator.evaluate(async source => { if (source.updateComplete) await source.updateComplete; });
  await page.waitForFunction(tag => {
    const source = document.querySelector('tg-remarks')?.shadowRoot?.querySelector(tag);
    if (!source?.readRemarks) return false;
    const state = source.readRemarks(); return state.loaded && !state.loading && !state.error;
  }, await locator.evaluate(node => node.localName));
}
async function stopRemotePoll() {
  // Control the real source's fixture timer only; projection/DOM/API stay real.
  await remoteSource.evaluate(source => { clearInterval(source.timer); source.timer = null; });
  await waitSource(remoteSource);
}
async function openCard(locator, ownerTag) {
  await locator.locator('.remark-source-column .comment-text').waitFor();
  await locator.locator(`.remark-answer-column ${ownerTag}`).waitFor();
  await locator.locator(`.remark-actionbar ${ownerTag}`).waitFor();
  assert.equal(await locator.locator('.remark-disclosure').count(), 0, 'Original comment, saved answer and actions require no disclosure');
  assert.deepEqual(await locator.locator(ownerTag).evaluateAll(nodes => nodes.map(node => node.kind).sort()), ['actions', 'answer']);
}
async function layout(name, scale = 1) {
  await waitForLocalSymbols(page);
  const result = await root.evaluate(measureRemarks);
  geometry.push({ name, ...result });
  // Capture before assertions too, so a visual assertion failure remains inspectable.
  await page.screenshot({ path: join(output, name + '.png'), fullPage: false });
  assert.equal(result.overflow, false, name);
  assert.deepEqual(result.clipped, [], name);
  assert(result.buttons.every(size => size >= 14 * scale), name + ': control typography');
  assert(result.inputs.every(size => size >= 16 * scale), name + ': form typography');
  assert(result.comments.every(item => item.size >= 16 * scale && !item.clipped), name + ': complete readable original comments');
  assert(result.columns.every(item => item.count === (item.width <= 52 * result.rootFontSize + 1 ? 1 : 2)), name + ': responsive source/answer columns');
}
async function setEnabled(id, enabled) {
  const response = await page.request.post(`${base}/api/plugins/projects/${projectId}/${id}/enabled`, { data: { enabled } });
  assert(response.ok(), 'Real project plugin enablement must succeed');
  const receipt = await response.json();
  assert.equal(receipt.plugins.find(item => item.id === id)?.configuredEnabled, enabled);
  writes.push({ method: 'POST', path: `/api/plugins/projects/${projectId}/${id}/enabled`, fixtureSetup: true });
  // Same public catalogue refresh as the visible recheck; no reload or DB shortcut.
  await root.evaluate(node => node.controller.refresh());
}
function gateRead(pattern) {
  let release, started, completed;
  const gate = new Promise(resolve => release = resolve), seen = new Promise(resolve => started = resolve), done = new Promise(resolve => completed = resolve);
  releases.add(release);
  return { seen, done, release, async install() {
    await page.route(pattern, async route => {
      started();
      try { await gate; await route.continue(); }
      catch (error) { if (!page.isClosed()) routeErrors.push(error.message); }
      finally { completed(); }
    });
  } };
}

try {
  await stage('preflight real packages and profile API');
  const catalog = await json(`/api/plugin-catalog?${new URLSearchParams({ projectId })}`);
  for (const id of ['remarks', 'git-changes', 'gitlab-comments']) assert.equal(catalog.plugins.find(item => item.id === id)?.available, true, `${id} must be selected in the prepared private catalog`);
  const remarks = await json(`/api/plugin-catalog/remarks?${new URLSearchParams({ projectId })}`);
  assert(remarks.contributions.some(item => item.slot === 'worktree.tab' && item.element === 'tg-remarks' && item.aliases?.includes('comments')), 'Real manifest supplies generic comments alias');
  for (const path of [profilePath, `${prefix}/ai-profiles/review`]) {
    const profile = await json(`${path}?${new URLSearchParams({ directory })}`);
    assert(Number.isSafeInteger(profile.revision) && ['worktree', 'case', 'project', 'unset'].includes(profile.source) && typeof profile.hasOverride === 'boolean',
      `Fixture requires IPluginAiProfiles at ${path}; no browser stub is allowed`);
  }
  const models = await json('/api/opencode/models');
  assert(models.some(model => model.id === 'fixture/model' && model.variants.includes('careful')), 'Program.cs must expose its controlled model catalog; never select a live paid model');

  // Gate just one optional source description. Gating host enablement would block
  // the independent Remarks package itself, unlike the removed built-in screen.
  const descriptionPattern = url => url.pathname === '/api/plugin-catalog/gitlab-comments';
  const catalogGate = gateRead(descriptionPattern); await catalogGate.install();
  await page.goto(target('comments'), { waitUntil: 'commit' });
  await commentsNav.waitFor(); await root.waitFor();
  assert.equal(await commentsNav.getAttribute('aria-pressed'), 'true', 'Old comments URL resolves the declared dynamic-tab alias');
  await waitSource(localSource); await cards.first().waitFor();
  assert.equal(await remoteSource.count(), 0, 'A pending optional source description does not hold back the local source');
  assert.equal(await localToggle.isEnabled(), true);
  assert.match(await filter.locator('option:checked').textContent(), /—/, 'Partial discovery does not invent confirmed totals');
  catalogGate.release(); await catalogGate.done; await page.unroute(descriptionPattern);
  await waitSource(remoteSource); await stopRemotePoll();
  await stage('dynamic discovery and independent source readiness');

  const initialLocal = await getLocal(), initialRemote = await getRemote(), subscription = initialRemote.subscription;
  assert.equal(initialLocal.nextBefore, null, 'This fixture fits one owner page; do not silently omit older test comments');
  assert(subscription?.snapshot?.discussions.length >= 3);
  const key = id => subscription.id + ':' + id;
  const expected = [...initialLocal.items.filter(item => !item.resolved).map(item => ({ id: item.id, at: item.createdAt, source: 'local', sourceId: localSourceId })),
    ...subscription.snapshot.discussions.filter(item => subscription.marks[item.id]?.state !== 'Done').map(item => ({ id: key(item.id), at: [...item.notes].sort((a, b) => Date.parse(a.createdAt) - Date.parse(b.createdAt))[0].createdAt, source: 'remote', sourceId: remoteSourceId }))]
    .sort((a, b) => Date.parse(b.at) - Date.parse(a.at) || (a.sourceId < b.sourceId ? -1 : a.sourceId > b.sourceId ? 1 : 0) || (a.id < b.id ? -1 : a.id > b.id ? 1 : 0));
  await waitRows(expected.length);
  assert.deepEqual(await visibleKeys(), expected.map(item => item.id));
  assert(expected.some((item, index) => item.source === 'local' && expected.slice(0, index).some(other => other.source === 'remote') && expected.slice(index + 1).some(other => other.source === 'remote')), 'Sources are interleaved by original comment date');
  assert.equal(await localSource.evaluate(node => node.readRemarks().presentation.kind), 'local');
  await localSource.getByRole('combobox', { name: 'Модель ревью', exact: true }).waitFor();
  await localSource.getByRole('combobox', { name: 'Режим модели ревью', exact: true }).waitFor();
  await remoteSource.getByRole('combobox', { name: 'Модель GitLab', exact: true }).waitFor();
  await remoteSource.getByRole('combobox', { name: 'Режим GitLab', exact: true }).waitFor();
  assert(writes.every(item => item.method === 'POST' && item.path === localOwner + '/line-sources'), 'Read-only mount must not save profiles, start AI, close remarks or write to GitLab');
  assert.equal(await page.locator('app-worktree-review').count(), 0, 'No legacy Angular Remarks implementation backs this scenario');
  assert.equal(await page.getByRole('navigation', { name: 'Разделы рабочей копии', exact: true }).getByRole('button', { name: 'GitLab review', exact: true }).count(), 0);

  const newest = card(key('remote-new'));
  await openCard(newest, 'tg-gitlab-remark-panel');
  await newest.getByText('GitLab: закрыто', { exact: true }).waitFor();
  await newest.getByLabel('Локальная отметка: У нас: открыто', { exact: true }).waitFor();
  assert.equal(await newest.locator('.local-status-label').textContent(), 'У нас: открыто');
  await newest.locator('.comment-block .remark-badges').getByText('ИИ: Не оценено', { exact: true }).waitFor();
  const remoteAuthor = [...subscription.snapshot.discussions.find(item => item.id === 'remote-new').notes].sort((a, b) => Date.parse(a.createdAt) - Date.parse(b.createdAt))[0].author;
  assert.equal(await newest.locator('.comment-content .comment-author-name').textContent(), remoteAuthor, 'Actual GitLab source author belongs to the original content, not the whole card');
  assert.equal(await newest.locator('.remark-answer-column .remark-badges').count(), 0, 'Original comment status tags stay on the left');
  const remoteOriginal = [...subscription.snapshot.discussions.find(item => item.id === 'remote-new').notes].sort((a, b) => Date.parse(a.createdAt) - Date.parse(b.createdAt))[0].body;
  assert.equal(await newest.evaluate(node => node.row.item.text), remoteOriginal, 'The real remote source exposes the whole original Markdown, not an excerpt');
  assert.equal((await newest.locator('.comment-text').innerText()).replace(/\s+/g, ' ').trim(), remoteOriginal.replaceAll('**', '').replace(/\s+/g, ' ').trim(), 'The controlled fixture Markdown remains fully visible');
  await newest.locator('.remark-answer-column').getByText('Ещё не передано на обработку ИИ', { exact: true }).waitFor();
  assert.notEqual(subscription.marks['remote-new']?.state, 'Done', 'Remote closure is not local closure');
  for (const item of initialLocal.items.filter(item => !item.resolved)) {
    const localCard = card(item.id); await openCard(localCard, 'tg-local-remark-panel');
    assert.equal(await localCard.locator('.comment-text').textContent(), item.text);
    if (item.target.line) {
      const code = localCard.locator('tg-remarks-code'); await code.waitFor();
      assert.equal(await code.evaluate(node => node.code.text), item.target.line.text, 'Full saved quote, not current worktree file');
      assert.equal(await code.locator('.line-code code').evaluateAll(nodes => nodes.map(node => node.textContent).join('\n')), item.target.line.text);
      assert.equal(await code.evaluate(node => node.code.firstLine), item.target.line.number);
    }
    if (item.latestReply?.reply) await localCard.locator('.remark-answer-column').getByText('Предложение', { exact: true }).first().waitFor();
  }
  assert.equal(await page.evaluate(() => globalThis.reviewCodeAttack), undefined, 'Saved TypeScript/XML code stays literal');
  const typeScript = initialLocal.items.find(item => item.target.path === 'example.ts'); assert(typeScript);
  const typeCode = card(typeScript.id).locator('tg-remarks-code');
  await typeCode.getByRole('button', { name: 'Копировать код', exact: true }).click();
  assert.equal(await page.evaluate(() => globalThis.__unifiedClipboard.writtenText.at(-1)), typeScript.target.line.text);
  await typeCode.getByRole('button', { name: 'Выбрать строку 1', exact: true }).click();
  await typeCode.getByRole('button', { name: 'Выбрать строку 3', exact: true }).click({ modifiers: ['Shift'] });
  await typeCode.getByRole('button', { name: 'Копировать строки 1–3', exact: true }).click();
  assert.equal(await page.evaluate(() => globalThis.__unifiedClipboard.writtenText.at(-1)), typeScript.target.line.text.split('\n').slice(0, 3).join('\n'));
  const idle = await remoteSource.evaluate(async source => {
    const ticket = source.ticket, context = source.context;
    await new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)));
    return { before: ticket, after: source.ticket, sameContext: context === source.context };
  });
  assert.equal(idle.before, idle.after); assert.equal(idle.sameContext, true);
  await remoteSource.evaluate(source => source.dispatchEvent(new CustomEvent('plugintabstatus', { detail: { busy: true, attention: true }, bubbles: true, composed: true })));
  await commentsNav.getByRole('status', { name: 'Выполняется действие плагина', exact: true }).waitFor();
  await commentsNav.getByLabel('Требует внимания', { exact: true }).waitFor();
  assert.equal(await remoteSource.getByRole('button', { name: 'Перечитать состояние', exact: true }).isEnabled(), true);
  await remoteSource.evaluate(source => source.dispatchEvent(new CustomEvent('plugintabstatus', { detail: { busy: false, attention: false }, bubbles: true, composed: true })));
  await commentsNav.getByRole('status', { name: 'Выполняется действие плагина', exact: true }).waitFor({ state: 'detached' });
  await root.evaluate(node => node.scrollIntoView({ block: 'start' })); await layout('unified-wide');

  const readAt = await remoteSource.evaluate(node => node.readRemarks().updatedAt), readsAt = successfulSourceReads;
  await remoteSource.evaluate(source => { source.visibleRemarkCount = 1; source.requestUpdate(); });
  await waitRows(initialLocal.items.filter(item => !item.resolved).length + 1);
  await root.getByRole('button', { name: 'Предыдущие замечания: GitLab', exact: true }).click(); await waitRows(expected.length);
  if (successfulSourceReads === readsAt) assert.equal(await remoteSource.evaluate(node => node.readRemarks().updatedAt), readAt);
  await localToggle.uncheck(); await waitRows(2);
  assert.equal(await cards.evaluateAll(nodes => nodes.filter(node => node.row.sourceId === JSON.stringify(['git-changes', 'worktree.remarks', 'tg-local-remarks-source'])).length), 0);
  await filter.selectOption('closed'); await card(key('remote-local-closed')).waitFor(); await waitRows(1);
  await card(key('remote-local-closed')).getByLabel('Локальная отметка: У нас: закрыто', { exact: true }).waitFor();
  assert.equal(await card(key('remote-local-closed')).locator('.local-status-label').textContent(), 'У нас: закрыто');
  assert.equal(await newest.count(), 0);
  assert.equal(await card(key('remote-new'), false).count(), 1, 'Filter hides a stable source-owned card instead of disposing its panels');
  await filter.selectOption('open'); await localToggle.check(); await waitRows(expected.length);
  assert.deepEqual(await visibleKeys(), expected.map(item => item.id));
  await stage('full original code/comment/answers, source panels, paging and filters');

  await newest.getByRole('button', { name: 'Ответить', exact: true }).click();
  const draft = newest.getByRole('textbox', { name: 'Текст ответа remote-new', exact: true });
  const remoteDraft = 'Сохранить адресный черновик при обновлении и фильтрации';
  await draft.fill(remoteDraft); const draftHandle = await draft.elementHandle();
  await draft.evaluate(node => { node.dataset.fixtureIdentity = 'same-remote-editor'; });
  const worktreePattern = url => url.pathname === prefix + '/worktree';
  const readGate = gateRead(worktreePattern); await readGate.install();
  const beforeRead = await remoteSource.evaluate(node => node.readRemarks().updatedAt);
  await remoteSource.getByRole('button', { name: 'Перечитать состояние', exact: true }).click(); await readGate.seen;
  assert.equal(await draft.inputValue(), remoteDraft); assert.equal(await localToggle.isEnabled(), true);
  await localToggle.uncheck(); await waitRows(2); await localToggle.check(); await waitRows(expected.length);
  await filter.selectOption('closed'); await waitRows(1); await filter.selectOption('open'); await waitRows(expected.length);
  assert.equal(await draft.getAttribute('data-fixture-identity'), 'same-remote-editor');
  assert.equal(await draftHandle.evaluate(node => node.isConnected), true);
  assert.equal(await remoteSource.evaluate(node => node.readRemarks().updatedAt), beforeRead, 'Starting a background read does not falsify freshness');
  readGate.release(); await readGate.done; await page.unroute(worktreePattern); await waitSource(remoteSource);
  assert.equal(await draft.inputValue(), remoteDraft);
  const lastSuccess = await remoteSource.evaluate(node => node.readRemarks().updatedAt);
  await page.route(worktreePattern, route => route.fulfill({ status: 503, json: { error: 'Fixture source read failure' } }));
  await remoteSource.getByRole('button', { name: 'Перечитать состояние', exact: true }).click();
  await sourceBox('GitLab').getByText('Показаны последние успешно прочитанные данные. Время не обновлено.', { exact: true }).waitFor();
  assert.equal(await remoteSource.evaluate(node => node.readRemarks().updatedAt), lastSuccess);
  assert.equal(await draft.inputValue(), remoteDraft);
  assert.equal(await cards.evaluateAll(nodes => nodes.filter(node => node.row.sourceId === JSON.stringify(['git-changes', 'worktree.remarks', 'tg-local-remarks-source'])).length), initialLocal.items.filter(item => !item.resolved).length);
  await page.unroute(worktreePattern);
  await sourceBox('GitLab').getByRole('button', { name: 'Перечитать источник', exact: true }).click(); await waitSource(remoteSource);
  assert.equal(await draft.getAttribute('data-fixture-identity'), 'same-remote-editor');
  await stage('source-owned remote draft survives background delay, filter and read failure');

  explicitWrites.add(`PUT ${prefix}/subscriptions/${subscription.id}/local-status`);
  await newest.getByRole('button', { name: 'Закрыть у нас', exact: true }).click(); await newest.waitFor({ state: 'hidden' });
  const closed = (await getRemote()).subscription;
  assert.equal(closed.marks['remote-new'].state, 'Done'); assert.equal(closed.snapshot.discussions.find(item => item.id === 'remote-new').resolved, true);
  await filter.selectOption('closed'); await newest.waitFor();
  await newest.getByLabel('Локальная отметка: У нас: закрыто', { exact: true }).waitFor();
  assert.equal(await newest.locator('.local-status-label').textContent(), 'У нас: закрыто');
  assert.equal(await newest.getByRole('textbox', { name: 'Текст ответа remote-new', exact: true }).inputValue(), remoteDraft);
  await filter.selectOption('all');
  const xml = initialLocal.items.find(item => !item.resolved && item.target.path === 'example.xml'); assert(xml);
  const xmlCard = card(xml.id); await openCard(xmlCard, 'tg-local-remark-panel');
  explicitWrites.add(`POST ${localPrefix}/comments/${xml.id}/decision`);
  await xmlCard.getByRole('button', { name: 'Закрыть замечание', exact: true }).click();
  await xmlCard.getByRole('button', { name: 'Открыть заново', exact: true }).waitFor();
  assert.equal((await getLocal()).items.find(item => item.id === xml.id).resolved, true);
  assert.deepEqual((await getRemote()).subscription.marks, closed.marks, 'Local source close does not change remote-source local marks');

  // Real source-owned profile, discussion and history UI. Controlled transport in
  // Program.cs owns model execution; the browser neither mocks source DOM nor calls
  // a paid/native model provider. Profile restoration itself must remain read-only.
  explicitWrites.add(`PUT ${profilePath}`);
  await localSource.getByRole('combobox', { name: 'Модель ревью', exact: true }).selectOption('fixture/model');
  await localSource.getByRole('combobox', { name: 'Режим модели ревью', exact: true }).selectOption('careful');
  await saveAiProfile(localSource.locator('tg-ai-profile'));
  const persistedProfile = await json(`${profilePath}?${new URLSearchParams({ directory })}`);
  assert.deepEqual(persistedProfile.profile, { model: 'fixture/model', variant: 'careful' });
  const answered = (await getLocal()).items.find(item => !item.resolved && item.target.path === 'review.txt' && item.latestReply?.status === 'Answered' && item.latestReply.reply);
  assert(answered, 'Backend fixture must seed an answered local discussion');
  const answeredCard = card(answered.id); await openCard(answeredCard, 'tg-local-remark-panel');
  const editor = answeredCard.getByRole('textbox', { name: 'Сообщение координатору', exact: true });
  const localDraft = 'Только адресный ответ координатору; черновик должен пережить отключение источника';
  await editor.fill(localDraft); const localDraftHandle = await editor.elementHandle();
  await answeredCard.getByRole('button', { name: 'Принять и выполнить', exact: true }).waitFor();
  await answeredCard.getByRole('button', { name: 'Отклонить предложение', exact: true }).waitFor();
  await answeredCard.getByRole('button', { name: 'Исходная версия и история ответов', exact: true }).click();
  await answeredCard.getByRole('button', { name: 'Перечитать исходную версию и историю', exact: true }).waitFor();
  await answeredCard.locator('.history pre').waitFor();
  assert.equal((await getDiscussion(answered.id)).items.every(item => item.request?.requestId), true);
  await stage('real source-owned close, profile, saved answer, proposal controls and history');

  // The central architectural acceptance check: disabling Diff must not remove
  // Remarks or the live independent GitLab source/draft. Re-enable restores data.
  const remarksHandle = await root.elementHandle();
  const beforeDisable = await getLocal();
  const mutationCount = () => writes.filter(item => item.path !== localOwner + '/line-sources').length;
  const mutationsBeforeRemount = mutationCount();
  await setEnabled('git-changes', false); await localSource.waitFor({ state: 'detached' });
  assert.equal(await remarksHandle.evaluate(node => node.isConnected), true);
  assert.equal(await localDraftHandle.evaluate(node => node.isConnected), false);
  assert.equal(await draftHandle.evaluate(node => node.isConnected), true);
  assert.equal(await draft.inputValue(), remoteDraft);
  assert.equal((await page.request.get(`${base}${localPrefix}/comments?${new URLSearchParams({ directory })}`)).status(), 403);
  await sourceBox('Локальные Diff').getByRole('link', { name: 'Настройки проекта', exact: true }).waitFor();
  await remoteSource.getByRole('button', { name: 'Перечитать состояние', exact: true }).click(); await waitSource(remoteSource);
  assert.equal(await cards.evaluateAll(nodes => nodes.filter(node => node.row.sourceId === JSON.stringify(['git-changes', 'worktree.remarks', 'tg-local-remarks-source'])).length), 0);
  await root.evaluate(node => node.scrollIntoView({ block: 'start' })); await layout('unified-diff-disabled');
  await setEnabled('git-changes', true); await waitSource(localSource); await card(answered.id).waitFor();
  assert.equal(await card(answered.id).getByRole('textbox', { name: 'Сообщение координатору', exact: true }).inputValue(), localDraft);
  assert.deepEqual((await getLocal()).items.map(item => [item.id, item.resolved]), beforeDisable.items.map(item => [item.id, item.resolved]));
  assert.deepEqual((await getRemote()).subscription.marks, closed.marks);
  await setEnabled('gitlab-comments', false); await remoteSource.waitFor({ state: 'detached' });
  assert.equal(await root.count(), 1); await card(answered.id).waitFor();
  assert.equal((await page.request.get(`${base}${prefix}/worktree?${new URLSearchParams({ directory })}`)).status(), 403);
  await sourceBox('GitLab').getByRole('link', { name: 'Настройки проекта', exact: true }).waitFor();
  await layout('unified-gitlab-disabled');
  await setEnabled('gitlab-comments', true); await waitSource(remoteSource); await stopRemotePoll();
  await card(key('remote-new')).waitFor();
  assert.equal(await card(key('remote-new')).getByRole('textbox', { name: 'Текст ответа remote-new', exact: true }).inputValue(), remoteDraft);
  assert.equal((await getRemote()).subscription.id, subscription.id); assert.deepEqual((await getRemote()).subscription.marks, closed.marks);
  const sourceOrder = await root.evaluate(node => node.records.filter(record => ['git-changes', 'gitlab-comments'].includes(record.pluginId)).map(record => record.pluginId));
  assert.deepEqual(sourceOrder, ['git-changes', 'gitlab-comments'], 'Re-enable restores manifest priority, not last registration time');
  assert.equal(mutationCount(), mutationsBeforeRemount + 4, 'Only the four explicit enablement writes occur across source remounts; profile/draft restoration never submits anything');
  await stage('Diff and GitLab disable independently, with guards, drafts, history and re-enable');

  // Explicit real local reply/reject through the UI, using the backend's controlled
  // read-only reviewer seam. No external GitLab write or native provider is enabled.
  const actionPath = `${localOwner}/comments/${answered.id}/actions`;
  explicitWrites.add(`POST ${actionPath}`);
  const humanText = 'Проверь актуальное состояние после исправления, код пока не меняй.';
  await card(answered.id).getByRole('textbox', { name: 'Сообщение координатору', exact: true }).fill(humanText);
  const replyResponse = page.waitForResponse(response => response.request().method() === 'POST' && new URL(response.url()).pathname === actionPath);
  await card(answered.id).getByRole('button', { name: 'Отправить', exact: true }).click();
  const replyReceipt = await (await replyResponse).json(); assert.deepEqual(replyReceipt.commentIds, [answered.id]);
  await page.waitForFunction(({ id, previous }) => {
    const source = document.querySelector('tg-remarks')?.shadowRoot?.querySelector('tg-local-remarks-source');
    const item = source?.items.find(item => item.id === id); return item?.latestReply?.status === 'Answered' && item.latestReply.sequence > previous && !source.loading;
  }, { id: answered.id, previous: answered.latestReply.sequence });
  await card(answered.id).getByText(humanText, { exact: true }).waitFor();
  assert((await getDiscussion(answered.id)).items.some(turn => turn.request.action === 'Reply' && turn.request.text === humanText));
  const fileBeforeReject = await readFile(join(directory, 'review.txt'), 'utf8');
  await card(answered.id).getByRole('textbox', { name: 'Сообщение координатору', exact: true }).fill('Предложение отклоняю; изменения не выполнять.');
  const rejectResponse = page.waitForResponse(response => response.request().method() === 'POST' && new URL(response.url()).pathname === actionPath);
  await card(answered.id).getByRole('button', { name: 'Отклонить предложение', exact: true }).click();
  assert.equal((await (await rejectResponse).json()).action, 'Reject');
  await card(answered.id).getByText('Предложение отклонено. Код не менялся.', { exact: true }).waitFor();
  assert.equal(await readFile(join(directory, 'review.txt'), 'utf8'), fileBeforeReject);
  // Acceptance is separately exercised by Program.cs with actual controlled edits.
  // Here prove discoverability and source ownership, not another silent execution.
  const latestMessages = card(answered.id).getByRole('button', { name: 'К последним сообщениям', exact: true });
  if (await latestMessages.isVisible()) await latestMessages.click();
  await card(answered.id).getByRole('button', { name: 'Принять и выполнить', exact: true }).click({ trial: true });
  await stage('source-owned addressed reply/reject completed through real API and controlled reviewer');

  await root.evaluate(node => node.scrollIntoView({ block: 'start' })); await layout('unified-all-wide');
  await page.evaluate(() => { document.documentElement.style.fontSize = '125%'; }); await layout('unified-125', 1.25);
  await page.evaluate(() => { document.documentElement.style.fontSize = ''; });
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } });
  await page.waitForFunction(() => innerWidth < 650); await layout('unified-narrow');
  await page.evaluate(() => { document.documentElement.style.fontSize = '125%'; }); await layout('unified-narrow-125', 1.25);
  await card(answered.id).evaluate(node => node.scrollIntoView({ block: 'start' }));
  await layout('unified-narrow-card-125', 1.25);
  await page.evaluate(() => { document.documentElement.style.fontSize = ''; });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });

  await page.goto(target(canonicalTab), { waitUntil: 'commit' }); await waitSource(localSource); await waitSource(remoteSource);
  assert.equal(await commentsNav.getAttribute('aria-pressed'), 'true');
  // The removed source-owned tab is not hardcoded back into the host. Its old URL
  // receives generic unavailability, and the normal dynamic tab remains reachable.
  await page.goto(target('plugin:gitlab-comments:tg-gitlab-comments'), { waitUntil: 'commit' });
  await page.locator('.plugin-tab-unavailable').waitFor(); await commentsNav.click(); await waitSource(remoteSource);
  await page.goto(target('comments') + '&' + new URLSearchParams({ commentId: xml.id }), { waitUntil: 'commit' });
  await card(xml.id).waitFor(); assert.equal(await filter.inputValue(), 'all', 'Exact local deep-link key reveals a closed item without changing it');
  assert.equal((await getLocal()).items.find(item => item.id === xml.id).resolved, true);
  await waitSource(localSource); await stopRemotePoll();
  await root.evaluate(node => node.scrollIntoView({ block: 'start' })); await layout('unified-final');
  await card(xml.id).evaluate(node => node.scrollIntoView({ block: 'start' })); await layout('unified-final-card');
  assert.deepEqual(errors, []); assert.deepEqual(blocked, []); assert.deepEqual(routeErrors, []);
  await writeFile(join(output, 'unified-result.json'), JSON.stringify({ passed: true, realHostAndBothPluginApis: true,
    extractedRemarksPackage: true, externalGitLab: 'isolated GET-only fixture; Program.cs checks ExternalWrites == 0',
    controlledReviewer: true, nativePaidModel: false, acceptanceUiExecution: false, acceptanceEvidence: 'Program.cs backend workflow, not this browser action',
    interleaved: true, commonFilters: true, localToggle: true, separateClosures: true, fullOriginalCodeAndComments: true,
    sourceOwnedPanelsAndControls: true, draftAcrossRefreshFailureFiltering: true, bothSourcesDisabledAndReenabledIndependently: true,
    independentSourceDiscovery: true, genericAliasAndCanonicalTab: true, localProfileApi: profilePath,
    obsoleteScriptsNotEvidence: ['browser.mjs', 'compact-list-browser.mjs'], stages, geometry, errors, writes, blocked, routeErrors }, null, 2));
  console.log('PASS extracted dynamic Remarks: actual packages/APIs, source-owned UI/reply/reject/history, independent disable/re-enable, alias, full code, Chrome wide/narrow/125%.');
} catch (error) {
  originalError = error;
  try { await saveUnifiedFailure(page, output, error, { stages, errors, writes, blocked, routeErrors, geometry, requests, requestFailures, consoleMessages }); }
  catch (captureError) { console.error('Secondary unified diagnostic failure:', captureError); }
  throw error;
} finally {
  for (const release of releases) release();
  const cleanup = await Promise.allSettled([page.unrouteAll({ behavior: 'ignoreErrors' }), browser.close()]);
  for (const result of cleanup) if (result.status === 'rejected') {
    if (originalError) console.error('Secondary unified cleanup failure:', result.reason);
    else throw result.reason;
  }
}
