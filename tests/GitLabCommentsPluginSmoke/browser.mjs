import assert from 'node:assert/strict';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const installed = process.argv.includes('--installed');
const [base, projectId, folder] = installed ? [process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207', '', 'artifacts/gitlab-comments/installed'] : process.argv.slice(2);
const output = resolve(folder); await mkdir(output, { recursive: true });
const installedTarget = installed ? JSON.parse(await readFile(join(output, 'target.json'), 'utf8').catch(error => { if (error.code === 'ENOENT') return '{}'; throw error; })) : {};
if (!installed) assert(output.includes(join('artifacts', 'gitlab-comments')), 'Mutations are fixture-only');
if (installed) await (await import('./installed-identity.mjs')).checkInstalledIdentity(base, output);
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null }); const page = await context.newPage(); page.setDefaultTimeout(30000);
const errors = [], writes = [], readOnlyPosts = [], checks = [], responses = []; page.on('pageerror', error => errors.push(error.message));
page.on('response', response => { const url = new URL(response.url()); if (url.pathname.startsWith('/api/')) responses.push({ path: url.pathname, status: response.status() }); });
let release; const delayed = new Promise(resolve => release = resolve); let delayedOnce = false;
await context.route('**/*', async route => {
  const request = route.request(), url = new URL(request.url());
  if (url.origin !== new URL(base).origin) return route.abort();
  if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) {
    // CommentLineSources.ReadAsync is a display-only read with a structured body:
    // no store/write/admission call. HTTP POST alone does not make it a mutation.
    if (installed && request.method() === 'POST' && /^\/api\/plugins\/git-changes\/projects\/[0-9a-f-]+\/line-sources$/i.test(url.pathname)) readOnlyPosts.push({ path: url.pathname, method: request.method() });
    else { writes.push({ path: url.pathname, method: request.method() }); if (installed) return route.abort(); }
  }
  if (!installed && !delayedOnce && request.method() === 'GET' && url.pathname.endsWith('/worktree')) { delayedOnce = true; await delayed; }
  return route.continue();
});
const widget = page.locator('tg-gitlab-comments');
const settled = () => page.waitForFunction(() => { const node = document.querySelector('tg-gitlab-comments'); return node && node.subscriptions !== null && !node.loading && !node.busy; });
async function geometry(name) {
  const measured = await widget.evaluate(node => {
    const elements = [...node.shadowRoot.querySelectorAll('*')], visible = elements.filter(element => element.getClientRects().length);
    return { overflow: document.documentElement.scrollWidth > innerWidth + 1,
      inputs: visible.filter(element => element.matches('input,select,textarea')).map(element => getComputedStyle(element).fontSize),
      buttons: visible.filter(element => element.matches('button')).map(element => getComputedStyle(element).fontSize),
      // A single-line editable URL scrolls horizontally by design; it is not a clipped label/button.
      clipped: visible.filter(element => element.matches('button,select,label') && element.scrollWidth > element.clientWidth + 3).map(element => element.getAttribute('aria-label') ?? element.textContent.trim()) };
  });
  assert.equal(measured.overflow, false, name); assert(measured.inputs.every(size => parseFloat(size) >= 16), name + ': inputs');
  assert(measured.buttons.every(size => parseFloat(size) >= 14), name + ': buttons'); assert.deepEqual(measured.clipped, [], name + ': clipped text');
  checks.push({ name, ...measured }); await page.screenshot({ path: join(output, name + '.png'), fullPage: installed });
}
try {
  let projectPage = '/';
  if (installed) {
    const projects = await (await page.request.get(base + '/api/projects')).json();
    let selected;
    for (const project of projects) {
      if ((process.env.TODOGRAPH_PROJECT_ID ?? installedTarget.projectId) && project.id !== (process.env.TODOGRAPH_PROJECT_ID ?? installedTarget.projectId)) continue;
      const catalog = await (await page.request.get(base + `/api/plugins/projects/${project.id}`)).json();
      if (catalog.plugins?.some(plugin => plugin.id === 'gitlab-comments' && plugin.enabled)) { selected = project; break; }
    }
    assert(selected, 'No project with enabled GitLab plugin; preferences must not be changed by installed smoke');
    projectPage = `/projects/${selected.id}`;
    await page.goto(base + projectPage);
    const create = page.locator('tg-worktree-create').getByRole('button', { name: 'Создать worktree', exact: true });
    const queue = page.locator('tg-worktree-removal-queue').getByRole('button', { name: 'Очередь удаления', exact: true });
    await create.waitFor(); await queue.waitFor();
    assert.equal(await widget.count(), 0, 'GitLab must not appear in project toolbar');
    const toolbar = page.locator('app-plugin-slot[slot="repository.toolbar"]');
    assert.equal(await toolbar.getByRole('button').count(), 2, 'Installed project toolbar must contain create and a single queue entry');
    const createBounds = await create.boundingBox(), queueBounds = await queue.boundingBox();
    assert(createBounds && queueBounds && createBounds.x + createBounds.width <= queueBounds.x + 2 && Math.abs(createBounds.y - queueBounds.y) < 5,
      'Installed toolbar actions must be horizontal at full window width');
    await page.screenshot({ path: join(output, 'installed-catalog-wide.png') });
    await queue.click();
    const queuePanel = page.locator('tg-worktree-removal-queue').getByRole('dialog', { name: 'Очередь удаления worktree', exact: true });
    await queuePanel.waitFor(); await queuePanel.getByRole('button', { name: 'Закрыть', exact: true }).click();
    checks.push({ name: 'installed compact catalogue: two horizontal actions, queue opens/closes without writes', passed: true });
    const response = await page.request.get(base + `/api/projects/${selected.id}/git/worktrees?details=true`); assert(response.ok());
    const listing = await response.json(), worktree = listing.worktrees.find(tree => tree.exists && !tree.prunable && (!installedTarget.directory || tree.path === installedTarget.directory));
    assert(worktree, 'No registered existing worktree for read-only installed verification');
    projectPage = `/projects/${selected.id}/worktree?${new URLSearchParams({ directory: worktree.path })}`;
  }
  await page.goto(base + projectPage);
  if (installed) assert.equal(await page.getByRole('link', { name: 'Комментарии GitLab', exact: true }).count(), 0, 'No separate main-menu link');
   if (installed) await page.getByRole('button', { name: 'GitLab review', exact: true }).click();
   await widget.getByRole('heading', { name: 'GitLab review', exact: true }).waitFor();
  if (!installed) {
    await widget.getByRole('status', { name: 'Загрузка обсуждений', exact: true }).waitFor();
    assert.equal(await widget.getByText('Собственный MR не подключён', { exact: true }).count(), 0, 'Pending state must not look empty');
    await page.screenshot({ path: join(output, 'loading.png') }); release();
  }
  await settled(); await geometry('wide');
  if (!installed) {
    const discussion = widget.getByRole('article', { name: 'Обсуждение d-1', exact: true });
    assert.equal(await page.evaluate(() => globalThis.injected), undefined, 'Untrusted GitLab content executed');
    assert.equal(await widget.locator('img').count(), 0, 'GitLab HTML was not rendered as text');
    const mark = discussion.getByRole('combobox', { name: 'Отметка d-1', exact: true });
    await mark.selectOption('Selected'); await settled(); assert.equal(await mark.inputValue(), 'Selected');
    await page.reload(); await settled(); assert.equal(await mark.inputValue(), 'Selected', 'Local mark lost on reload');
    await page.request.post(base + '/fixture/change');
    await widget.getByRole('button', { name: 'Обновить из GitLab', exact: true }).click(); await settled();
    await discussion.getByText('Есть изменения после отметки.', { exact: false }).waitFor();
    assert.equal(await mark.inputValue(), 'Selected', 'Sync silently rewrote a mark');
    await mark.selectOption('Done'); await settled(); assert.equal(await mark.inputValue(), 'Done');
    await discussion.getByText('Есть изменения после отметки.', { exact: false }).waitFor({ state: 'detached' });
    await widget.getByRole('combobox', { name: 'Редакция MR 7', exact: true }).selectOption('1');
    await widget.getByText('Исторический снимок от', { exact: false }).waitFor();
    await widget.getByRole('combobox', { name: 'Редакция MR 7', exact: true }).selectOption('');
    await page.request.post(base + '/fixture/fail');
    await widget.getByRole('button', { name: 'Обновить из GitLab', exact: true }).click(); await settled();
    await widget.getByRole('alert').filter({ hasText: 'GitLab HTTP 401' }).waitFor(); assert(await mark.isDisabled());
    assert(await discussion.isVisible(), 'An API failure erased the previous snapshot');
    await page.request.post(base + '/fixture/recover');
    await widget.getByRole('button', { name: 'Обновить из GitLab', exact: true }).click(); await settled(); assert(await mark.isEnabled());
    await widget.getByRole('button', { name: 'Изменить MR', exact: true }).click();
    const currentUrl = await widget.evaluate(node => node.worktree.subscription.url);
    await widget.getByRole('textbox', { name: 'URL merge request', exact: true }).fill(currentUrl);
    assert.match(await widget.getByRole('textbox', { name: 'URL merge request', exact: true }).inputValue(), /merge_requests\/7$/);
    const cdp = await context.newCDPSession(page); const { windowId } = await cdp.send('Browser.getWindowForTarget');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 540, height: 920 } });
    await page.waitForFunction(() => innerWidth < 650); await geometry('narrow');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
    await page.waitForFunction(() => innerWidth > 1000);
    await page.emulateMedia({ reducedMotion: 'reduce' });
    assert.equal(await widget.evaluate(node => {
      const element = document.createElement('div'); element.className = 'preloader'; node.shadowRoot.append(element);
      const animation = getComputedStyle(element, '::before').animationName; element.remove(); return animation;
    }), 'none');
    checks.push({ name: 'loading, persistence, safe text, marks, changed edition, history, error/recovery, worktree URL form, reduced motion', passed: true });
  } else {
    assert.equal(await page.getByRole('link', { name: 'Комментарии GitLab', exact: true }).count(), 0, 'Loaded main menu must not contain a separate GitLab entry');
    const panel = widget.getByRole('region', { name: 'GitLab review', exact: true });
    assert.equal(await page.locator('app-plugin-slot[slot="worktree.tab"] tg-gitlab-comments').count(), 1, 'Installed GitLab content must be hosted by its own tab');
    assert.equal(await page.locator('app-plugin-slot[slot="worktree.toolbar"] tg-gitlab-comments').count(), 0, 'Installed GitLab content must not stretch the toolbar');
    await page.getByRole('button', { name: /^Работа и процессы/ }).click();
    await panel.waitFor({ state: 'hidden' });
    await page.screenshot({ path: join(output, 'installed-chat-wide.png') });
    await page.getByRole('button', { name: 'GitLab review', exact: true }).click();
    await panel.waitFor();
    assert.deepEqual(writes, [], 'Installed verification must not mutate user data');
    const activeProjectId = await widget.evaluate(node => node.projectId);
    const status = await (await page.request.get(base + `/api/plugins/gitlab-comments/projects/${activeProjectId}/connection`)).json();
    if (!status.configured) await widget.getByRole('heading', { name: status.source === 'Disconnected' ? 'GitLab отключён для проекта' : 'Настройте доступ к GitLab', exact: true }).waitFor();
    if (status.canSave) {
      await widget.getByRole('button', { name: 'Настроить подключение', exact: true }).click();
      const form = widget.getByRole('form', { name: 'Настройка подключения GitLab', exact: true });
      assert.equal(await form.getByLabel('Личный токен read_api', { exact: true }).inputValue(), '', 'Installed form must not read back saved secret');
      await geometry('installed-settings-wide');
      const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
      await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
      await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 920 } });
      await page.waitForFunction(() => innerWidth < 650); await geometry('installed-settings-narrow');
      await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } }); await page.waitForFunction(() => innerWidth > 1000);
      await form.getByRole('button', { name: 'Отмена', exact: true }).click();
      assert.deepEqual(writes, [], 'Opening/cancelling installed connection editor must not save anything');
    }
    const ordering = await widget.evaluate(async node => {
      await node.updateComplete;
      const snapshot = node.subscriptions?.[0]?.snapshot;
      const articles = [...(node.shadowRoot.querySelector('.mr-section')?.querySelectorAll(':scope > article.discussion') ?? [])];
      if (!snapshot || !articles.length) return { checked: false, reason: 'No connected comments on this worktree' };
      const latest = new Map(snapshot.discussions.map(discussion => [discussion.id, discussion.notes.reduce((time, note) => Math.max(time, Date.parse(note.createdAt)), 0)]));
      const times = articles.map(article => latest.get(article.getAttribute('aria-label').slice('Обсуждение '.length)));
      const notes = articles.map(article => [...article.querySelectorAll('.thread-notes > .note .note-meta time')].map(time => Date.parse(time.dateTime)));
      const descending = values => values.every((value, index) => Number.isFinite(value) && (index === 0 || values[index - 1] >= value));
      const ascending = values => values.every((value, index) => Number.isFinite(value) && (index === 0 || values[index - 1] <= value));
      const authors = new Map(snapshot.discussions.flatMap(discussion => discussion.notes.map(note => [String(note.id), note.authorId])));
      const colors = new Map(); let avatarsConsistent = true, avatarsHashed = true;
      for (const article of articles) for (const note of article.querySelectorAll('.thread-notes > .note')) {
        const author = authors.get(note.getAttribute('aria-label').slice('Комментарий '.length)), avatar = note.querySelector('.note-avatar');
        const style = getComputedStyle(avatar), pair = style.backgroundColor + ':' + style.color;
        avatarsHashed &&= !!avatar.style.getPropertyValue('--avatar-bg') && !!avatar.style.getPropertyValue('--avatar-ink');
        if (colors.has(author) && colors.get(author) !== pair) avatarsConsistent = false;
        colors.set(author, pair);
      }
      const singleAiEntry = articles.every(article => [...article.querySelectorAll('button')].filter(button => button.textContent.includes('Разобрать с ИИ')).length === 1);
      return { checked: true, count: articles.length, expected: snapshot.discussions.length, discussionsNewestFirst: descending(times), notesOldestFirst: notes.every(ascending), avatarsHashed, avatarsConsistent, avatarAuthorCount: colors.size, singleAiEntry };
    });
    if (ordering.checked) {
      assert.equal(ordering.count, ordering.expected); assert(ordering.discussionsNewestFirst); assert(ordering.notesOldestFirst); assert(ordering.avatarsHashed); assert(ordering.avatarsConsistent); assert(ordering.singleAiEntry);
      await widget.getByRole('heading', { name: /^Обсуждения/ }).scrollIntoViewIfNeeded();
      await page.screenshot({ path: join(output, 'installed-discussions-wide.png') });
      const firstThread = widget.locator('.mr-section > article.discussion').first(), replyToggle = firstThread.getByRole('button', { name: 'Ответить', exact: true });
      // Fresh browser context: no draft is entered and no write/model launch is attempted.
      const canCollapse = await replyToggle.getAttribute('aria-expanded') === 'false';
      if (canCollapse) {
        await replyToggle.press('Enter'); assert.equal(await replyToggle.getAttribute('aria-expanded'), 'true');
        await geometry('installed-reply-expanded-wide');
        await replyToggle.press('Enter'); assert.equal(await replyToggle.getAttribute('aria-expanded'), 'false');
      }
      const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
      await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
      await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 920 } }); await page.waitForFunction(() => innerWidth < 650);
      await widget.getByRole('heading', { name: /^Обсуждения/ }).scrollIntoViewIfNeeded();
      await page.screenshot({ path: join(output, 'installed-discussions-narrow.png') });
      if (canCollapse) {
        await replyToggle.press('Enter'); await geometry('installed-reply-expanded-narrow');
        await replyToggle.press('Enter'); assert.equal(await replyToggle.getAttribute('aria-expanded'), 'false');
      }
      await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
      await page.waitForFunction(() => innerWidth > 1000);
      await firstThread.screenshot({ path: join(output, 'installed-discussion-final.png') });
    }
    checks.push({ name: 'installed newest-first live discussions and notes', ...ordering });
    assert.deepEqual(writes, [], 'Installed discussion inspection must not mutate user data');
    checks.push({ name: 'installed worktree-only tab, no separate menu entry, Chat hiding, project/state reads, connection open/cancel', configured: status.configured, writes: writes.length });
  }
  assert.deepEqual(errors, []); await writeFile(join(output, 'browser-result.json'), JSON.stringify({ passed: true, installed, target: installedTarget, checks, errors, writes, readOnlyPosts }, null, 2));
  console.log('PASS visible maximized Google Chrome GitLab comments ' + output);
} catch (error) {
  const state = await widget.evaluate(node => ({ loading: node.loading, busy: node.busy, error: node.error, stale: node.stale,
    projectId: node.projectId, projects: node.projects?.length, subscriptions: node.subscriptions, connection: node.connection })).catch(() => null);
  await writeFile(join(output, 'failure.json'), JSON.stringify({ error: error.message, state, responses, errors, writes }, null, 2));
  await page.screenshot({ path: join(output, 'failure.png'), fullPage: true }).catch(() => {});
  throw error;
} finally { release(); await browser.close(); }
