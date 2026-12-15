import assert from 'node:assert/strict';
import { writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [base, project, output, seeded] = process.argv.slice(2);
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const errors = [], writes = [], diagnostics = [], pendingRequests = new Map();
const event = (kind, detail = '') => diagnostics.push({ at: new Date().toISOString(), kind, detail });
browser.on('disconnected', () => event('browser-disconnected'));
try {
  const context = await browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  context.on('close', () => event('context-closed'));
  await context.route('**/*', route => {
    const request = route.request(), url = new URL(request.url());
    if (url.origin !== base) return route.abort();
    if (!['GET', 'HEAD', 'OPTIONS'].includes(request.method())) {
      if (url.pathname === '/fixture/next-create-loss') return route.continue();
      if (!url.pathname.startsWith('/api/plugins/session-manager/projects/' + project + '/creations')) return route.abort();
      writes.push({ path: url.pathname, body: request.postDataJSON() });
    }
    return route.continue();
  });
  const page = await context.newPage(); page.setDefaultTimeout(20000); page.on('pageerror', error => errors.push(error.message));
  page.on('close', () => event('page-closed')); page.on('crash', () => event('page-crashed'));
  page.on('console', message => { if (message.type() === 'error') event('console-error', message.text()); });
  page.on('request', request => pendingRequests.set(request, { url: request.url(), method: request.method() }));
  page.on('requestfinished', request => pendingRequests.delete(request));
  page.on('requestfailed', request => { event('request-failed', { url: request.url(), failure: request.failure() }); pendingRequests.delete(request); });
  await page.goto(base + '/extensions/session-manager');
  const panel = page.locator('tg-session-manager'); await panel.locator(`[data-chat-id="${seeded}"]`).waitFor();
  await panel.getByRole('button', { name: 'Новая сессия', exact: true }).click();
  const form = panel.locator('tg-user-session-create');
  const title = form.getByRole('textbox', { name: 'Название сессии', exact: true });
  const projectField = form.getByRole('combobox', { name: 'Проект', exact: true });
  const directoryField = form.getByRole('combobox', { name: 'Рабочая копия', exact: true });
  const modelField = form.getByRole('combobox', { name: 'Модель', exact: true });
  await title.fill('Новая сессия из видимого Chrome');
  let releaseDirectories; const directoriesGate = new Promise(resolve => releaseDirectories = resolve);
  const directoryPattern = base + '/api/plugins/session-manager/projects/' + project + '/creation-directories';
  const delayedDirectories = async route => { await directoriesGate; await route.continue(); };
  await page.route(directoryPattern, delayedDirectories);
  await projectField.selectOption(project);
  await form.getByRole('status', { name: 'Загрузка рабочих копий', exact: true }).waitFor();
  await title.fill('Новая сессия: название редактируется во время загрузки');
  await panel.locator(`[data-chat-id="${seeded}"]`).click(); await panel.locator('.conversation h2').getByText('Служебная сессия — только просмотр', { exact: true }).waitFor();
  assert(await title.isEditable(), 'Independent title blocked by directory load');
  assert(await form.getByRole('button', { name: 'Создать пустую сессию', exact: true }).isDisabled());
  await screenshot('directories-loading.png');
  releaseDirectories(); await page.waitForFunction(() => document.querySelector('tg-session-manager').shadowRoot.querySelector('tg-user-session-create').directories?.length > 0);
  await page.unroute(directoryPattern, delayedDirectories);
  const modelPattern = base + '/api/plugins/session-manager/projects/' + project + '/creation-models?*';
  const failModels = route => route.fulfill({ status: 503, json: { detail: 'Owned model catalog failure' } });
  await page.route(modelPattern, failModels); await directoryField.selectOption(output);
  await form.getByRole('button', { name: 'Повторить модели', exact: true }).waitFor();
  assert.equal(await title.inputValue(), 'Новая сессия: название редактируется во время загрузки');
  assert.equal(await directoryField.inputValue(), output); await screenshot('models-error.png');
  await page.unroute(modelPattern, failModels);
  let releaseModels; const modelsGate = new Promise(resolve => releaseModels = resolve);
  const delayedModels = async route => { await modelsGate; await route.continue(); };
  await page.route(modelPattern, delayedModels); await form.getByRole('button', { name: 'Повторить модели', exact: true }).click();
  await form.getByRole('status', { name: 'Загрузка моделей', exact: true }).waitFor(); assert(await title.isEditable());
  await screenshot('models-loading.png'); releaseModels();
  await page.waitForFunction(() => document.querySelector('tg-session-manager').shadowRoot.querySelector('tg-user-session-create').models?.length > 0);
  await page.unroute(modelPattern, delayedModels);
  await modelField.selectOption('fixture/chat'); await form.getByRole('combobox', { name: 'Режим модели', exact: true }).selectOption('high');
  await title.fill('Пользовательская сессия — проверка создания без запуска модели');
  await form.locator('.selection-details summary').click();
  assert.equal(await form.locator('.selection-details code').textContent(), output);
  await screenshot('selected-parameters-wide.png', form.locator('.selection-details'));
  await form.locator('.selection-details summary').click();
  await title.focus(); await title.press('Tab'); assert(await projectField.evaluate(node => node.matches(':focus-visible')), 'Keyboard focus not visible');
  await geometry(); await screenshot('form-wide.png');
  { const cdp = await context.newCDPSession(page); const { windowId } = await cdp.send('Browser.getWindowForTarget'); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } }); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 1080, height: 900 } }); await cdp.detach(); await page.waitForFunction(() => innerWidth > 650 && innerWidth <= 1100); }
  await geometry(); await screenshot('form-medium.png'); await maximize();
  const before = (await (await fetch(base + '/fixture/counts')).json()).newSessions;
  const creationPattern = base + '/api/plugins/session-manager/projects/' + project + '/creations';
  let releaseCreate; const createGate = new Promise(resolve => releaseCreate = resolve);
  const delayedCreate = async route => { await createGate; await route.continue(); };
  await page.route(creationPattern, delayedCreate);
  await form.getByRole('button', { name: 'Создать пустую сессию', exact: true }).click();
  await form.getByRole('status', { name: 'Создание / проверка исходного запроса', exact: true }).waitFor();
  const intent = await form.evaluate(node => node.intent); assert(intent.requestId);
  // Navigation stays usable while the local mutation is pending; its late result must not steal selection.
  const another = panel.locator(`.session-row:not([data-chat-id="${seeded}"])`).first(); const otherId = await another.getAttribute('data-chat-id');
  await another.click(); assert.equal(await panel.evaluate(node => node.selected.chatId), otherId);
  assert(await title.isDisabled()); await screenshot('create-pending.png');
  releaseCreate(); await form.getByText('Сессия создана. Модель не запускалась.', { exact: true }).waitFor(); await page.unroute(creationPattern, delayedCreate);
  assert.equal(await panel.evaluate(node => node.selected.chatId), otherId, 'Late create changed the selected chat');
  assert.equal((await (await fetch(base + '/fixture/counts')).json()).newSessions, before + 1);
  await form.getByRole('button', { name: 'Открыть созданную сессию', exact: true }).click(); await panel.getByText('Сообщений пока нет', { exact: true }).waitFor();
  await screenshot('created-wide.png');
  await page.reload(); await panel.getByRole('button', { name: 'Новая сессия', exact: true }).click();
  await form.getByText('Сессия создана. Модель не запускалась.', { exact: true }).waitFor();
  assert.equal(await form.evaluate(node => node.intent.requestId), intent.requestId, 'Reload lost original request identity');
  assert.equal((await (await fetch(base + '/fixture/counts')).json()).newSessions, before + 1, 'Reload created another native session');
  await narrow(); await geometry(); await screenshot('created-narrow.png', form.locator('.receipt'));
  await form.getByRole('button', { name: 'Создать ещё', exact: true }).click(); await title.fill('Повтор после потерянного HTTP-ответа');
  const failCreate = route => route.fulfill({ status: 503, json: { detail: 'Owned HTTP failure before server admission' } });
  await page.route(creationPattern, failCreate);
  await form.getByRole('button', { name: 'Создать пустую сессию', exact: true }).click(); await form.getByRole('alert').waitFor();
  const retryIntent = await form.evaluate(node => node.intent); assert(retryIntent.requestId !== intent.requestId);
  await page.unroute(creationPattern, failCreate); await screenshot('request-error-narrow.png');
  await form.getByRole('button', { name: 'Проверить / повторить сохранённую отправку', exact: true }).click();
  await panel.getByText('Сообщений пока нет', { exact: true }).waitFor();
  await panel.getByRole('button', { name: 'Новая сессия', exact: true }).click();
  await form.getByText('Сессия создана. Модель не запускалась.', { exact: true }).waitFor();
  assert.equal(await form.evaluate(node => node.intent.requestId), retryIntent.requestId);
  assert.equal((await (await fetch(base + '/fixture/counts')).json()).newSessions, before + 2);
  await form.getByRole('button', { name: 'Создать ещё', exact: true }).click(); await title.fill('Адресное восстановление после потерянного native-ответа');
  await context.request.post(base + '/fixture/next-create-loss');
  await form.getByRole('button', { name: 'Создать пустую сессию', exact: true }).click();
  await form.getByRole('button', { name: 'Повторить исходный запрос', exact: true }).waitFor();
  const waiting = await form.evaluate(node => node.creation);
  assert(waiting.decisionId && !waiting.decisionUndelivered); await screenshot('ainbox-waiting-narrow.png', form.locator('.receipt'));
  await form.getByRole('button', { name: 'Повторить исходный запрос', exact: true }).click();
  await panel.getByText('Сообщений пока нет', { exact: true }).waitFor();
  assert.equal((await (await fetch(base + '/fixture/counts')).json()).newSessions, before + 3, 'AInbox retry duplicated native session');
  await panel.getByRole('button', { name: 'Новая сессия', exact: true }).click();
  await form.getByText('Сессия создана. Модель не запускалась.', { exact: true }).waitFor();
  await form.getByRole('button', { name: 'Создать ещё', exact: true }).click(); await title.fill('Отмена повтора не удаляет возможный чат');
  await context.request.post(base + '/fixture/next-create-loss');
  await form.getByRole('button', { name: 'Создать пустую сессию', exact: true }).click();
  await form.getByRole('button', { name: 'Отменить повтор', exact: true }).click();
  await form.getByText('Повтор создания отменён.', { exact: false }).waitFor();
  assert.equal((await (await fetch(base + '/fixture/counts')).json()).newSessions, before + 4);
  await screenshot('ainbox-cancelled-narrow.png', form.locator('.receipt'));
  await maximize(); await form.getByRole('button', { name: 'Новый запрос', exact: true }).click(); await title.fill('Новая пользовательская сессия'); await screenshot('final.png');
  assert.deepEqual(errors, []);
  await writeFile(join(output, 'browser-result.json'), JSON.stringify({ passed: true, errors, writes, independentLoading: true, preserveDraft: true, noLateNavigation: true, noDuplicateOnReload: true, stableRetryIdentity: true }, null, 2));
  console.log('PASS visible Chrome user creation: staged loading, title/navigation responsive, model error/retry, create, selection race, reload, original request retry, wide/narrow. ' + output);
  async function screenshot(name, target = null) { if (target) await target.scrollIntoViewIfNeeded(); else await panel.evaluate(node => { for (let p = node.parentElement; p; p = p.parentElement) if (p.scrollHeight > p.clientHeight) p.scrollTop = 0; }); await page.screenshot({ path: join(output, name) }); }
  async function geometry() {
    const data = await form.evaluate(node => {
      const fields = node.shadowRoot.querySelector('.fields'), title = fields.querySelector('input'), project = fields.querySelector('select');
      return { input: [...node.shadowRoot.querySelectorAll('input,select')].map(field => parseFloat(getComputedStyle(field).fontSize)), overflow: document.documentElement.scrollWidth > innerWidth + 1,
        fullTitleRow: title.getBoundingClientRect().width >= fields.getBoundingClientRect().width - 1,
        parametersBelow: title.getBoundingClientRect().bottom < project.getBoundingClientRect().top,
        titleFits: innerWidth <= 1100 || title.scrollWidth <= title.clientWidth + 1 };
    });
    assert(!data.overflow, JSON.stringify(data)); assert(data.input.every(size => size === 16));
    assert(data.fullTitleRow && data.parametersBelow && data.titleFits, JSON.stringify(data));
  }
  async function narrow() { const cdp = await context.newCDPSession(page); const { windowId } = await cdp.send('Browser.getWindowForTarget'); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } }); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } }); await cdp.detach(); await page.waitForFunction(() => innerWidth < 600); }
  async function maximize() { const cdp = await context.newCDPSession(page); const { windowId } = await cdp.send('Browser.getWindowForTarget'); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } }); await cdp.detach(); await page.waitForFunction(() => innerWidth > 900); }
} catch (error) {
  for (const page of browser.contexts().flatMap(context => context.pages())) await page.screenshot({ path: join(output, 'failure.png') }).catch(captureError => event('capture-failed', captureError.message));
  await writeFile(join(output, 'browser-failure.json'), JSON.stringify({ error: error.message, errors, diagnostics, pendingRequests: [...pendingRequests.values()], connected: browser.isConnected(), contexts: browser.contexts().length }, null, 2));
  throw error;
} finally { await browser.close(); }
