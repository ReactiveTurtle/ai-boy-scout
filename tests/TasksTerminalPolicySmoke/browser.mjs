import assert from 'node:assert/strict';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.PLAYWRIGHT_MODULE) throw new Error('Use invoke-verify and PLAYWRIGHT_MODULE.');
const [packageDir, outputArg] = process.argv.slice(2), output = resolve(outputArg); await mkdir(output, { recursive: false });
const bundle = await readFile(join(resolve(packageDir), 'ui/main.js'));
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const base = 'http://127.0.0.1:5207', path = '/api/plugins/tasks/board/jira/statuses';
const checks = [], errors = [], posts = [], leaked = [], receipts = new Map();
let state = { projectId: null, revision: 1, items: [{ id: '1', name: 'В работе', color: '#64748b', count: 3 }, { id: '3', name: 'Завершено', color: '#64748b', count: 50 }] };
let loseAck = false, failRead = false;
try {
  const context = await browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  await context.route('**/*', async route => {
    const request = route.request(), url = new URL(request.url());
    if (url.origin !== base) return route.abort();
    if (url.pathname === '/api/plugins/tasks/assets/ui/main.js') return route.fulfill({ contentType: 'text/javascript', body: bundle });
    if (url.pathname === path) {
      if (request.method() === 'GET') return route.fulfill(failRead ? { status: 503, json: { error: 'Controlled status read unavailable' } } : { json: state });
      assert.equal(request.method(), 'POST'); const input = request.postDataJSON(); posts.push(input);
      if (input.expectedRevision !== state.revision) return route.fulfill({ status: 409, json: { error: 'Controlled status revision conflict' } });
      state = { ...state, revision: state.revision + 1, items: input.rules.map(rule => ({ ...state.items.find(row => row.id === rule.id), ...rule })) };
      const receipt = { requestId: input.requestId, state: 'Completed', statusRevision: state.revision }; receipts.set(input.requestId, receipt);
      if (loseAck) { loseAck = false; return route.abort('failed'); }
      return route.fulfill({ json: receipt });
    }
    if (url.pathname.startsWith('/api/plugins/tasks/board/receipts/')) return route.fulfill({ json: receipts.get(url.pathname.split('/').at(-1)) });
    if (url.pathname === '/api/plugins/tasks/projects/11111111-1111-1111-1111-111111111111/jira/issues/1/search') return route.fulfill({ json: { search: { requestId: '22222222-2222-2222-2222-222222222222', projectId: '11111111-1111-1111-1111-111111111111', issueId: '1', state: 'Deferred', expectedRevision: 0, message: 'Задача в завершающем статусе. Прежний поиск не возобновляется автоматически; история сохранена.' } } });
    if (request.method() !== 'GET') { leaked.push(url.pathname); return route.abort(); }
    return route.continue();
  });
  const page = await context.newPage(); page.setDefaultTimeout(30000); page.on('pageerror', error => errors.push(error.message));
  const mount = async () => {
    await page.goto(base + '/extensions/tasks', { waitUntil: 'domcontentloaded' });
    await page.waitForFunction(() => customElements.get('tg-jira-status-settings'));
    await page.evaluate(() => { const main = document.createElement('main'); main.style.padding = '24px'; const editor = document.createElement('tg-jira-status-settings'); editor.global = true; main.append(editor); document.body.replaceChildren(main); });
    await page.waitForFunction(() => document.querySelector('tg-jira-status-settings')?.snapshot && !document.querySelector('tg-jira-status-settings').reading);
  };
  await mount(); const editor = page.locator('tg-jira-status-settings'), done = editor.getByRole('checkbox', { name: 'Завершающий статус Завершено', exact: true });
  const save = () => editor.getByRole('button', { name: 'Сохранить настройки статусов', exact: true }).click();
  const settled = () => page.waitForFunction(() => { const node = document.querySelector('tg-jira-status-settings'); return node?.snapshot && !node.pending && !node.dirty && !node.busy; });
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  assert.equal((await cdp.send('Browser.getWindowBounds', { windowId })).bounds.windowState, 'maximized');
  const shot = async name => { const png = await cdp.send('Page.captureScreenshot', { format: 'png', fromSurface: true, captureBeyondViewport: false }); await writeFile(join(output, name), Buffer.from(png.data, 'base64')); };
  assert.equal(await done.isChecked(), false); await done.focus(); await page.keyboard.press('Space'); assert.equal(await done.isChecked(), true);
  assert.equal(await done.evaluate(node => node.getRootNode().activeElement === node), true); checks.push('Default false and keyboard Space/focus on terminal checkbox');
  await shot('terminal-policy-draft.png'); loseAck = true; await save();
  await editor.getByRole('button', { name: 'Проверить квитанцию', exact: true }).waitFor(); assert.equal(posts.length, 1);
  await mount(); await settled(); assert.equal(await done.isChecked(), true); assert.equal(posts.length, 1); checks.push('Lost ACK recovered through original receipt on reopen without repeated save');
  await done.uncheck(); state.revision++; state.items.unshift({ id: '9', name: 'Новый статус', color: '#64748b', count: 0 });
  await save(); await editor.getByText('Статусы или настройки изменились', { exact: true }).waitFor();
  assert.equal(await done.isChecked(), false); await editor.getByRole('button', { name: 'Применить мой черновик к новой редакции', exact: true }).click();
  assert.equal(await done.isChecked(), false); assert.equal(await editor.getByRole('checkbox', { name: 'Завершающий статус Новый статус', exact: true }).isChecked(), false);
  await save(); await settled(); assert.equal(state.items.find(row => row.id === '3').terminal, false); checks.push('Conflict/rebase retains explicit false and new unselected status; save completes');
  await done.check(); failRead = true; await editor.getByRole('button', { name: 'Перечитать', exact: true }).click();
  await editor.getByText('Настройки статусов не прочитаны', { exact: true }).waitFor(); assert.equal(await done.isChecked(), true);
  failRead = false; await mount(); assert.equal(await done.isChecked(), true); checks.push('Read failure preserves last data; reopen retains terminal draft');
  await editor.getByRole('button', { name: 'Перечитать', exact: true }).click();
  await page.waitForFunction(() => !document.querySelector('tg-jira-status-settings')?.reading);
  await editor.getByRole('button', { name: 'Отменить изменения', exact: true }).click(); assert.equal(await done.isChecked(), false);
  const geometry = await editor.evaluate(node => ({ overflow: document.documentElement.scrollWidth > innerWidth + 1,
    bad: [...node.shadowRoot.querySelectorAll('button,label,h2,p')].filter(item => { const r = item.getBoundingClientRect(); return r.width && (r.left < 0 || r.right > innerWidth + 1); }).map(item => item.tagName),
    sizes: [...node.shadowRoot.querySelectorAll('label')].map(item => getComputedStyle(item).fontSize) }));
  assert.equal(geometry.overflow, false); assert.deepEqual(geometry.bad, []); assert(geometry.sizes.every(size => parseFloat(size) >= 14));
  await shot('terminal-policy-final.png'); assert.deepEqual(errors, []); assert.deepEqual(leaked, []);
  checks.push('Cancel restores saved policy; maximized layout has no horizontal clipping and label text >=14px');
  await page.evaluate(() => { const search = document.createElement('tg-worktree-search'); search.project = '11111111-1111-1111-1111-111111111111'; search.row = { issue: { id: '1', key: 'TASK-1' }, worktreeRevision: 0 }; search.terminal = true; search.form = false; document.querySelector('main').append(search); });
  const search = page.locator('tg-worktree-search'); await search.getByRole('button', { name: 'Продолжить поиск вручную', exact: true }).waitFor();
  await search.getByText('Завершающий статус: прежний поиск не возобновляется автоматически.', { exact: false }).waitFor();
  assert.equal(await search.getByRole('button', { name: 'Продолжить поиск вручную', exact: true }).isEnabled(), true);
  checks.push('Deferred terminal search explains generation pause and exposes explicit manual continuation without auto POST');
  assert.deepEqual(errors, []); assert.deepEqual(leaked, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, installed: false, actualBundle: true, controlledApi: true, livePolicyChanged: false, checks, posts, errors, geometry }, null, 2));
  console.log('PASS terminal policy browser: ' + checks.length + ' checks; live policy unchanged.');
} finally { await browser.close(); }
