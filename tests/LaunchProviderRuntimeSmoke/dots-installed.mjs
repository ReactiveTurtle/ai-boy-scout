import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1. No real commands.');
const output = resolve(process.argv[2]), fixtures = process.argv.includes('--fixtures');
const five = process.argv.includes('--five');
await mkdir(output, { recursive: false });
const base = 'http://127.0.0.1:5207', projectId = '37db93da-0111-4b8f-ba22-db7b003d91bb';
const applicationPath = `/api/projects/${projectId}/worktree/application`;
const result = { screenshots: [], errors: [], writes: [], nativeCommands: false, fixtures };
let browser, page;
const get = async path => { const response = await fetch(base + path, { signal: AbortSignal.timeout(20000) }); assert(response.ok); return response.json(); };
try {
  const plugins = (await get('/api/plugins')).plugins;
  assert.equal(plugins.find(plugin => plugin.id === 'application-launch')?.version, '1.3.2');
   assert.equal(plugins.find(plugin => plugin.id === 'service-management-launch')?.version, five ? '1.0.7.2' : '1.0.7.1');
  assert.deepEqual(plugins.find(plugin => plugin.id === 'application-launch').contributions.map(ui => ui.slot).sort(), ['repository.row-tags', 'worktree.toolbar']);
  const catalogRead = await get(`/api/plugins/git-worktrees/projects/${projectId}/catalog`);
  const target = catalogRead.snapshot.worktrees.find(tree => tree.exists && !tree.isMainWorktree && !tree.prunable && tree.branch);
  assert(target); result.target = { directory: target.path, branch: target.branch };
  const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
  browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized', '--disable-gpu'] });
  const context = await browser.newContext({ viewport: null }); page = await context.newPage(); page.setDefaultTimeout(20000);
  await page.addInitScript(({ applicationPath }) => {
    const check = window.__dotCheck = { mode: 'real', state: null, pending: null, reads: 0, writes: [], buildPosts: [], allowBuild: false, releaseBuild: null };
    const original = window.fetch.bind(window);
    window.fetch = (input, init) => {
      const method = (init?.method ?? input?.method ?? 'GET').toUpperCase(), url = new URL(typeof input === 'string' || input instanceof URL ? input : input.url, location.href);
      if (!['GET', 'HEAD', 'OPTIONS'].includes(method)) {
        if (check.mode === 'fixture' && check.allowBuild && method === 'POST' && url.pathname === applicationPath + '/components/actions/run') {
          const body = JSON.parse(init.body); check.buildPosts.push(body);
          return new Promise(resolve => { check.releaseBuild = () => {
            const action = check.state.services.find(service => service.name === body.component).actions.find(action => action.id === body.actionId);
            const receipt = { operationId: body.operationId, component: body.component, actionId: body.actionId, contract: body.expectedContract, state: 'Running' };
            action.operation = { ...receipt, updatedAt: check.state.observedAt, output: [] }; action.canRun = false; resolve(Response.json(receipt));
          }; });
        }
        check.writes.push({ method, path: url.pathname }); return Promise.reject(new Error('Mutation blocked before network.'));
      }
      if (url.pathname === applicationPath) {
        check.reads++;
        if (check.mode !== 'real' && url.searchParams.get('directory')?.toLowerCase() === check.state?.directory.toLowerCase()) {
          if (check.mode === 'error') return Promise.resolve(Response.json({ error: 'Клиентский тест: чтение недоступно' }, { status: 503 }));
          if (check.mode === 'delay') return new Promise(resolve => { check.pending = () => resolve(Response.json(check.state)); });
          return Promise.resolve(Response.json(check.state));
        }
      }
      return original(input, init);
    };
    const open = XMLHttpRequest.prototype.open, send = XMLHttpRequest.prototype.send;
    XMLHttpRequest.prototype.open = function(method, url, ...rest) { this.__dotRequest = { method, url }; return open.call(this, method, url, ...rest); };
    XMLHttpRequest.prototype.send = function(...args) {
      if (this.__dotRequest && !['GET', 'HEAD', 'OPTIONS'].includes(this.__dotRequest.method.toUpperCase())) { check.writes.push(this.__dotRequest); throw new Error('Mutation XHR blocked.'); }
      return send.apply(this, args);
    };
  }, { applicationPath });
  page.on('pageerror', error => result.errors.push(error.message));
  result.networkFailures = []; result.navigationResponses = [];
  page.on('requestfailed', request => { if (result.networkFailures.length < 50) result.networkFailures.push({ url: request.url(), error: request.failure()?.errorText }); });
  page.on('response', response => { if ((response.request().isNavigationRequest() || response.status() >= 400) && result.navigationResponses.length < 50) result.navigationResponses.push({ url: response.url(), status: response.status() }); });
  const shot = async name => { const file = join(output, name + '.png'); await page.screenshot({ path: file }); result.screenshots.push(file); };
  await page.goto(`${base}/projects/${projectId}`, { waitUntil: 'domcontentloaded', timeout: 60000 });
  const catalog = page.locator('tg-worktree-catalog'), search = catalog.getByRole('searchbox', { name: 'Поиск worktree' });
  const row = catalog.locator(`.worktree-card[data-tree=${JSON.stringify(target.path)}]`), summary = row.locator('tg-application-launch-summary');
  await summary.locator('.service-dot').first().waitFor();
  await page.waitForFunction(node => node.state?.launchPresentation?.length === 5 && !node.reading, await summary.elementHandle());
   const expected = ['ExtranetApi', 'ExtranetWeb', 'InternalApi', 'PublicApi', ...(five ? ['nginx'] : [])];
   result.expectedIndicators = expected;
  assert.deepEqual(await summary.locator('.service-dot').evaluateAll(nodes => nodes.map(node => node.dataset.component)), expected);
  const realState = await summary.evaluate(node => structuredClone(node.state));
  const group = summary.locator('.indicator-group'), popup = summary.locator('.launch-popover');
  assert.equal(await group.evaluate(node => getComputedStyle(node).borderTopWidth), '1px', 'The clickable dot group needs its visible contour');
  const positions = () => catalog.locator('.worktree-card').evaluateAll(nodes => nodes.map(node => ({ tree: node.dataset.tree, height: node.getBoundingClientRect().height, top: node.getBoundingClientRect().top + scrollY })));
  await group.scrollIntoViewIfNeeded(); const before = await positions();
  await group.focus(); await page.keyboard.press('Shift+Tab'); await page.keyboard.press('Tab'); assert(await group.evaluate(node => node.matches(':focus-visible')));
  await page.keyboard.press('Space'); await popup.waitFor();
  await page.waitForFunction(node => node.controlsOpen && !!node.popoverCleanup, await summary.elementHandle());
  assert.deepEqual(await positions(), before, 'Opening popover must not shift this or neighbouring worktrees');
  const bounds = await popup.boundingBox(), windowBounds = await page.evaluate(() => ({ width: innerWidth, height: innerHeight }));
  assert(bounds.x >= 0 && bounds.y >= 0 && bounds.x + bounds.width <= windowBounds.width + 1 && bounds.y + bounds.height <= windowBounds.height + 1);
  await shot('popover-live');
  await page.keyboard.press('Escape'); await popup.waitFor({ state: 'hidden' });
  assert(await group.evaluate(node => node.getRootNode().activeElement === node));
  assert.equal(await summary.evaluate(node => node.popoverCleanup), null);
  result.geometry = { neighbouringCardsUnchanged: before.length, dotsHeight: await summary.locator('.indicator-strip').evaluate(node => node.getBoundingClientRect().height), popoverInWindow: true, keyboardSpaceEscape: true };
  const others = await catalog.locator('tg-application-launch-summary').all();
  for (const candidate of others) {
    if (await candidate.evaluate((node, directory) => node.directory === directory || node.context.tree?.main, target.path)) continue;
    const otherGroup = candidate.locator('.indicator-group'); if (!await otherGroup.count()) continue;
    await otherGroup.click(); await candidate.locator('.launch-popover').waitFor();
    await group.click(); await popup.waitFor(); await candidate.locator('.launch-popover').waitFor({ state: 'hidden' });
    assert.equal(await catalog.locator('.launch-popover:popover-open').count(), 1);
    await popup.getByRole('button', { name: 'Закрыть', exact: true }).click(); result.onePopover = true; break;
  }
  assert(result.onePopover, 'At least two real worktrees are needed for the one-popover check');
  await group.click(); await popup.waitFor(); const retired = await summary.elementHandle();
  await search.fill('no-such-dot-test-worktree');
  await page.waitForFunction(node => !node.isConnected, retired);
  assert(await retired.evaluate(node => !node.controlsOpen && node.popoverCleanup === null && !node.shadowRoot.querySelector('.launch-popover').matches(':popover-open')));
  result.unmountCleanup = true;
  await search.fill(target.branch); await summary.locator('.service-dot').first().waitFor();
  assert.equal(await row.locator('.row-tags tg-application-launch-summary').count(), 1);
  assert.equal(await row.locator('.row-footer tg-application-launch-summary').count(), 0);
  for (const name of expected) { const dot = summary.locator(`.service-dot[data-component="${name}"]`); await dot.hover(); assert((await dot.getAttribute('title')).startsWith(name + ' — ')); }
  assert(!(await summary.locator('.indicator-strip').innerText()).includes('Проверено')); assert(!(await summary.locator('.indicator-strip').innerText()).includes('Сервисы'));
   await shot(five ? 'five-dots-live' : 'four-dots-live');
  if (fixtures) {
    const fixture = async (mode, state, label) => page.evaluate(({ mode, state, label }) => {
      Object.assign(window.__dotCheck, { mode, state, pending: null });
      let mark = document.getElementById('dot-fixture-label');
      if (!mark) { mark = document.createElement('p'); mark.id = 'dot-fixture-label'; mark.style.cssText = 'background:#fff2c6;padding:12px'; (document.querySelector('main') ?? document.body).prepend(mark); }
      mark.textContent = 'КЛИЕНТСКИЙ ТЕСТ: ' + label + '. Настоящие команды не выполняются.';
    }, { mode, state, label });
    const load = () => summary.evaluate(node => { void node.load(true); });
    const fixed = structuredClone(realState); fixed.observedAt = '2026-12-14T07:00:00Z';
    fixed.services.find(service => service.name === expected[0]).state = 'Running'; fixed.services.find(service => service.name === expected[0]).processIds = [100];
    fixed.services.find(service => service.name === expected[1]).state = 'Starting';
     fixed.services.find(service => service.name === expected[2]).state = 'Failed'; fixed.services.find(service => service.name === expected[2]).error = 'Fixture failure';
     if (five) { const nginx = fixed.services.find(service => service.name === 'nginx'); nginx.state = 'Unknown'; nginx.canStart = false; }
    await fixture('fixture', fixed, 'состояния индикаторов'); await load();
    await page.waitForFunction(node => node.state?.observedAt === '2026-12-14T07:00:00Z' && !node.reading, await summary.elementHandle());
     assert.deepEqual(await summary.locator('.service-dot').evaluateAll(nodes => nodes.map(node => node.dataset.state)), ['running', 'starting', 'failed', 'stopped', ...(five ? ['unknown'] : [])]);
    assert.notEqual(await summary.locator('.service-dot.starting').evaluate(node => getComputedStyle(node).animationName), 'none');
    await page.emulateMedia({ reducedMotion: 'reduce' }); assert.equal(await summary.locator('.service-dot.starting').evaluate(node => getComputedStyle(node).animationName), 'none'); await page.emulateMedia({ reducedMotion: 'no-preference' });
    await shot('dot-states-client-fixture');
    await group.click(); await popup.waitFor();
    const times = await popup.locator('time').evaluateAll(nodes => nodes.map(node => node.dateTime));
    await fixture('delay', { ...fixed, observedAt: '2026-12-14T07:01:00Z' }, 'задержка чтения сохраняет точки и время'); await load();
    await page.waitForFunction(() => !!window.__dotCheck.pending);
    assert.deepEqual(await popup.locator('time').evaluateAll(nodes => nodes.map(node => node.dateTime)), times);
    assert.equal(await summary.locator('.indicator-strip > .spinner').count(), 0);
    await page.evaluate(() => { const check = window.__dotCheck; const release = check.pending; check.mode = 'fixture'; check.pending = null; release(); });
    await page.waitForFunction(node => !node.reading, await summary.elementHandle());
    await fixture('error', fixed, 'ошибка чтения, не подтверждённый пустой результат'); await load();
    await popup.locator('tg-alert.summary-read-error').waitFor();
    assert.equal(await summary.locator('.service-dot.running').count(), 1);
    await popup.getByRole('button', { name: 'Закрыть', exact: true }).click(); assert(await summary.locator('.indicator-warning').isVisible());
    await summary.locator('.indicator-warning').click(); await popup.waitFor();
    await fixture('fixture', fixed, 'повтор только GET'); await popup.locator('tg-alert').getByRole('button', { name: 'Повторить проверку', exact: true }).click();
    await popup.locator('tg-alert.summary-read-error').waitFor({ state: 'hidden' });
    const buildState = structuredClone(realState); buildState.observedAt = '2026-12-14T07:02:00Z';
    const service = buildState.services.find(service => service.actions?.some(action => action.id === 'rebuild-ui')), action = service?.actions.find(action => action.id === 'rebuild-ui'); assert(action);
    service.state = 'NotStarted'; action.operation = null; action.canRun = true;
    await fixture('fixture', buildState, 'build transport перехвачен до сети'); await load();
    await page.waitForFunction(node => node.state?.observedAt === '2026-12-14T07:02:00Z' && !node.reading, await summary.elementHandle());
    await page.evaluate(() => { window.__dotCheck.allowBuild = true; });
    const web = popup.locator('.component-status').filter({ hasText: service.name });
    await web.getByRole('button', { name: action.title, exact: true }).focus(); await page.keyboard.press('Enter');
    await page.waitForFunction(() => !!window.__dotCheck.releaseBuild); await page.keyboard.press('Enter');
    assert.equal(await page.evaluate(() => window.__dotCheck.buildPosts.length), 1);
    await page.evaluate(() => { window.__dotCheck.releaseBuild(); window.__dotCheck.releaseBuild = null; });
    await web.getByRole('button', { name: 'Выполняется', exact: true }).waitFor();
    assert.equal(await summary.locator(`.service-dot[data-component="${service.name}"]`).getAttribute('data-state'), 'building');
    await shot('build-popover-client-fixture');
    await page.evaluate(({ name, id }) => { window.__dotCheck.state.services.find(service => service.name === name).actions.find(action => action.id === id).operation.state = 'Unknown'; }, { name: service.name, id: action.id });
    await load(); await web.getByText('Исход не подтверждён', { exact: true }).waitFor();
    const unknownDot = summary.locator(`.service-dot[data-component="${service.name}"]`); assert.equal(await unknownDot.getAttribute('data-state'), 'unknown'); assert.equal(await unknownDot.innerText(), '?');
    assert(await web.getByRole('button', { name: action.title, exact: true }).isDisabled()); assert(await web.getByRole('button', { name: `Запустить ${service.name}`, exact: true }).isDisabled());
    await web.getByRole('button', { name: 'Проверить', exact: true }).click(); await popup.locator('.verification-result').waitFor();
    assert.equal(await unknownDot.getAttribute('data-state'), 'unknown');
    await shot('unknown-popover-client-fixture');
    await search.click(); await popup.waitFor({ state: 'hidden' }); assert(await search.evaluate(node => node === node.getRootNode().activeElement));
    result.client = { fixedOrder: true, nativeTitles: true, stoppedRunningStartingErrorBuildUnknown: true, reducedMotion: true, lastGoodAndRetry: true, unknownFencedAfterCheck: true,
      fakePosts: await page.evaluate(() => window.__dotCheck.buildPosts), outsideClick: true };
    await page.evaluate(() => { window.__dotCheck.mode = 'real'; window.__dotCheck.allowBuild = false; document.getElementById('dot-fixture-label')?.remove(); });
    await load(); await page.waitForFunction(node => !node.reading && !node.readError && node.state?.observedAt !== '2026-12-14T07:02:00Z', await summary.elementHandle());
  }
  result.writes.push(...await page.evaluate(() => window.__dotCheck.writes));
  await page.goto(`${base}/projects/${projectId}/worktree?${new URLSearchParams({ directory: target.path })}`, { waitUntil: 'domcontentloaded', timeout: 20000 });
  const toolbar = page.locator('.worktree-plugin-actions tg-application-launch-summary');
  await toolbar.waitFor();
  await page.waitForFunction(node => node.state?.launchPresentation?.length === 5 && !node.reading, await toolbar.elementHandle());
  assert.deepEqual(await toolbar.locator('.service-dot').evaluateAll(nodes => nodes.map(node => node.dataset.component)), expected);
  await toolbar.locator('.indicator-group').click(); await toolbar.locator('.launch-popover').waitFor();
  await shot('toolbar-popover-live'); await page.keyboard.press('Escape'); await toolbar.locator('.launch-popover').waitFor({ state: 'hidden' });
  result.toolbar = true; result.writes.push(...await page.evaluate(() => window.__dotCheck.writes));
  await page.goto(`${base}/projects/${projectId}`, { waitUntil: 'domcontentloaded', timeout: 20000 });
  await search.fill(target.branch); await summary.locator('.service-dot').first().waitFor();
  await shot('final-dots-live');
  await group.click(); await popup.waitFor(); await shot('final-popover-live'); await popup.getByRole('button', { name: 'Закрыть', exact: true }).click();
  await shot('final-closed-live');
  result.writes.push(...await page.evaluate(() => window.__dotCheck.writes)); assert.deepEqual(result.writes, []); assert.deepEqual(result.errors, []);
   result.passed = true; console.log(`PASS installed ${expected.length}-dot row-tags/popover, geometry/keyboard/guards; no native commands: ` + output);
} catch (error) {
  result.passed = false; result.error = error.message;
  if (page) { try {
    result.failureUrl = page.url();
    result.failureState = await page.locator('tg-worktree-catalog').evaluateAll(nodes => nodes.map(catalog => ({
      loaded: catalog.loaded, selected: catalog.selected,
      summaries: (() => {
        const found = [], walk = root => { for (const node of root.querySelectorAll('*')) {
          if (node.localName === 'tg-application-launch-summary') found.push({ directory: node.directory, context: node.context, state: node.state, reading: node.reading, readError: node.readError, dots: node.shadowRoot?.querySelectorAll('.service-dot').length });
          if (node.shadowRoot) walk(node.shadowRoot);
        } }; walk(catalog.shadowRoot); return found;
      })(),
      rows: [...catalog.shadowRoot.querySelectorAll('.worktree-card')].map(row => ({
        tree: row.dataset.tree, text: row.textContent,
        summaries: [...row.querySelectorAll('tg-application-launch-summary')].map(node => ({
          directory: node.directory, context: node.context, state: node.state, reading: node.reading, readError: node.readError,
          dots: node.shadowRoot?.querySelectorAll('.service-dot').length
        }))
      }))
    })));
  } catch {} }
  if (page) { try { await page.screenshot({ path: join(output, 'failure-actual.png'), timeout: 5000 }); } catch {} }
  throw error;
} finally { await writeFile(join(output, 'result.json'), JSON.stringify(result, null, 2)); await browser?.close(); }
