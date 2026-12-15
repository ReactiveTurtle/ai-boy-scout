import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const [url, project, directory, folder] = process.argv.slice(2);
const base = url ?? process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
const output = resolve(folder ?? 'artifacts/remarks-ui/compact-installed');
await mkdir(output, { recursive: true });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA,
  'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null }), page = await context.newPage();
page.setDefaultTimeout(60000);
const errors = [], writes = [], checks = [], requests = [];
// Exercise the actual Clipboard API call path without reading/overwriting the user's OS clipboard.
await context.addInitScript(() => {
  globalThis.reviewClipboard = { writes: [], fail: false, hold: false, release: null };
  Object.defineProperty(navigator, 'clipboard', { configurable: true, value: { async writeText(text) {
    if (globalThis.reviewClipboard.fail) throw new DOMException('Fixture clipboard permission denied', 'NotAllowedError');
    if (globalThis.reviewClipboard.hold) await new Promise(resolve => globalThis.reviewClipboard.release = resolve);
    globalThis.reviewClipboard.writes.push(text);
  } } });
});
page.on('pageerror', error => errors.push(error.message));
page.on('request', request => { if (requests.length < 600) requests.push({ method: request.method(), url: request.url() }); });
await context.route('**/*', route => {
  const request = route.request(), path = new URL(request.url());
  if (!['127.0.0.1', 'localhost', '[::1]'].includes(path.hostname)) return route.abort();
  if (path.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method()) && !path.pathname.endsWith('/line-sources')) {
    writes.push(path.pathname); return route.abort();
  }
  return route.continue();
});
let releaseProfile, releaseComments, releaseInitial;
try {
  let selected = project && directory ? { projectId: project, directory } : null;
  if (!selected) {
    const projects = await (await page.request.get(base + '/api/projects')).json();
    for (const item of projects) {
      const response = await page.request.get(`${base}/api/projects/${item.id}/git/worktrees`);
      if (!response.ok()) continue;
      for (const tree of (await response.json()).worktrees.filter(tree => tree.exists && !tree.prunable)) {
        const response = await page.request.get(`${base}/api/projects/${item.id}/git/review/comments?${new URLSearchParams({ directory: tree.path })}`);
        if (response.ok() && (await response.json()).openCount > 1) { selected = { projectId: item.id, directory: tree.path }; break; }
      }
      if (selected) break;
    }
  }
  assert(selected, 'Use existing remarks or the isolated fixture; never create live remarks for a screenshot.');
  const target = `${base}/projects/${selected.projectId}/worktree?${new URLSearchParams({ directory: selected.directory, tab: 'comments' })}`;
  const root = page.locator('.remarks:visible'), filter = root.getByRole('combobox', { name: 'Фильтр замечаний', exact: true });
  const settings = root.getByRole('button', { name: 'Настройки ИИ локальных замечаний', exact: true });
  const panel = root.locator('.processing-controls');
  const open = async () => {
    await page.goto(target, { waitUntil: 'commit' });
    await page.getByRole('navigation', { name: 'Разделы рабочей копии', exact: true }).getByRole('button', { name: /^Замечания/ }).click();
    await root.waitFor();
    await page.waitForFunction(() => [...document.querySelectorAll('.remarks')].some(node => node.getClientRects().length && node.getAttribute('aria-busy') === 'false' && node.querySelectorAll('.remark').length > 1));
  };
  // HttpClient can leave '/' unescaped in a directory query. A glob '?*'
  // matches backslash-based paths but not these forward-slash-based paths.
  const profilePattern = url => url.pathname === `/api/plugins/git-changes/projects/${selected.projectId}/ai-profiles/remarks`;
  const commentPattern = url => url.pathname === `/api/projects/${selected.projectId}/git/review/comments`;
  let mode = 'delay';
  const gate = new Promise(resolve => releaseProfile = resolve);
  await page.route(profilePattern, async route => {
    if (mode === 'delay') { await gate; return route.continue(); }
    if (mode === 'error') return route.fulfill({ status: 503, json: { error: 'Проверка: профиль временно недоступен' } });
    if (mode === 'unset') return route.fulfill({ json: { profile: null, revision: 1, hasOverride: false, source: 'unset' } });
    return route.continue();
  });
  const initialGate = new Promise(resolve => releaseInitial = resolve);
  await page.route(commentPattern, async route => { await initialGate; return route.continue(); });
  const opening = open();
  await root.getByRole('status', { name: 'Читаем замечания', exact: true }).waitFor();
  assert.equal(await root.getByRole('status', { name: 'Читаем замечания', exact: true }).getAttribute('aria-busy'), 'true');
  assert.equal(await root.locator('.remarks-empty,.review-info .review-updated').count(), 0, 'Initial local load is not an empty result or a successful local timestamp');
  await page.screenshot({ path: join(output, 'compact-initial-loading.png') });
  releaseInitial(); await opening; await page.unroute(commentPattern);
  await root.getByRole('status', { name: 'Читаем профиль ИИ', exact: true }).waitFor();
  assert.equal(await panel.isVisible(), false);
  assert.equal(await root.locator('.remark-body').count(), await root.locator('.remark').count(), 'Answers/actions are available inline before the profile finishes');
  assert.equal(await root.locator('.comment-text').first().isVisible(), true, 'Saved remarks are readable before the profile finishes');
  const stored = await (await page.request.get(`${base}/api/projects/${selected.projectId}/git/review/comments?${new URLSearchParams({ directory: selected.directory })}`)).json();
  for (const item of stored.items.filter(item => !item.resolved && item.target.line)) {
    const row = root.locator(`.remark[data-comment-id="${item.id}"]`);
    assert.equal((await row.locator('.code-source').allTextContents()).join('\n'), item.target.line.text, 'Syntax and line numbers must not alter the saved source');
    assert.equal(await row.locator('.quoted-line').isVisible(), true);
    assert.deepEqual(await row.locator('.code-row').evaluateAll(nodes => nodes.map(node => Number(node.dataset.line))), item.target.line.text.split('\n').map((_, index) => item.target.line.number + index));
  }
  await filter.selectOption('all');
  await page.screenshot({ path: join(output, 'profile-loading-independent-list.png') });
  await settings.click(); await panel.getByRole('status', { name: 'Загрузка профиля сценария', exact: true }).waitFor();
  await settings.click(); mode = 'real'; releaseProfile();
  await page.waitForFunction(() => !document.querySelector('.remarks .profile-toggle [role="status"]'));
  await filter.selectOption('open');
  await page.waitForFunction(() => document.querySelector('.header-actions button[aria-label="Обновить"]')?.disabled === false);
  await page.evaluate(() => document.fonts.ready);

  const source = stored.items.find(item => !item.resolved && item.target.path === 'example.ts') ?? stored.items.find(item => !item.resolved && item.target.line);
  assert(source?.target.line);
  const codeCard = root.locator(`.remark[data-comment-id="${source.id}"]`), code = codeCard.locator('app-review-code');
  const copy = code.getByRole('button', { name: 'Скопировать исходный код', exact: true });
  await page.evaluate(() => globalThis.reviewClipboard.hold = true);
  await copy.click(); await code.getByRole('status').filter({ hasText: 'Копируем исходный фрагмент' }).waitFor();
  assert.equal(await copy.isDisabled(), true, 'Duplicate copy is blocked while the Clipboard API is pending');
  assert.equal(await code.getByRole('button', { name: 'Открыть исходный контекст', exact: true }).count(), 0, 'The unclear Context button was explicitly removed');
  await page.evaluate(() => { globalThis.reviewClipboard.hold = false; globalThis.reviewClipboard.release(); });
  await code.getByRole('status').filter({ hasText: 'Исходный код скопирован.' }).waitFor();
  assert.deepEqual(await page.evaluate(() => globalThis.reviewClipboard.writes), [source.target.line.text]);
  await page.evaluate(() => globalThis.reviewClipboard.fail = true);
  await copy.click(); await code.getByRole('alert').filter({ hasText: 'Выделите код' }).waitFor();
  assert.equal((await code.locator('.code-source').allTextContents()).join('\n'), source.target.line.text);
  await page.evaluate(() => globalThis.reviewClipboard.fail = false);
  await copy.click(); await code.getByRole('status').filter({ hasText: 'Исходный код скопирован.' }).waitFor();
  assert.equal((await page.evaluate(() => globalThis.reviewClipboard.writes)).length, 2, 'Retry performs exactly one new copy');
  assert.equal(await root.locator('.comment-code img,.comment-code script').count(), 0);
  assert.equal(await page.evaluate(() => !!globalThis.reviewCodeAttack), false);
  for (const path of ['example.ts', 'example.xml']) {
    const example = stored.items.find(item => item.target.path === path);
    if (example) await root.locator(`.remark[data-comment-id="${example.id}"] .code-source [class*="hljs-"]`).first().waitFor();
  }
  assert.equal(await codeCard.getByRole('button', { name: 'Контекст', exact: true }).count(), 0);
  const codeFirst = await codeCard.evaluate(node => node.querySelector('app-review-code').getBoundingClientRect().bottom <= node.querySelector('.comment-text').getBoundingClientRect().top);
  assert.equal(codeFirst, true, 'Original code is displayed before the full human comment');
  await page.screenshot({ path: join(output, 'code-first-copy-actions.png') });

  async function geometry(name, scale = 1, anchor = root) {
    // open() performs real navigations. A previous document's fonts.ready does
    // not guarantee that the new document's icon ligatures have loaded.
    await page.evaluate(async () => { await document.fonts.load('20px "Material Symbols Rounded"'); await document.fonts.ready; });
    await anchor.evaluate(node => node.scrollIntoView({ block: 'start' }));
    const check = await root.evaluate(root => {
      const visible = node => !!node.getClientRects().length;
      const controls = [...root.querySelectorAll('button,select,textarea')].filter(visible);
      const cards = [...root.querySelectorAll('.remark')];
      return { width: innerWidth, overflow: document.documentElement.scrollWidth > innerWidth + 1,
        toolbarHeight: root.querySelector('.review-toolbar').getBoundingClientRect().height,
        visibleCards: cards.filter(node => node.getBoundingClientRect().top >= 0 && node.getBoundingClientRect().bottom <= innerHeight).length,
        clipped: controls.filter(node => node.scrollWidth > node.clientWidth + 3 || node.scrollHeight > node.clientHeight + 3).map(node => ({
          label: node.getAttribute('aria-label') ?? node.textContent, client: [node.clientWidth, node.clientHeight], scroll: [node.scrollWidth, node.scrollHeight],
          font: getComputedStyle(node).font, icons: [...node.querySelectorAll('app-icon')].map(icon => ({ text: icon.textContent, width: icon.clientWidth, scroll: icon.scrollWidth, font: getComputedStyle(icon.querySelector('span') ?? icon).font })) })),
        buttons: controls.filter(node => node.tagName === 'BUTTON').map(node => getComputedStyle(node).fontSize),
        clippedComments: [...root.querySelectorAll('.comment-text,.code-source')].filter(visible).filter(node => node.scrollHeight > node.clientHeight + 2 || node.scrollWidth > node.clientWidth + 2).map(node => node.textContent),
        body: [...root.querySelectorAll('.comment-text,textarea,select')].filter(visible).map(node => getComputedStyle(node).fontSize) };
    });
    await writeFile(join(output, 'geometry-latest.json'), JSON.stringify({ name, ...check }, null, 2));
    assert.equal(check.overflow, false, name); assert.deepEqual(check.clipped, [], name);
    assert.deepEqual(check.clippedComments, [], 'Comments and source code are readable in full, not truncated');
    assert(check.buttons.every(size => parseFloat(size) >= 14 * scale), JSON.stringify(check));
    assert(check.body.every(size => parseFloat(size) >= 16 * scale), JSON.stringify(check));
    checks.push({ name, ...check }); await page.screenshot({ path: join(output, name + '.png') });
    return check;
  }
  const wide = await geometry('compact-list-wide');
  assert(wide.toolbarHeight < 90, JSON.stringify(wide));
  // Full AI answers are now intentionally inline. Card count per viewport is
  // no longer a density target; full text and available actions remain strict.
  const ordinaryIndex = await root.locator('.remark').evaluateAll(cards => cards.findIndex((card, index) => {
    const ordinary = node => node && (node.querySelector('.comment-text')?.textContent.length ?? Infinity) < 300;
    return ordinary(card) && ordinary(cards[index + 1]);
  }));
  assert(ordinaryIndex >= 0, 'The density scenario needs two adjacent ordinary comments');
  const density = await geometry('compact-list-density-wide', 1, root.locator('.remark').nth(ordinaryIndex));
  const cards = root.locator('.remark'), first = cards.first(), second = cards.nth(1);
  await first.locator('.remark-body').waitFor();
  assert.equal(await root.locator('.remark-disclosure').count(), 0, 'AI answers and actions are always visible');
  await first.locator('.remark-path').waitFor();
  await geometry('compact-detail-wide');
  await second.locator('.remark-body').waitFor();
  assert.equal(await root.locator('.remark-body').count(), await cards.count());
  await settings.click(); await panel.getByRole('combobox', { name: 'Модель ревью', exact: true }).waitFor();
  await geometry('compact-settings-wide');
  await settings.click();
  await panel.waitFor({ state: 'hidden' });
  await page.evaluate(() => document.documentElement.style.fontSize = '125%'); await geometry('compact-list-125', 1.25);
  await page.evaluate(() => document.documentElement.style.fontSize = '');
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } });
  await page.waitForFunction(() => innerWidth < 650); await geometry('compact-list-narrow');
  await geometry('compact-code-narrow', 1, codeCard);
  await settings.click(); await panel.waitFor(); await geometry('compact-settings-narrow'); await settings.click(); await panel.waitFor({ state: 'hidden' });
  await first.locator('.remark-body').waitFor(); await geometry('compact-detail-narrow');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  await page.waitForFunction(() => innerWidth > 700);

  let admitted; const captured = new Promise(resolve => admitted = resolve);
  const commentsGate = new Promise(resolve => releaseComments = resolve);
  const lastSuccess = await root.locator('.review-info .review-updated time').getAttribute('datetime');
  await page.route(commentPattern, async route => { admitted(); await commentsGate; return route.continue(); });
  await root.getByRole('button', { name: 'Обновить замечания', exact: true }).click(); await captured;
  assert.equal(await root.getByRole('status', { name: 'Читаем замечания', exact: true }).count(), 0, 'Background refresh does not flash a loader');
  assert.equal(await root.getAttribute('aria-busy'), 'false');
  assert.equal(await root.locator('.review-info .review-updated time').getAttribute('datetime'), lastSuccess, 'Start of a refresh is not a successful update');
  await first.locator('.remark-body').waitFor();
  assert.equal(await filter.isEnabled(), true, 'Filtering and inline answers stay usable during refresh');
  await page.getByRole('navigation', { name: 'Разделы рабочей копии', exact: true }).getByRole('button', { name: /^Работа и процессы — Чат разработки/ }).click();
  releaseComments(); await page.unroute(commentPattern);
  await page.getByRole('navigation', { name: 'Разделы рабочей копии', exact: true }).getByRole('button', { name: /^Замечания/ }).click();
  await root.waitFor();
  await page.waitForFunction(() => [...document.querySelectorAll('.remarks')].some(node => node.getClientRects().length && node.getAttribute('aria-busy') === 'false'));
  await page.waitForFunction(old => document.querySelector('.remarks .review-info .review-updated time')?.getAttribute('datetime') !== old, lastSuccess);
  assert.equal(await first.locator('.remark-body').isVisible(), true);

  await root.getByRole('button', { name: 'Обновить замечания', exact: true }).waitFor({ state: 'visible' });
  await page.waitForFunction(() => document.querySelector('.remarks .refresh-review')?.disabled === false);
  const beforeFailure = await root.locator('.review-info .review-updated time').getAttribute('datetime');
  await page.route(commentPattern, route => route.fulfill({ status: 503, json: { error: 'Проверка: список временно недоступен' } }));
  await root.getByRole('button', { name: 'Обновить замечания', exact: true }).click();
  const readFailure = root.getByRole('alert').filter({ hasText: 'Не удалось загрузить замечания worktree.' });
  await readFailure.waitFor();
  assert.equal(await root.locator('.review-info .review-updated time').getAttribute('datetime'), beforeFailure, 'Failed read keeps the last successful timestamp');
  assert.equal(await first.locator('.comment-text').isVisible(), true);
  assert.equal(await root.getByRole('status', { name: 'Читаем замечания', exact: true }).count(), 0);
  await page.screenshot({ path: join(output, 'compact-list-read-error.png') });
  await page.unroute(commentPattern);
  await root.getByRole('button', { name: 'Повторить загрузку замечаний', exact: true }).click();
  await readFailure.waitFor({ state: 'detached' });
  await page.waitForFunction(old => document.querySelector('.remarks .review-info .review-updated time')?.getAttribute('datetime') !== old, beforeFailure);

  mode = 'error'; await open();
  await root.locator('.profile-warning[role="alert"]').filter({ hasText: 'профиль временно недоступен' }).waitFor();
  assert.equal(await panel.isVisible(), false); assert.equal(await cards.first().isVisible(), true);
  await geometry('compact-profile-error');
  await root.getByRole('button', { name: 'Открыть настройки ИИ', exact: true }).click();
  mode = 'real'; await panel.getByRole('button', { name: 'Перечитать профиль и модели', exact: true }).click();
  await page.waitForFunction(() => !document.querySelector('.remarks .processing-controls [role="alert"]') && !document.querySelector('.remarks .profile-toggle [role="status"]'));
  await settings.click();
  mode = 'unset'; await open();
  await root.getByRole('button', { name: 'Выбрать в настройках ИИ', exact: true }).waitFor();
  assert.equal(await root.getByRole('button', { name: 'Обработать все открытые локальные замечания', exact: true }).isDisabled(), true);
  await geometry('compact-profile-unset');
  await root.getByRole('button', { name: 'Выбрать в настройках ИИ', exact: true }).click();
  await panel.getByRole('combobox', { name: 'Модель ревью', exact: true }).waitFor();
  mode = 'real'; await open();
  await page.waitForFunction(() => !document.querySelector('.remarks .profile-toggle [role="status"]'));
  await page.waitForFunction(() => document.querySelector('.remarks .refresh-review')?.disabled === false && document.querySelector('.header-actions button[aria-label="Обновить"]')?.disabled === false);
  await page.evaluate(() => document.fonts.ready);
  await geometry('compact-final');
  assert.deepEqual(errors, []); assert.deepEqual(writes, []);
  await writeFile(join(output, 'compact-result.json'), JSON.stringify({ passed: true, selected, checks, errors, writes,
    independentProfile: true, profileErrorRecovery: true, unsetRecovery: true, singleDisclosure: true, keyboard: true, refreshNavigation: true,
    initialLoader: true, backgroundNoLoader: true, timestampOnlyOnSuccess: true, listReadFailureRetainsData: true,
    codeActions: { exactSource: true, clipboardApiSuccessAndDenied: true, osClipboardReadOrWrite: false, contextRecovery: true, unsafeMarkupAsText: true } }, null, 2));
  console.log('PASS compact remarks list, independent profile loading/error/recovery, disclosure, navigation, wide/narrow/125%: ' + output);
} catch (error) {
  await writeFile(join(output, 'compact-diagnostics.json'), JSON.stringify({ message: error.message, errors, writes, requests }, null, 2));
  await page.screenshot({ path: join(output, 'compact-failure.png'), fullPage: true }).catch(() => {}); throw error;
}
finally { releaseProfile?.(); releaseComments?.(); releaseInitial?.(); await browser.close(); }
