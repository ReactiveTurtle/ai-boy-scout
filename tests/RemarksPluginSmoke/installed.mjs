import assert from 'node:assert/strict';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, dirname } from 'node:path';
import { pathToFileURL } from 'node:url';
import { parseArgs } from 'node:util';
import { measureRemarks, waitForLocalSymbols } from '../CommentReviewWorkflowSmoke/unified-browser-support.mjs';
import { isLineEvidenceRead } from './installed-read-policy.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1. This script does not build, install or deploy anything.');
const { values: options } = parseArgs({ options: { target: { type: 'string' }, output: { type: 'string' },
  base: { type: 'string', default: 'http://127.0.0.1:5207' }, 'playwright-module': { type: 'string' }, 'minimal-composer': { type: 'boolean', default: false }, 'concept-followup': { type: 'boolean', default: false } } });
assert(options.target && options.output, 'Required: --target <JSON file> --output <NEW folder> [--base URL] [--playwright-module path]');
const base = new URL(options.base);
assert(base.protocol === 'http:' && ['127.0.0.1', 'localhost', '[::1]'].includes(base.hostname) && base.pathname === '/' && !base.search && !base.hash && !base.username && !base.password,
  'Only an explicit loopback HTTP host origin is supported');
const target = JSON.parse(await readFile(resolve(options.target), 'utf8'));
assert(typeof target.projectId === 'string' && /^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(target.projectId), 'Target needs a registered projectId UUID');
assert(typeof target.directory === 'string' && target.directory && !/[\0\r\n]/.test(target.directory), 'Target needs an exact directory');
const { projectId, directory } = target;
const expected = JSON.parse(await readFile(new URL('../../src/Plugins/Remarks/plugin.json', import.meta.url), 'utf8'));
const output = resolve(options.output);
await mkdir(dirname(output), { recursive: true });
await mkdir(output); // Intentionally fail for ANY existing folder, even an empty one.
const save = (name, value) => writeFile(resolve(output, name), JSON.stringify(value, null, 2));
const stages = [], blockedWrites = [], allowedEvidenceReads = [], blockedRequests = [], pageErrors = [], consoleErrors = [], requestFailures = [], responses = [], screenshots = [];
const facts = { installed: true, fixture: false, readOnly: true, projectId, directory, base: base.origin,
  expectedVersion: expected.version, observedVersion: null, cardProof: false, inspectedCards: 0, sourceStates: [],
  paidModelCalls: false, mutationsPerformed: false, negativeCapabilities: 'Not induced on production; covered separately by owned fixtures.' };
let browser, context, page, phase = 'startup', originalError = null, savedView = null, savedRootFont = null;
async function stage(name) { phase = name; stages.push({ name, at: new Date().toISOString() }); await save('progress.json', stages); console.log('Installed Remarks: ' + name); }
const samePath = (a, b) => {
  const clean = value => String(value).replaceAll('\\', '/').replace(/\/+$/, '');
  return process.platform === 'win32' ? clean(a).toLowerCase() === clean(b).toLowerCase() : clean(a) === clean(b);
};
const pageUrl = new URL(target.url ?? `/projects/${projectId}/worktree`, base);
assert(pageUrl.origin === base.origin && pageUrl.pathname === `/projects/${projectId}/worktree`, 'Optional target.url must address this exact project/worktree screen');
assert(!pageUrl.searchParams.has('directory') || pageUrl.searchParams.get('directory') === directory, 'target.url directory must exactly match target.directory');
if (!pageUrl.searchParams.has('directory')) pageUrl.searchParams.set('directory', directory);
const urlFor = tab => { const url = new URL(pageUrl); url.searchParams.set('tab', tab); return url.href; }; // Preserve other deep-link parameters and hash.
const rawError = error => ({ name: error?.name ?? 'Error', message: error?.message ?? String(error), stack: error?.stack ?? null });
const safeNetworkUrl = value => { try { const url = new URL(value); return url.origin + url.pathname; } catch { return 'invalid-url'; } };

// Match the installed public safe Markdown renderer's text-node contract using
// the existing parser, not repository HTML or a second source implementation.
function markdownText(tokens = [], origin) {
  const href = value => { try { return ['http:', 'https:'].includes(new URL(value, origin).protocol); } catch { return false; } };
  return tokens.map(token => {
    const content = () => token.tokens ? markdownText(token.tokens, origin) : token.text ?? '';
    switch (token.type) {
      case 'space': case 'br': case 'hr': return '';
      case 'heading': case 'paragraph': case 'text': case 'strong': case 'em': case 'del': case 'blockquote': case 'link': return content();
      case 'codespan': case 'code': return token.text;
      case 'list': return token.items.map(item => (item.task ? item.checked ? '☑ ' : '☐ ' : '') + markdownText(item.tokens, origin)).join('');
      case 'image': return (token.text || 'Изображение') + (href(token.href) ? ' — открыть' : '');
      case 'table': return [...token.header, ...token.rows.flat()].map(cell => markdownText(cell.tokens, origin)).join('');
      default: return token.text ?? token.raw ?? '';
    }
  }).join('');
}

