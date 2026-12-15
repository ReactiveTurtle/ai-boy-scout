import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1. Read-only installed UI check.');
const output = resolve(process.argv[2]), fixtures = process.argv.includes('--fixtures'), compactPanel = process.argv.includes('--compact-panel'), simpleActions = compactPanel || process.argv.includes('--launch-build-only');
await mkdir(output, { recursive: false });
const base = 'http://127.0.0.1:5207', projectId = '37db93da-0111-4b8f-ba22-db7b003d91bb';
const preferredBranch = 'feature/TRAVELLINE-34760-display-flexible-prices-on-edit';
const applicationPath = `/api/projects/${projectId}/worktree/application`;
const get = async path => { const response = await fetch(base + path, { signal: AbortSignal.timeout(20000) }); assert(response.ok, path); return response.json(); };
const result = { writes: [], errors: [], screenshots: [], layouts: [], realServiceManagementStarted: false, realMutations: false, clientOnlyStates: [] };
let browser, page;
try {
  const plugins = (await get('/api/plugins')).plugins, plugin = plugins.find(plugin => plugin.id === 'application-launch');
  result.version = plugin?.version; assert.equal(result.version, compactPanel ? '1.2.23' : simpleActions ? '1.2.21' : '1.2.18');
  assert.deepEqual(plugin.contributions.map(item => item.slot).sort(), ['repository.row-actions', 'worktree.toolbar']);
  assert.equal(plugin.ownerProjectId, projectId);
  result.gitWorktreesVersion = plugins.find(plugin => plugin.id === 'git-worktrees')?.version;
  assert.equal(result.gitWorktreesVersion, '2.3.4');
  const catalogRead = await get(`/api/plugins/git-worktrees/projects/${projectId}/catalog`);
  const live = catalogRead.snapshot.worktrees.filter(tree => tree.exists && !tree.isMainWorktree && !tree.prunable && tree.branch);
  const target = live.find(tree => tree.branch === preferredBranch) ?? live[0]; assert(target, 'A real live branch worktree is required; do not restore one for this test.');
  const branch = target.branch; result.target = { branch, directory: target.path };
  const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
  browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized', '--disable-gpu'] });
  const context = await browser.newContext({ viewport: null }); page = await context.newPage(); page.setDefaultTimeout(20000);
  await page.addInitScript(({ applicationPath }) => {
    window.__compactLaunchCheck = { writes: [], mode: 'real', state: null, pending: null, allowBuild: false, buildPosts: [], buildAck: null, managementGets: 0 };
    const original = window.fetch.bind(window);
    window.fetch = (input, init) => {
      const method = (init?.method ?? input?.method ?? 'GET').toUpperCase(), url = new URL(typeof input === 'string' || input instanceof URL ? input : input.url, location.href);
      const check = window.__compactLaunchCheck;
      if (url.pathname === applicationPath && method === 'GET') check.managementGets++;
      if (!['GET', 'HEAD', 'OPTIONS'].includes(method)) {
        if (method === 'POST' && url.pathname === applicationPath + '/components/actions/run' && check.mode === 'state' && check.allowBuild) {
          const body = JSON.parse(init.body); check.buildPosts.push(body);
          return new Promise(resolve => { check.buildAck = () => {
            const action = check.state.services.find(service => service.name === body.component).actions.find(action => action.id === body.actionId);
            const receipt = { operationId: body.operationId, component: body.component, actionId: body.actionId, contract: body.expectedContract, state: 'Running' };
            action.operation = { ...receipt, output: [], updatedAt: check.state.observedAt }; action.canRun = false;
            resolve(Response.json(receipt));
          }; });
        }
        check.writes.push({ method, path: url.pathname }); return Promise.reject(new Error('Read-only UI check blocked mutation before network.'));
      }
      if (url.pathname === applicationPath && check.mode !== 'real') {
        if (check.mode === 'error') return Promise.resolve(new Response(JSON.stringify({ error: 'Клиентский тест: источник временно недоступен' }), { status: 503, headers: { 'Content-Type': 'application/json' } }));
        if (check.mode === 'delay') return new Promise(resolve => { check.pending = () => resolve(Response.json(check.state)); });
        return Promise.resolve(Response.json(check.state));
      }
      return original(input, init);
    };
    const open = XMLHttpRequest.prototype.open, send = XMLHttpRequest.prototype.send;
    XMLHttpRequest.prototype.open = function(method, url, ...rest) { this.__compactRequest = { method, url }; return open.call(this, method, url, ...rest); };
    XMLHttpRequest.prototype.send = function(...args) {
      const request = this.__compactRequest;
      if (request && !['GET', 'HEAD', 'OPTIONS'].includes(request.method.toUpperCase())) { window.__compactLaunchCheck.writes.push(request); throw new Error('Read-only UI check blocked XHR.'); }
      return send.apply(this, args);
    };
  }, { applicationPath });
  page.on('pageerror', error => result.errors.push(error.message));
  const shot = async name => { const path = join(output, name + '.png'); await page.screenshot({ path }); result.screenshots.push(path); };
  await page.goto(`${base}/projects/${projectId}`, { waitUntil: 'domcontentloaded', timeout: 20000 });
  const catalog = page.locator('tg-worktree-catalog'), search = catalog.getByRole('searchbox', { name: 'Поиск worktree' });
  await search.fill(branch);
  const row = catalog.locator('.worktree-card').filter({ hasText: branch }).first(), summary = row.locator('tg-application-launch-summary');
  await summary.locator('.component-status').first().waitFor();
  await summary.locator('.summary-checked time').first().waitFor();
  const realState = await summary.evaluate(node => structuredClone(node.state)); assert(realState);
  const directory = realState.directory;
  const heading = row.locator('.branch-value'); assert((await heading.innerText()).includes(branch));
  const layout = async (label, target = summary) => {
    const data = await target.evaluate(node => {
      const root = node.shadowRoot, box = element => { const r = element.getBoundingClientRect(); return { x: r.x, y: r.y, width: r.width, height: r.height, right: r.right, bottom: r.bottom }; };
      const components = root.querySelector('.components'), meta = root.querySelector('.summary-meta');
      return { label: '', summary: box(root.querySelector('.summary')), components: components && box(components), meta: box(meta),
        componentCount: root.querySelectorAll('.component-status').length,
        statusLines: [...root.querySelectorAll('.component-label')].map(item => ({ height: item.getBoundingClientRect().height, lineHeight: parseFloat(getComputedStyle(item).lineHeight), width: item.getBoundingClientRect().width, scrollWidth: item.scrollWidth })),
        rowYs: [...root.querySelectorAll('.component-status')].map(item => item.getBoundingClientRect().y),
        rowBounds: [...root.querySelectorAll('.component-status')].map(item => box(item)),
        fonts: [...root.querySelectorAll('.component-status strong,.component-label,.component-buttons button,.summary-meta button')].map(item => getComputedStyle(item).fontSize),
        oldLinks: root.querySelectorAll('a.summary-link').length,
        clipped: [...root.querySelectorAll('.component-buttons button,.summary-meta button')].flatMap(control => {
          const r = control.getBoundingClientRect(); let left = 0, right = innerWidth;
          for (let parent = control.parentElement; parent; parent = parent.parentElement ?? parent.getRootNode()?.host) {
            if (!['clip', 'hidden', 'auto', 'scroll'].includes(getComputedStyle(parent).overflowX)) continue;
            const bounds = parent.getBoundingClientRect(); left = Math.max(left, bounds.left); right = Math.min(right, bounds.right);
          }
          return r.left < left - 1 || r.right > right + 1 ? [{ text: control.textContent.trim(), left: r.left, right: r.right, visibleLeft: left, visibleRight: right }] : [];
        }) };
    });
    data.label = label; result.layouts.push(data); assert.equal(data.oldLinks, 0); assert.deepEqual(data.clipped, []); assert(data.fonts.every(size => parseFloat(size) >= 14));
    assert(data.components && data.meta); assert(data.meta.x >= data.components.right - 1, 'Confirmation time/actions must be right of the component row');
    assert(data.meta.y < data.components.bottom && data.meta.bottom > data.components.y, 'Metadata must share the same row, not a lower footer');
    assert(Math.max(...data.rowBounds.map(box => box.y)) < Math.min(...data.rowBounds.map(box => box.bottom)), 'Services should share one horizontal row, even when a status wraps inside its own cell');
    if (simpleActions) assert(data.statusLines.every(item => item.height <= item.lineHeight + 1 && item.scrollWidth <= item.width + 1), 'Compact statuses must stay readable, on one line without clipping');
  };
  await summary.scrollIntoViewIfNeeded(); await layout('installed list');
  if (compactPanel) {
    const height = result.layouts.at(-1).summary.height;
    assert(height < 42, `The real panel must be lower than the former60.19px, not just restyled (${height}px)`);
    for (const service of realState.services.filter(service => ['NotStarted', 'Stopped', 'Exited'].includes(service.state) && service.canStart && !service.error && !service.startDisabledReason)) {
      const item = summary.locator('.component-status').filter({ hasText: service.name });
      assert.equal(await item.locator('.component-label').count(), 0, 'No redundant stopped-status row');
    }
    result.compactPanel = { height, previousHeight: 60.1875, smallerWithoutFontReduction: true };
  }
  assert.equal(await summary.getByRole('link', { name: 'Запуск и диагностика' }).count(), 0);
  await shot('compact-launch-live');
  if (simpleActions) {
    assert.equal(await summary.getByRole('button', { name: 'Журнал и инструменты', exact: true }).count(), 0);
    assert.equal(await summary.locator('dialog,tg-application-launch,.component-note').count(), 0);
    const rebuild = summary.getByRole('button', { name: 'Пересобрать UI', exact: true });
    assert.equal(await rebuild.count(), 1); assert(await rebuild.isEnabled());
    await rebuild.focus(); assert(await rebuild.evaluate(node => node.matches(':focus-visible')));
    await shot('launch-build-only-live'); result.simpleActions = { noDialog: true, rebuildVisible: true, rebuildKeyboardFocus: true };
  } else {
  const details = summary.getByRole('button', { name: 'Журнал и инструменты', exact: true });
  await details.focus(); await page.keyboard.press('Enter');
  const dialog = summary.getByRole('dialog', { name: 'Журнал и инструменты запуска', exact: true });
  await dialog.waitFor(); await dialog.locator('tg-application-launch .service-list').first().waitFor();
  const outputButton = dialog.getByRole('button', { name: 'Вывод сервиса', exact: true }).first();
  await outputButton.click(); await dialog.locator('.service-output').first().waitFor();
  await shot('launch-journal-live');
  await page.keyboard.press('Escape'); await dialog.waitFor({ state: 'hidden' });
  assert(await details.evaluate(node => node.getRootNode().activeElement === node), 'Escape must restore keyboard focus');
  assert.equal(await summary.locator('tg-application-launch').count(), 0, 'Closed detail renderer must unmount');
  await details.click(); await dialog.waitFor(); await dialog.getByRole('button', { name: 'Закрыть', exact: true }).click();
  await dialog.waitFor({ state: 'hidden' });
  result.dialog = { keyboardOpen: true, escapeAndFocus: true, explicitClose: true, journalVisible: true, unmountedOnClose: true };
  }

  if (fixtures) {
    const setFixture = async (mode, state, label) => page.evaluate(({ mode, state, label }) => {
      Object.assign(window.__compactLaunchCheck, { mode, state, pending: null });
      let mark = document.getElementById('compact-launch-fixture-label');
      if (!mark) { mark = document.createElement('p'); mark.id = 'compact-launch-fixture-label'; mark.style.cssText = 'background:#fff2c6;padding:12px;'; (document.querySelector('main') ?? document.body).prepend(mark); }
      mark.textContent = 'КЛИЕНТСКИЙ ТЕСТ: ' + label + '. Настоящие процессы не запускаются.';
    }, { mode, state, label });
    const load = () => summary.evaluate(node => { void node.load(true); });
    const fixed = structuredClone(realState); fixed.observedAt = '2026-12-13T16:00:00Z';
    await setFixture('state', fixed, 'подтверждённое состояние'); await load();
    await page.waitForFunction(({ node, at }) => node.state?.observedAt === at && !node.reading, { node: await summary.elementHandle(), at: fixed.observedAt });
    const confirmedTimes = await summary.locator('.summary-checked time').evaluateAll(nodes => nodes.map(node => node.dateTime));
    await setFixture('delay', { ...fixed, observedAt: '2026-12-13T16:01:00Z' }, 'задержка фонового обновления'); await load();
    await page.waitForFunction(() => !!window.__compactLaunchCheck.pending);
    assert.deepEqual(await summary.locator('.summary-checked time').evaluateAll(nodes => nodes.map(node => node.dateTime)), confirmedTimes);
    assert.equal(await summary.locator('.launch-loading').count(), 0);
    await search.fill(branch + ' '); assert.equal(await search.inputValue(), branch + ' ');
    await search.fill(branch); await layout('delayed background read'); await shot('delayed-read-client-fixture');
    await page.evaluate(() => { const check = window.__compactLaunchCheck; const release = check.pending; check.mode = 'state'; check.pending = null; release(); });
    await page.waitForFunction(({ node }) => !node.reading, { node: await summary.elementHandle() });
    const goodTimes = await summary.locator('.summary-checked time').evaluateAll(nodes => nodes.map(node => node.dateTime));
    await setFixture('error', fixed, 'ошибка актуализации с последними успешными данными'); await load();
    await summary.locator('tg-alert.summary-read-error').waitFor();
    assert.deepEqual(await summary.locator('.summary-checked time').evaluateAll(nodes => nodes.map(node => node.dateTime)), goodTimes);
    assert.equal(await summary.locator('.component-status').count(), fixed.services.length);
    for (const button of await summary.locator('.start-command').all()) assert(await button.isDisabled());
    await shot('failed-read-last-good-client-fixture');
    await setFixture('state', fixed, 'локальный повтор чтения');
    await summary.locator('tg-alert.summary-read-error').getByRole('button', { name: 'Повторить проверку', exact: true }).click();
    await summary.locator('tg-alert.summary-read-error').waitFor({ state: 'hidden' });
    const unknown = structuredClone(fixed), first = unknown.services.find(service => service.state === 'NotStarted') ?? unknown.services[0]; first.state = 'Unknown'; first.canStart = false; first.canStop = false; first.instanceId = null; first.processIds = [];
    await setFixture('state', unknown, 'неподтверждённый исход, без повторного запуска'); await load();
    if (compactPanel) {
      await page.waitForFunction(({ node, name }) => node.state?.services.find(service => service.name === name)?.state === 'Unknown', { node: await summary.elementHandle(), name: first.name });
      const item = summary.locator('.component-status').filter({ hasText: first.name });
      assert.equal(await item.getByRole('button', { name: `Запустить ${first.name}`, exact: true }).count(), 0);
      const checkButton = item.getByRole('button', { name: 'Проверить', exact: true });
      await checkButton.waitFor(); assert(await checkButton.isEnabled());
      await setFixture('delay', unknown, 'явная проверка неизвестного состояния, без Start');
      const before = await page.evaluate(() => window.__compactLaunchCheck.managementGets);
      await checkButton.focus(); await page.keyboard.press('Shift+Tab'); await page.keyboard.press('Tab');
      assert(await checkButton.evaluate(node => node.matches(':focus-visible'))); await page.keyboard.press('Enter');
      await page.waitForFunction(() => !!window.__compactLaunchCheck.pending);
      await page.keyboard.press('Enter');
      assert.equal(await page.evaluate(() => window.__compactLaunchCheck.managementGets), before + 1);
      assert(await item.getByRole('button', { name: 'Проверяем', exact: true }).isDisabled());
      assert.equal(await summary.locator('.launch-loading').count(), 0);
      await shot('explicit-check-running-client-fixture');
      await page.evaluate(() => { const check = window.__compactLaunchCheck; const release = check.pending; check.mode = 'state'; check.pending = null; release(); });
      await summary.locator('.verification-result').filter({ hasText: 'по-прежнему не подтверждено' }).waitFor();
      assert.equal(await item.getByRole('button', { name: `Запустить ${first.name}`, exact: true }).count(), 0);
      await shot('check-still-unknown-client-fixture');
      await setFixture('error', unknown, 'проверка недоступна, состояние и время сохраняются');
      await checkButton.click(); await summary.locator('tg-alert.summary-read-error').waitFor();
      assert.equal(await item.getByRole('button', { name: `Запустить ${first.name}`, exact: true }).count(), 0);
      await setFixture('state', fixed, 'подтверждённое восстановление только после GET');
      await summary.locator('tg-alert.summary-read-error').getByRole('button', { name: 'Повторить проверку', exact: true }).click();
      await summary.locator('tg-alert.summary-read-error').waitFor({ state: 'hidden' });
      assert(await item.getByRole('button', { name: `Запустить ${first.name}`, exact: true }).isEnabled());
      assert.equal(await item.locator('.component-label').count(), 0);
      result.explicitCheck = { keyboardFocus: true, oneGetForDoubleEnter: true, preservesUnknown: true, failedReadRetainsFence: true, confirmedRecoveryOnly: true, noCommandSent: true };
      await setFixture('state', unknown, 'неподтверждённый исход, доступна безопасная проверка'); await load();
    } else if (simpleActions) {
      await page.waitForFunction(({ node, name }) => node.state?.services.find(service => service.name === name)?.state === 'Unknown', { node: await summary.elementHandle(), name: first.name });
      assert(await summary.getByRole('button', { name: `Запустить ${first.name}`, exact: true }).isDisabled());
      assert.equal(await summary.getByRole('button', { name: `Проверить состояние ${first.name}`, exact: true }).count(), 0);
    } else {
      await summary.getByRole('button', { name: `Проверить состояние ${first.name}`, exact: true }).waitFor();
      assert.equal(await summary.getByRole('button', { name: `Запустить ${first.name}`, exact: true }).count(), 0);
    }
    await shot('unknown-client-fixture');
    if (simpleActions) {
      const buildState = structuredClone(fixed); buildState.observedAt = '2026-12-13T16:02:00Z';
      const webService = buildState.services.find(service => service.actions?.some(action => action.id === 'rebuild-ui'));
      assert(webService); const build = webService.actions.find(action => action.id === 'rebuild-ui'); build.operation = null; build.canRun = true;
      await setFixture('state', buildState, 'пересборка Web, transport изолирован до сети'); await load();
      await page.waitForFunction(({ node, at }) => !node.reading && node.state?.observedAt === at, { node: await summary.elementHandle(), at: buildState.observedAt });
      await page.evaluate(() => { window.__compactLaunchCheck.allowBuild = true; });
      const web = summary.locator('.component-status').filter({ hasText: webService.name });
      await web.getByRole('button', { name: build.title, exact: true }).focus(); await page.keyboard.press('Enter');
      await page.waitForFunction(() => !!window.__compactLaunchCheck.buildAck);
      await page.keyboard.press('Enter');
      assert.equal(await page.evaluate(() => window.__compactLaunchCheck.buildPosts.length), 1);
      const sibling = buildState.services.find(service => service.name !== webService.name && service.canStart);
      assert(sibling); assert(await summary.getByRole('button', { name: `Запустить ${sibling.name}`, exact: true }).isEnabled());
      await page.evaluate(() => { window.__compactLaunchCheck.buildAck(); window.__compactLaunchCheck.buildAck = null; });
      await web.getByRole('button', { name: 'Выполняется', exact: true }).waitFor();
      await shot('web-build-running-client-fixture');
      const phase = async (state, canRun = false) => {
        await page.evaluate(({ state, canRun, component, actionId }) => {
          const action = window.__compactLaunchCheck.state.services.find(service => service.name === component).actions.find(action => action.id === actionId);
          action.operation.state = state; action.canRun = canRun;
        }, { state, canRun, component: webService.name, actionId: build.id });
        await load();
        await page.waitForFunction(({ node, component, actionId, state }) => !node.reading && node.state?.services.find(service => service.name === component)?.actions.find(action => action.id === actionId)?.operation?.state === state,
          { node: await summary.elementHandle(), component: webService.name, actionId: build.id, state });
      };
      await phase('Reserved'); await web.getByRole('button', { name: 'В очереди', exact: true }).waitFor();
      await phase('Unknown'); assert(await web.getByRole('button', { name: build.title, exact: true }).isDisabled());
      assert(await web.getByRole('button', { name: `Запустить ${webService.name}`, exact: true }).isDisabled());
      await shot('web-build-unknown-client-fixture');
      await phase('Succeeded', true); await web.getByText('Готово', { exact: true }).waitFor();
      assert(await web.getByRole('button', { name: build.title, exact: true }).isEnabled());
      assert.equal(await summary.evaluate((node, name) => node.state.services.find(service => service.name === name).state, webService.name), webService.state, 'A build must not turn a stopped Web into a running one');
      await phase('Failed', true); await web.getByText('Ошибка действия', { exact: true }).waitFor();
      const posts = await page.evaluate(() => window.__compactLaunchCheck.buildPosts); assert.equal(posts.length, 1);
      assert.equal(posts[0].component, webService.name); assert.equal(posts[0].actionId, build.id); assert.equal(posts[0].expectedContract, build.contract); assert.match(posts[0].operationId, /^[0-9a-f-]{36}$/i);
      result.fixtureBuild = { isolatedBeforeNetwork: true, posts, phases: ['Running', 'Reserved', 'Unknown', 'Succeeded', 'Failed'], siblingAvailable: true, didNotStartWeb: true };
      await page.evaluate(() => { window.__compactLaunchCheck.allowBuild = false; });
    }
    await page.evaluate(() => { window.__compactLaunchCheck.mode = 'real'; document.getElementById('compact-launch-fixture-label')?.remove(); });
    await load(); await page.waitForFunction(({ node, at }) => !node.reading && !node.readError && node.state?.observedAt !== at, { node: await summary.elementHandle(), at: fixed.observedAt });
    result.clientOnlyStates = ['delayed background read preserves content/time/search', 'failed refresh keeps last-good, blocks dependent Start', 'local GET retry recovers', 'Unknown does not offer a new Start'];
  }
  result.writes.push(...await page.evaluate(() => window.__compactLaunchCheck.writes));
  const worktreeUrl = `${base}/projects/${projectId}/worktree?${new URLSearchParams({ directory, tab: 'plugin:application-launch:tg-application-launch' })}`;
  await page.goto(worktreeUrl, { waitUntil: 'domcontentloaded', timeout: 20000 });
  const toolbar = page.locator('.worktree-plugin-actions tg-application-launch-summary');
  await toolbar.locator('.component-status').first().waitFor();
  assert.equal(await page.locator('.workspace-tabs').getByRole('button', { name: 'Запуск', exact: true }).count(), 0);
  assert.equal(await page.locator('app-plugin-slot[slot="worktree.tab"] tg-application-launch').count(), 0);
  await page.locator('.plugin-tab-unavailable').waitFor();
  result.oldUrl = 'Removed tab is explicitly unavailable; no redirect or new tab was invented';
  const changes = page.locator('.workspace-tabs').getByRole('button', { name: 'Изменения', exact: true });
  await changes.click(); await page.locator('.plugin-tab-unavailable').waitFor({ state: 'hidden' });
  assert.equal(await changes.getAttribute('aria-pressed'), 'true');
  await shot('worktree-without-launch-tab-live'); result.removedTab = true;
  result.writes.push(...await page.evaluate(() => window.__compactLaunchCheck.writes));
  await page.goto(`${base}/projects/${projectId}`, { waitUntil: 'domcontentloaded', timeout: 20000 });
  await search.fill(branch); await summary.locator('.summary-checked time').first().waitFor();
  await layout('final real card'); await shot('final-compact-launch-live');
  if (compactPanel) {
    const path = join(output, 'final-launch-panel-live.png'); await summary.screenshot({ path }); result.screenshots.push(path);
  }
  result.writes.push(...await page.evaluate(() => window.__compactLaunchCheck.writes));
  assert(result.writes.every(write => write.path?.endsWith('/catalog/refresh')), JSON.stringify(result.writes));
  assert.deepEqual(result.errors, []); result.passed = true;
  console.log((simpleActions ? 'PASS installed launch/build-only card, no journal/dialog, declared Web build, readable statuses, no real commands: ' : 'PASS installed compact card, right-side confirmation time, native journal dialog/focus, no Launch tab, no real commands: ') + output);
} catch (error) {
  result.passed = false; result.error = error.message;
  if (page) { try { await page.screenshot({ path: join(output, 'failure-actual.png'), timeout: 5000 }); } catch {} }
  throw error;
} finally { await writeFile(join(output, 'result.json'), JSON.stringify(result, null, 2)); await browser?.close(); }