// Browser-side metadata only: do not return stored comment bodies or drafts.
function sourceState(root) {
  const entries = (root.records ?? []).map(record => {
    const source = root.sources?.get(record.id), state = source?.snapshot, node = record.elementNode;
    const profile = node?.profile, pickerRoots = node?.shadowRoot?.querySelectorAll('tg-ai-profile') ?? [];
    const profilePending = [...pickerRoots].some(picker => !picker.state || picker.state.loading || picker.state.saving) || !!node?.modelLoading;
    const ancillary = [profile?.error, node?.modelError, node?.connectionError].filter(Boolean);
    const error = record.error || source?.error || state?.error || null;
    return { id: record.id, pluginId: record.pluginId, slot: record.slot, element: record.element, state: record.state,
      connected: !!node?.isConnected, loaded: !!state?.loaded, loading: !!state?.loading, hasMore: !!state?.hasMore,
      updatedAt: state?.updatedAt ?? null, itemCount: state?.items?.length ?? null, hasError: !!error,
      kind: state?.presentation?.kind ?? 'other', split: source?.connection.splitPresentation ?? null,
      primaryPending: record.state === 'loading' || record.state === 'ready' && !state?.loaded && !error,
      profilePending, ancillaryWarningCount: ancillary.length,
      modelUnavailable: !!profile && !profile.ready || !!node?.modelError,
      modelReadinessNote: profile?.loading || node?.modelLoading ? 'Model catalog loads independently; not a remarks-read barrier.'
        : profile && !profile.model ? 'No AI model selected; reading remarks remains available.'
        : profile?.error || node?.modelError ? 'AI profile/model is unavailable; the source UI shows its exact reason. No fallback model is selected.' : null,
      remoteConnectionConfigured: typeof node?.connection?.configured === 'boolean' ? node.connection.configured : null,
      scopeNote: node?.connection?.configured === false ? 'Remote connection is unconfigured; no remote-comment coverage is claimed.'
        : node?.worktree && !node.worktree.subscription ? 'No current remote subscription is bound to this worktree; no remote-comment coverage is claimed.' : null,
      reason: record.state === 'unavailable' ? 'Source unavailable according to the host; no empty read claimed.' : error ? 'Source read/declaration error; not an empty successful result.' : null };
  });
  return { discovery: { loaded: !!root.discovery?.loaded, loading: !!root.discovery?.loading, hasError: !!root.discovery?.error, updatedAt: root.discovery?.updatedAt ?? null },
    sources: entries, settled: !!root.discovery?.loaded && !root.discovery?.loading && entries.every(entry => !entry.primaryPending && !entry.loading),
    hasError: !!root.discovery?.error || entries.some(entry => entry.hasError && entry.state !== 'unavailable') };
}
async function api(path) {
  assert(path.startsWith('/api/'), 'Only the actual host read APIs may be used');
  const response = await context.request.get(new URL(path, base).href, { timeout: 90000 });
  assert(response.ok(), `Read API ${path.split('?')[0]} failed with HTTP ${response.status()}`);
  assert.match(response.headers()['content-type'] ?? '', /application\/json/, 'Read API returned SPA HTML instead of a public JSON contract');
  return response.json();
}
const widget = () => page.locator('tg-remarks:visible');
async function settled() {
  const deadline = Date.now() + 90000;
  await widget().waitFor({ timeout: 90000 });
  await page.waitForFunction(() => {
    const root = document.querySelector('tg-remarks');
    if (!root?.discovery?.loaded || root.discovery.loading) return false;
    return root.records.every(record => {
      const source = root.sources.get(record.id), snapshot = source?.snapshot;
      const error = record.error || source?.error || snapshot?.error;
      return record.state !== 'loading' && !snapshot?.loading && !(record.state === 'ready' && !snapshot?.loaded && !error);
    });
  }, undefined, { timeout: Math.max(1, deadline - Date.now()) });
  // Wait for already-ready consumer/card rendering, not unrelated model catalogs.
  await widget().evaluate(async root => {
    await root.updateComplete; await root.updateComplete;
    for (const card of root.shadowRoot.querySelectorAll('tg-remarks-card')) {
      await card.updateComplete; await card.updateComplete;
      for (const panel of card.panels ?? []) if (panel?.updateComplete) await panel.updateComplete;
    }
  });
  return widget().evaluate(sourceState);
}
async function assertTarget() {
  const current = new URL(page.url());
  assert.equal(current.origin, base.origin); assert.equal(current.pathname, pageUrl.pathname);
  assert.equal(current.searchParams.get('directory'), directory);
  for (const [key, value] of pageUrl.searchParams) if (!['directory', 'tab'].includes(key)) assert(current.searchParams.getAll(key).includes(value), 'Existing deep-link parameters must survive tab navigation');
  assert.equal(current.hash, pageUrl.hash);
  const scope = await widget().evaluate(root => ({ projectId: root.context.projectId, directory: root.context.directory }));
  assert(scope.projectId === projectId && scope.directory === directory, 'Installed Remarks must retain the exact target scope');
}
async function capture(name, scale = 1) {
  const state = await settled(); assert(state.settled, 'Screenshot must not show primary loading as the final state');
  await waitForLocalSymbols(page);
  const measured = await widget().evaluate(measureRemarks);
  const authors = await widget().locator('tg-remarks-card:visible .comment-author-name').evaluateAll(nodes => nodes.map(node => ({
    size: parseFloat(getComputedStyle(node).fontSize), clipped: node.scrollWidth > node.clientWidth + 1 || node.scrollHeight > node.clientHeight + 2,
    aligned: Math.abs(node.getBoundingClientRect().left - node.closest('.comment-content').querySelector('.comment-text').getBoundingClientRect().left) < 1,
  })));
  assert(authors.every(author => author.size >= 16 * scale - .05 && !author.clipped && author.aligned), 'Original author names remain readable and aligned with the comment body at every screen/font size');
  const files = await widget().locator('tg-remarks-card:visible .remark-file-heading').evaluateAll(nodes => nodes.map(node => ({
    aligned: Math.abs(node.firstElementChild.getBoundingClientRect().top - node.querySelector('.remark-file').getBoundingClientRect().top) < 2,
    clipped: node.scrollWidth > node.clientWidth + 1,
  })));
  assert(files.every(file => file.aligned && !file.clipped), 'Long original file paths wrap next to their icon, without orphaned icons or clipping');
  if (options['concept-followup']) {
    const headers = await widget().locator('tg-remarks-card:visible tg-remarks-code').evaluateAll(nodes => nodes.map(node => {
      const root = node.shadowRoot, header = root.querySelector('.code-toolbar'), hint = root.querySelector('.selection-hint');
      return { width: node.clientWidth, height: header.getBoundingClientRect().height, hintInHeader: header.contains(hint),
        hintVisible: hint.getClientRects().length > 0, described: root.querySelector('.code-scroll').getAttribute('aria-describedby') === hint.id };
    }));
    assert(headers.length > 0 && headers.every(header => header.hintInHeader && header.hintVisible && header.described), 'Installed compact code header must preserve visible accessible selection guidance');
    assert(headers.filter(header => header.width >= 700 * scale).every(header => header.height <= 60 * scale), 'Wide original code header must be compact without smaller text');
    const primaryActions = await widget().locator('tg-gitlab-remark-panel').evaluateAll(panels => panels.flatMap(panel => {
      const view = panel.source;
      return [...panel.shadowRoot.querySelectorAll('.thread-actions button[id^="review-toggle-"]')].map(button => {
        const key = button.id.slice('review-toggle-'.length);
        const item = view.subscriptions.find(item => item.snapshot?.discussions.some(discussion => view.replyKey(item, discussion) === key));
        const discussion = item?.snapshot.discussions.find(discussion => view.replyKey(item, discussion) === key);
        if (!item || !discussion) return { addressed: false };
        const active = item.reviews.some(job => job.discussionId === discussion.id && ['Queued', 'Running', 'Unknown'].includes(job.status));
        const expectedDisabled = !!(view.loading || view.modelLoading || !view.connection?.configured || !view.fresh(item) || active || view.reviewRequests.blocked(item, discussion));
        const reply = button.parentElement.querySelector('button[id^="reply-toggle-"]');
        return { addressed: true, primary: button.classList.contains('primary'), guardsMatch: button.disabled === expectedDisabled,
          accented: getComputedStyle(button).backgroundColor !== getComputedStyle(reply).backgroundColor };
      });
    }));
    assert(primaryActions.length > 0 && primaryActions.every(button => button.addressed && button.primary && button.guardsMatch && button.accented), 'Actual review actions must be visually primary while retaining the original source guards');
    facts.conceptFollowup = { compactHeaders: headers.length, primaryActions: primaryActions.length, unchangedObservedGuards: true };
  }
  if (options['minimal-composer']) {
    const composers = await widget().evaluate(root => [...root.shadowRoot.querySelectorAll('tg-remarks-card')].flatMap(card =>
      [...card.shadowRoot.querySelectorAll('tg-local-remark-panel')].flatMap(panel => {
        const composer = panel.shadowRoot?.querySelector('.chat-composer'); if (!composer) return [];
        const input = composer.querySelector('textarea'), send = composer.querySelector('.send-message');
        return [{ rows: input.rows, empty: !input.value, height: composer.getBoundingClientRect().height,
          border: getComputedStyle(composer).borderTopWidth, labels: composer.querySelectorAll('label').length,
          sameRow: Math.abs(input.getBoundingClientRect().bottom - send.getBoundingClientRect().bottom) <= 2,
          sendAccessibleName: send.getAttribute('aria-label'), iconOnly: send.textContent.trim() === 'send' }];
      })));
    assert(composers.length > 0, 'Minimal composer verification requires an actual local discussion');
    assert(composers.every(item => item.rows === 1 && !item.labels && item.border === '0px' && item.sameRow &&
      item.sendAccessibleName === 'Отправить' && item.iconOnly && (!item.empty || item.height <= 48 * scale)), 'Installed composer must be a minimal single row with accessible icon-only send');
    facts.minimalComposers = composers;
  }
  // Result geometry intentionally contains no comment text or control labels.
  const geometry = { width: measured.width, rootFontSize: measured.rootFontSize, overflow: measured.overflow, clippedControlCount: measured.clipped.length,
    minimumButtonSize: measured.buttons.length ? Math.min(...measured.buttons) : null, minimumInputSize: measured.inputs.length ? Math.min(...measured.inputs) : null,
    commentCount: measured.comments.length, clippedCommentCount: measured.comments.filter(item => item.clipped).length,
    minimumCommentSize: measured.comments.length ? Math.min(...measured.comments.map(item => item.size)) : null, columns: measured.columns };
  await page.screenshot({ path: resolve(output, name + '.png'), fullPage: false }); screenshots.push({ file: name + '.png', geometry, settled: true });
  assert(!geometry.overflow && !geometry.clippedControlCount && !geometry.clippedCommentCount, 'Installed Remarks has overflow or clipped controls/original comments');
  assert(geometry.minimumButtonSize === null || geometry.minimumButtonSize >= 14 * scale - .05, 'Buttons must remain at least 14px at the current font preference');
  assert(geometry.minimumInputSize === null || geometry.minimumInputSize >= 16 * scale - .05, 'Form values must remain at least 16px at the current font preference');
  assert(geometry.minimumCommentSize === null || geometry.minimumCommentSize >= 16 * scale - .05, 'Original comments must remain at least 16px');
  return state;
}
async function checkFilter() {
  const result = await widget().evaluate(root => {
    const cards = [...root.shadowRoot.querySelectorAll('tg-remarks-card')];
    return { total: cards.length, visible: cards.filter(card => !card.hidden).length, consistent: cards.every(card => {
      const expected = (root.showLocal || card.row.presentation.kind !== 'local') && (root.filter === 'all' || card.row.item.closedLocally === (root.filter === 'closed'));
      return card.hidden === !expected;
    }) };
  });
  assert(result.consistent, 'View-only filters must follow local closure and declared local-source kind');
  return { total: result.total, visible: result.visible };
}
async function inventory() {
  return widget().evaluate(root => {
    const roots = [root.shadowRoot];
    for (let index = 0; index < roots.length; index++) for (const node of roots[index].querySelectorAll('*')) if (node.shadowRoot) roots.push(node.shadowRoot);
    const filter = root.shadowRoot.querySelector('select[aria-label="Фильтр замечаний"]'), toggle = root.shadowRoot.querySelector('.local-toggle input');
    const profileSettled = node => {
      for (let ancestor = node; ancestor; ancestor = ancestor.parentElement ?? ancestor.getRootNode()?.host) {
        if (ancestor.localName === 'tg-ai-profile') return !!ancestor.state?.loaded && !ancestor.state.loading && !ancestor.state.saving;
      }
      return true;
    };
    const candidates = roots.flatMap(root => [...root.querySelectorAll('textarea,input,select')]).filter(node => node !== filter && node !== toggle);
    const fields = candidates.filter(profileSettled);
    globalThis.__installedRemarks.fields = fields.map(node => ({ node, value: node.value, checked: node.checked }));
    globalThis.__installedRemarks.cards = [...root.shadowRoot.querySelectorAll('tg-remarks-card')].map(node => ({ node, id: node.row.id, sourceId: node.row.sourceId, key: node.row.item.key, text: node.row.item.text }));
    return { cardCount: globalThis.__installedRemarks.cards.length, untouchedFieldCount: fields.length, pendingProfileFieldCount: candidates.length - fields.length };
  });
}
async function checkRetained() {
  const retention = await widget().evaluate(root => {
    const saved = globalThis.__installedRemarks, cards = [...root.shadowRoot.querySelectorAll('tg-remarks-card')];
    let confirmedRemovals = 0, unchangedCards = 0, dataLoss = false;
    for (const old of saved.cards) {
      const state = root.sources.get(old.sourceId)?.snapshot, item = state?.items.find(item => item.key === old.key);
      const record = root.records.find(record => record.id === old.sourceId);
      if (record?.state === 'unavailable') { confirmedRemovals++; continue; }
      if (!item && state?.loaded && !state.error) { confirmedRemovals++; continue; }
      if (!item) { dataLoss = true; continue; }
      if (item.text === old.text) { unchangedCards++; if (!cards.some(card => card === old.node && card.row.id === old.id)) dataLoss = true; }
    }
    return { unchangedCards, confirmedRemovals, dataLoss,
      untouchedFields: saved.fields.every(field => field.node.isConnected && field.node.value === field.value && field.node.checked === field.checked) };
  });
  assert(!retention.dataLoss && retention.untouchedFields, 'Background reads/filters must not discard stable cards or alter source-owned draft/profile inputs');
  return retention;
}
async function failureArtifacts(error) {
  const captures = [
    ['failure.png', async () => { if (!page) throw new Error('Chrome page was not created'); await page.evaluate(async () => { await document.fonts.load('20px "Material Symbols Rounded"'); await document.fonts.ready; }); await page.screenshot({ path: resolve(output, 'failure.png'), fullPage: false, timeout: 10000 }); }],
    ['failure-dom.json', async () => {
      const dom = await page.evaluate(() => {
        const shadows = []; function walk(root, prefix) { for (const [index, node] of [...root.querySelectorAll('*')].entries()) if (node.shadowRoot) { const host = `${prefix}/${node.localName}[${index}]`; shadows.push({ host, html: node.shadowRoot.innerHTML }); walk(node.shadowRoot, host); } }
        walk(document, 'document'); return { document: document.documentElement.outerHTML, shadows };
      }); await save('failure-dom.json', dom);
    }],
    ['failure-sources.json', async () => {
      const data = await page.evaluate(() => {
        const root = document.querySelector('tg-remarks');
        return { url: location.href, context: root?.context, discovery: root?.discovery,
          records: root?.records?.map(record => ({ id: record.id, pluginId: record.pluginId, element: record.element, entry: record.entry, state: record.state, error: record.error, connected: record.elementNode?.isConnected })),
          sources: [...(root?.sources?.values() ?? [])].map(source => ({ id: source.id, scope: source.connection.scope, loaded: source.snapshot?.loaded, loading: source.snapshot?.loading,
            error: source.error || source.snapshot?.error, updatedAt: source.snapshot?.updatedAt, itemCount: source.snapshot?.items.length,
            profileError: source.element.profile?.error || source.element.modelError, connectionError: source.element.connectionError })) };
      }); await save('failure-sources.json', data);
    }],
    ['failure-errors.json', () => save('failure-errors.json', { error: rawError(error), phase, url: page?.url(), stages, facts, blockedWrites, blockedRequests, pageErrors, consoleErrors, requestFailures })],
  ];
  const results = await Promise.allSettled(captures.map(([, capture]) => capture()));
  await save('failure-artifacts.json', captures.map(([file], index) => ({ file, state: results[index].status,
    ...(results[index].status === 'rejected' ? { error: rawError(results[index].reason) } : {}) })));
}

try {
  await stage('open visible Google Chrome with a read-only network guard');
  const modulePath = options['playwright-module'] ?? process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/sidebar-concept-browser-82d47/node_modules/playwright/index.mjs');
  const { chromium } = await import(pathToFileURL(resolve(modulePath)));
  const { marked } = await import(pathToFileURL(resolve('src/TodoGraph.WebApp/node_modules/marked/lib/marked.esm.js')));
  browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  context = await browser.newContext({ viewport: null, serviceWorkers: 'block' });
  await context.addInitScript(() => {
    globalThis.__installedRemarks = { clipboardAttempts: 0 };
    const denied = async () => { globalThis.__installedRemarks.clipboardAttempts++; throw new Error('System clipboard is disabled for this read-only acceptance scenario.'); };
    Object.defineProperty(navigator, 'clipboard', { configurable: true, value: { writeText: denied, readText: denied } });
  });
  await context.route('**/*', route => {
    const request = route.request(), url = new URL(request.url()), record = { method: request.method(), url: safeNetworkUrl(request.url()) };
    if (url.origin !== base.origin) { blockedRequests.push({ ...record, reason: 'Outside the selected installed host origin' }); return route.abort('blockedbyclient'); }
    if (isLineEvidenceRead(url, request.method(), request.postData(), base, target)) {
      allowedEvidenceReads.push(record); return route.continue();
    }
    if (!['GET', 'HEAD', 'OPTIONS'].includes(request.method())) {
      (url.pathname === '/api' || url.pathname.startsWith('/api/') ? blockedWrites : blockedRequests).push({ ...record, reason: 'Only GET/HEAD/OPTIONS and the exact selected owner line-evidence read are permitted' });
      return route.abort('blockedbyclient');
    }
    return route.continue();
  });
  if (typeof context.routeWebSocket === 'function') await context.routeWebSocket('**/*', route => {
    const url = new URL(route.url());
    if (['ws:', 'wss:'].includes(url.protocol) && url.host === base.host) route.connectToServer();
    else { blockedRequests.push({ method: 'WS', url: safeNetworkUrl(route.url()), reason: 'Foreign websocket' }); route.close(); }
  });
  page = await context.newPage(); page.setDefaultTimeout(30000);
  page.on('pageerror', error => pageErrors.push(rawError(error)));
  page.on('console', message => { if (['error', 'warning'].includes(message.type())) consoleErrors.push({ type: message.type(), text: message.text(), location: message.location() }); });
  page.on('requestfailed', request => requestFailures.push({ method: request.method(), url: safeNetworkUrl(request.url()), reason: request.failure()?.errorText }));
  page.on('response', response => { const url = new URL(response.url()); if (url.pathname.startsWith('/api/')) responses.push({ path: url.pathname, status: response.status(), method: response.request().method() }); });

  await stage('preflight actual registered project/worktree and installed manifests');
  const projects = await api('/api/projects');
  assert(Array.isArray(projects) && projects.some(project => project.id === projectId), 'Target project is not registered in this installed host');
  const worktrees = await api(`/api/projects/${projectId}/git/worktrees`);
  assert(worktrees.worktrees?.some(tree => samePath(tree.path, directory) && tree.exists !== false), 'Target directory is not an existing registered worktree of this project');
  const git = await api(`/api/projects/${projectId}/git/status?${new URLSearchParams({ directory })}`);
  assert(git.state === 'Ready' && samePath(git.worktreePath, directory), 'Target worktree is not actually readable/ready');
  const catalog = await api(`/api/plugin-catalog?${new URLSearchParams({ projectId })}`);
  const summary = catalog.plugins?.find(plugin => plugin.id === 'remarks');
  assert(summary?.available && (!summary.ownerProjectId || summary.ownerProjectId === projectId), 'Installed Remarks is unavailable for this project; do not auto-enable it');
  assert(summary.contributionSlots?.includes('worktree.tab'), 'Host must expose contributionSlots for installed dynamic discovery');
  const description = await api(`/api/plugin-catalog/remarks?${new URLSearchParams({ projectId })}`);
  assert(description.available && description.version === expected.version, 'Installed Remarks version/availability does not match the prepared source manifest');
  const tab = description.contributions?.find(contribution => contribution.slot === 'worktree.tab' && contribution.element === 'tg-remarks');
  assert(tab?.aliases?.includes('comments') && tab.title, 'Installed manifest must declare a named dynamic tab with the comments alias');
  const entry = new URL(tab.entry, base);
  assert(entry.origin === base.origin && entry.pathname.startsWith('/api/plugins/remarks/assets/'), 'Installed Remarks entry must be served from its own actual host assets');
  facts.observedVersion = description.version; facts.canonicalTab = `plugin:remarks:${tab.element}`; facts.alias = 'comments';
  facts.catalogSources = catalog.plugins.filter(plugin => plugin.contributionSlots?.includes('worktree.remarks')).map(plugin => ({ id: plugin.id, version: plugin.version,
    available: plugin.available, ownerProjectId: plugin.ownerProjectId ?? null }));
  for (const plugin of facts.catalogSources.filter(plugin => plugin.available)) {
    const detail = await api(`/api/plugin-catalog/${encodeURIComponent(plugin.id)}?${new URLSearchParams({ projectId })}`);
    assert(detail.available && (!detail.ownerProjectId || detail.ownerProjectId === projectId), 'Source availability/ownership changed during preflight');
    assert(detail.contributions?.some(contribution => contribution.slot === 'worktree.remarks'), 'Source summary must correspond to an actual public UI declaration');
  }

  await stage('resolve real comments alias and settle primary reads (maximum 90 seconds)');
  await page.goto(urlFor('comments'), { waitUntil: 'commit' });
  let state = await settled(); await assertTarget();
  facts.initialSourceStates = state.sources;
  const nav = page.getByRole('navigation', { name: 'Разделы рабочей копии', exact: true }).getByRole('button', { name: tab.title, exact: true });
  assert.equal(await nav.getAttribute('aria-pressed'), 'true', 'Generic declared alias must select the installed plugin tab');
  savedRootFont = await page.evaluate(() => document.documentElement.style.fontSize);
  savedView = await widget().evaluate(root => ({ filter: root.filter, showLocal: root.showLocal }));
  facts.initialView = savedView;
  await widget().evaluate(root => root.scrollIntoView({ block: 'start' })); await capture('installed-top-wide');

  await stage('exercise view-only filters and retain existing source-owned inputs');
  const before = await inventory();
  const filter = widget().getByRole('combobox', { name: 'Фильтр замечаний', exact: true });
  const toggle = widget().getByRole('checkbox', { name: 'Показывать локальные', exact: true });
  for (const value of ['open', 'closed', 'all']) { await filter.selectOption(value); await checkFilter(); await checkRetained(); }
  await toggle.setChecked(!savedView.showLocal); await checkFilter(); await checkRetained();
  await toggle.setChecked(savedView.showLocal); await filter.selectOption(savedView.filter); await checkFilter();
  facts.filterRetention = await checkRetained(); facts.untouchedSourceFieldCount = before.untouchedFieldCount;
  facts.pendingProfileFieldsNotUsedAsReadBarrier = before.pendingProfileFieldCount;

  await stage('observe natural background reads without clicking refresh or sending source commands');
  const initialTime = await widget().evaluate(root => ({ catalog: root.discovery.updatedAt, sources: [...root.sources.values()].map(source => [source.id, source.snapshot?.updatedAt]) }));
  await page.waitForFunction(initial => {
    const root = document.querySelector('tg-remarks');
    return !!root && (root.discovery?.updatedAt !== initial.catalog || [...root.sources.values()].some(source => {
      const old = initial.sources.find(([id]) => id === source.id)?.[1]; return old && source.snapshot?.updatedAt !== old;
    }));
  }, initialTime, { timeout: 30000 });
  state = await settled(); facts.backgroundRetention = await checkRetained();
  facts.backgroundRefresh = await widget().evaluate((root, initial) => ({ catalogReadObserved: root.discovery.updatedAt !== initial.catalog,
    sourceReadObserved: [...root.sources.values()].some(source => { const old = initial.sources.find(([id]) => id === source.id)?.[1]; return !!old && source.snapshot?.updatedAt !== old; }) }), initialTime);

  await stage('inspect actual full original comments and source-owned panels without editing');
  await filter.selectOption('all'); await toggle.setChecked(true); await checkFilter();
  const allCards = widget().locator('tg-remarks-card:visible'), count = await allCards.count();
  facts.cardProof = count > 0; facts.actualPresentedCardCount = count;
  for (let index = 0; index < count; index++) {
    const card = allCards.nth(index);
    // Raw strings are transient assertions only, never result/metadata fields.
    const inspection = await card.evaluate(card => {
      const { item, connection } = card.row, source = connection.element.readRemarks();
      const projected = source.items.find(row => row.key === item.key), shadow = card.shadowRoot, body = shadow.querySelector('.comment-text');
      const answer = shadow.querySelector('.remark-answer-column'), actions = shadow.querySelector('.remark-actionbar');
      const panels = [...card.panels].filter(Boolean), actionsPanel = actions?.firstElementChild;
      return { original: item.text, projected: projected?.text, rendered: body?.textContent, format: item.format, scopeMatches: source.scope.projectId === connection.scope.projectId && source.scope.directory === connection.scope.directory && source.scope.epoch === connection.scope.epoch,
        split: connection.splitPresentation, panelsOwned: panels.every(panel => connection.panels.has(panel) && panel.isConnected && shadow.contains(panel)), panelCount: panels.length,
        hasAnswer: !!answer?.firstElementChild, hasActions: !connection.splitPresentation || !!actions?.firstElementChild,
        hasSourceActions: !connection.splitPresentation || !!((actionsPanel?.shadowRoot ?? actionsPanel)?.querySelector('button,a,textarea,input,select')),
        localStatus: shadow.querySelector('.local-status-label')?.textContent, closed: item.closedLocally,
        authorExact: shadow.querySelector('.comment-author-name')?.textContent === (item.author?.trim() ? item.author : 'Автор не указан'),
        metadataLeft: ['.remark-heading', '.remark-file-heading', '.remark-badges'].every(selector => shadow.querySelector('.remark-source-column')?.contains(shadow.querySelector(selector))),
        authorWithBody: shadow.querySelector('.comment-content')?.contains(body) && !!shadow.querySelector('.comment-content > .comment-note-heading .comment-author-name'),
        authorBeforeBody: !!(shadow.querySelector('.comment-author-name')?.compareDocumentPosition(body) & Node.DOCUMENT_POSITION_FOLLOWING),
        fileExact: shadow.querySelector('.remark-file')?.textContent === (item.code?.path || item.path || 'Общее обсуждение · без привязки к файлу'),
        statusExact: shadow.querySelector('.remark-status > span:last-child')?.textContent === item.status.label,
        externalStatusExact: !item.externalStatus || shadow.querySelector('.external-status > span:last-child')?.textContent === item.externalStatus,
        tagsWithComment: shadow.querySelector('.comment-block')?.contains(shadow.querySelector('.remark-badges')),
        codeExact: item.code?.state !== 'ready' || shadow.querySelector('tg-remarks-code')?.code?.text === item.code.text,
        readOnly: body ? getComputedStyle(body).textOverflow !== 'ellipsis' && !['1', '2', '3'].includes(getComputedStyle(body).webkitLineClamp) : false };
    });
    assert(inspection.scopeMatches && inspection.original === inspection.projected && inspection.codeExact, 'Card must retain the whole exact source projection and original code in the same scope');
    assert(inspection.authorExact && inspection.authorWithBody && inspection.authorBeforeBody && inspection.metadataLeft && inspection.fileExact,
      'Installed original author must be attached directly above the comment body, with file/code and status tags in its left column');
    assert(inspection.statusExact && inspection.externalStatusExact && inspection.tagsWithComment, 'Source status and external/local closure remain distinct tags inside the original comment');
    assert(inspection.hasAnswer && inspection.hasActions && inspection.panelsOwned && inspection.panelCount === (inspection.split ? 2 : 1), 'Real source-owned answer/actions panels must remain mounted and owned');
    assert(inspection.hasSourceActions, 'Split cards must expose actual source-owned action controls, not a placeholder');
    assert(inspection.readOnly && inspection.localStatus === (inspection.closed ? 'У нас: закрыто' : 'У нас: открыто'), 'Local closure and full original content must be visible without truncation');
    if (inspection.format === 'plain') assert(inspection.original === inspection.rendered, 'Full plain comment text differs from its visible source card');
    else assert(markdownText(marked.lexer(inspection.original), base.origin).replace(/\s/g, '') === inspection.rendered.replace(/\s/g, ''), 'Full rendered Markdown text differs from the safe source renderer contract');
    facts.inspectedCards++;
  }
  if (count) { await allCards.first().scrollIntoViewIfNeeded(); await capture('installed-card-wide'); }
  else facts.cardLimitation = 'No stored/presented remarks were available. Empty/no-op UI is not card, answer or action proof.';
  const codeCard = allCards.filter({ has: page.locator('tg-remarks-code') }).first();
  const hasCodeCard = await codeCard.count() > 0;
  if (hasCodeCard) { await codeCard.scrollIntoViewIfNeeded(); await capture('installed-code-comment-wide'); }
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 700, height: 950 } });
  await page.waitForFunction(() => innerWidth < 760);
  if (count) await allCards.first().scrollIntoViewIfNeeded();
  await capture(count ? 'installed-card-narrow' : 'installed-empty-narrow');
  if (hasCodeCard) { await codeCard.scrollIntoViewIfNeeded(); await capture('installed-code-comment-narrow'); }
  if (options['minimal-composer']) {
    await widget().locator('tg-local-remark-panel .chat-composer').first().scrollIntoViewIfNeeded();
    await capture('installed-composer-narrow');
  }
  await page.evaluate(() => { document.documentElement.style.fontSize = '125%'; });
  if (count) await allCards.first().scrollIntoViewIfNeeded();
  await capture(count ? 'installed-card-narrow-125' : 'installed-empty-narrow-125', 1.25);
  if (hasCodeCard) { await codeCard.scrollIntoViewIfNeeded(); await capture('installed-code-comment-narrow-125', 1.25); }
  if (options['minimal-composer']) {
    await widget().locator('tg-local-remark-panel .chat-composer').first().scrollIntoViewIfNeeded();
    await capture('installed-composer-narrow-125', 1.25);
  }
  await page.evaluate(value => { document.documentElement.style.fontSize = value; }, savedRootFont);
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });

  await stage('verify the actual generic canonical route and restore original local view choices');
  const clipboardAttemptsBeforeNavigation = await page.evaluate(() => globalThis.__installedRemarks.clipboardAttempts);
  await page.goto(urlFor(facts.canonicalTab), { waitUntil: 'commit' });
  state = await settled(); await assertTarget();
  assert.equal(await nav.getAttribute('aria-pressed'), 'true');
  await widget().getByRole('combobox', { name: 'Фильтр замечаний', exact: true }).selectOption(savedView.filter);
  await widget().getByRole('checkbox', { name: 'Показывать локальные', exact: true }).setChecked(savedView.showLocal);
  assert.deepEqual(await widget().evaluate(root => ({ filter: root.filter, showLocal: root.showLocal })), savedView);
  await checkFilter(); await widget().evaluate(root => root.scrollIntoView({ block: 'start' }));
  state = await capture('installed-final-wide');
  const finalCodeCard = widget().locator('tg-remarks-card:visible').filter({ has: page.locator('tg-remarks-code') }).first();
  if (await finalCodeCard.count()) { await finalCodeCard.scrollIntoViewIfNeeded(); await capture('installed-code-comment-final-wide'); }
  const focusedComment = pageUrl.searchParams.get('commentId');
  if (focusedComment) {
    assert(/^[0-9a-f-]{36}$/i.test(focusedComment), 'Addressed final capture requires an exact comment UUID');
    const targetArticle = widget().locator(`article[data-comment-id="${focusedComment}"]`);
    assert.equal(await targetArticle.count(), 1, 'Addressed original comment must have exactly one actual card');
    await targetArticle.evaluate(node => node.scrollIntoView({ block: 'start' }));
    await capture('installed-target-card-wide'); facts.addressedOriginalCardConfirmed = true;
    if (options['minimal-composer']) {
      const composer = targetArticle.locator('.chat-composer');
      assert.equal(await composer.count(), 1, 'Addressed capture must contain the real local composer');
      await composer.screenshot({ path: resolve(output, 'installed-minimal-composer.png') });
      facts.minimalComposerScreenshot = 'installed-minimal-composer.png';
    }
  }
  facts.sourceStates = state.sources; facts.canonicalRouteConfirmed = true; facts.aliasConfirmed = true; facts.finalPrimarySettled = state.settled;
  facts.clipboardAttempts = clipboardAttemptsBeforeNavigation + await page.evaluate(() => globalThis.__installedRemarks.clipboardAttempts);
  facts.loadedModuleResponses = responses.filter(response => response.path.includes('/assets/') && response.method === 'GET' && [200, 304].includes(response.status));
  facts.unverified = ['Production write/reply/analysis/accept/reject/permissions/disable/re-enable/recovery actions were not invoked.',
    'No paid native model call or plugin installation/update was performed.', 'Source pagination is reported, not loaded by a production action.',
    ...(facts.backgroundRefresh.sourceReadObserved ? [] : ['Only the natural catalog refresh was observed; no source data refresh was forced.'])];
  assert.equal(blockedWrites.length, 0, 'Installed UI attempted forbidden API writes during read-only acceptance; see blockedRequests/failure artifacts');
  assert.equal(blockedRequests.length, 0, 'Installed UI attempted foreign/unsupported network requests');
  assert.equal(facts.clipboardAttempts, 0, 'No system clipboard operation should be attempted');
  assert.equal(pageErrors.length, 0, 'Installed page emitted JavaScript errors');
  const partial = state.hasError || !facts.cardProof;
  await save('result.json', { ...facts, passed: !partial, status: state.hasError ? 'partial-source-error' : !facts.cardProof ? 'partial-no-card-proof' : 'passed-read-only',
    screenshots, stages, blockedWrites, allowedEvidenceReads, blockedRequests, pageErrorCount: pageErrors.length });
  if (partial) {
    await failureArtifacts(new Error(state.hasError ? 'Source error is not an empty successful read; installed acceptance is partial.' : 'No actual cards were available; installed acceptance has no card proof.'));
    process.exitCode = 2;
    console.log('PARTIAL installed read-only Remarks acceptance; inspect local artifacts: ' + output);
  } else console.log('PASS installed read-only Remarks acceptance (no production mutations). Inspect selected screenshots before sharing: ' + output);
} catch (error) {
  originalError = error;
  try { await save('result.json', { ...facts, passed: false, status: 'failed', failedPhase: phase, screenshots, stages, blockedWrites, blockedRequests, pageErrorCount: pageErrors.length }); await failureArtifacts(error); }
  catch (captureError) { console.error('Secondary installed diagnostic failure:', captureError); }
  throw error;
} finally {
  // Best-effort restoration is view-only; never trigger source/profile commands.
  if (page && !page.isClosed() && savedView) {
    try {
      const live = widget();
      if (await live.count()) { await live.getByRole('combobox', { name: 'Фильтр замечаний', exact: true }).selectOption(savedView.filter, { timeout: 2000 }); await live.getByRole('checkbox', { name: 'Показывать локальные', exact: true }).setChecked(savedView.showLocal, { timeout: 2000 }); }
      if (savedRootFont !== null) await page.evaluate(value => { document.documentElement.style.fontSize = value; }, savedRootFont);
    } catch (error) { console.error('View-only restoration could not finish:', error.message); }
  }
  if (browser) { try { await browser.close(); } catch (error) { if (originalError) console.error('Secondary Chrome cleanup failure:', error.message); else throw error; } }
}
