import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchChrome } from './chrome.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const [projectId, directory, expectedVersion = '1.3.4'] = process.argv.slice(2);
const basicHeader = process.argv.includes('--basic-header');
assert(/^[a-f0-9-]{36}$/i.test(projectId ?? '') && directory, 'Pass an existing project UUID and absolute worktree root.');
const base = 'http://127.0.0.1:5207', output = resolve('artifacts/external-chat/installed-feed-' + Date.now());
await mkdir(output, { recursive: true }); console.log('Installed feed evidence: ' + output);
async function read(path) {
  const response = await fetch(base + path, { signal: AbortSignal.timeout(60000) });
  assert(response.ok, path + ': ' + response.status); return response.json();
}
const catalog = await read('/api/plugins');
assert(catalog.plugins.some(item => item.id === 'development-chat' && item.version === expectedVersion));
const prefix = `/api/plugins/development-chat/projects/${projectId}/external/`;
const connection = await read(prefix + 'connection?' + new URLSearchParams({ directory }));
assert(connection.linkId, 'No saved connection. This check never attaches or changes it.');
const link = await read(prefix + 'links/' + connection.linkId);
await writeFile(resolve(output, 'preflight.json'), JSON.stringify({ expectedVersion, projectId, directory, connection, session: link.session, readOnly: true }, null, 2));
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/workshop-images-browser-itr048-dc8cee/node_modules/playwright/index.mjs')));
// Measured installed session reads exceeded30s while history/permissions took14–19s.
// Keep Chrome attach bounded15s; allow existing host scope/native reads to finish.
const watchdog = setTimeout(() => { console.error('Bounded installed feed check timed out: ' + output); process.exit(2); }, 360000);
let browser, page;
const errors = [], writes = [], images = [], timings = [], requests = new Map();
try {
  // Explicit ordinary visible Chrome, a dedicated owned profile; no browser fallback.
  process.env.EXTERNAL_CHAT_CHROME_MODE = 'normal';
  browser = await launchChrome(chromium, output);
  const context = await browser.newContext({ viewport: null }); page = await context.newPage();
  page.setDefaultTimeout(60000); page.setDefaultNavigationTimeout(30000);
  page.on('pageerror', error => errors.push(error.message));
  page.on('request', request => { if (request.url().startsWith(base + '/api/')) requests.set(request, Date.now()); });
  page.on('response', response => {
    const request = response.request(), start = requests.get(request);
    if (start) { timings.push({ path: new URL(request.url()).pathname, status: response.status(), milliseconds: Date.now() - start }); requests.delete(request); }
  });
  await page.route('**/api/**', route => {
    if (['GET', 'HEAD', 'OPTIONS'].includes(route.request().method())) return route.continue();
    writes.push(route.request().method() + ' ' + route.request().url()); return route.abort('blockedbyclient');
  });
  await page.goto(base + `/projects/${projectId}/worktree?` + new URLSearchParams({ directory }), { waitUntil: 'domcontentloaded' });
  const work = page.getByRole('button', { name: /^Работа и процессы/ });
  await work.waitFor(); await work.click();
  const parent = page.locator('tg-development-chat').filter({ visible: true }), chat = parent.locator('tg-external-chat');
  await chat.locator('.message').first().waitFor({ timeout: 90000 });
  if (['1.3.3', '1.3.4'].includes(expectedVersion)) await chat.getByRole('heading', { name: link.session.title, exact: true }).waitFor({ timeout: 90000 });
  await page.bringToFront();
  const geometry = await chat.evaluate(host => {
    const root = host.shadowRoot, sample = root.querySelector('.message.assistant');
    const css = getComputedStyle(sample), body = root.querySelector('.message .markdown'), tool = root.querySelector('.tool');
    return { viewport: { width: innerWidth, height: innerHeight }, messages: root.querySelectorAll('.message').length,
      overflow: document.documentElement.scrollWidth > innerWidth + 1,
      assistantBackground: css.backgroundColor, assistantBorder: css.borderLeftWidth,
      bodySize: body ? getComputedStyle(body).fontSize : null, toolSize: tool ? getComputedStyle(tool).fontSize : null,
      tools: [...root.querySelectorAll('.tool-name')].map(node => node.textContent) };
  });
  assert.equal(geometry.overflow, false);
  assert.equal(geometry.assistantBackground, 'rgba(0, 0, 0, 0)'); assert.equal(geometry.assistantBorder, '0px');
  if (geometry.bodySize) assert.equal(geometry.bodySize, '16px');
  if (geometry.toolSize) assert.equal(geometry.toolSize, '14px');
  assert(geometry.tools.length > 0 && geometry.tools.every(name => name.trim() && name !== 'Инструмент'), 'Native tool names must be shown.');
  async function screenshot(name) { const file = resolve(output, name + '.png'); await page.screenshot({ path: file, timeout: 15000 }); images.push(file); }
  let compactHeader = null;
  if (['1.3.3', '1.3.4'].includes(expectedVersion)) {
    assert.equal(await parent.locator('.chat-header').count(), 0, 'No duplicate native parent header.');
    assert.equal(await chat.locator('.session-heading h2').innerText(), link.session.title);
    assert.equal(await chat.locator('.session-context, .provenance, .session-heading code').count(), 0);
    assert.equal(await chat.getByText('Прямой чат', { exact: true }).count(), 0);
    await parent.getByRole('button', { name: 'История и процессы TodoGraph', exact: true }).waitFor();
    await parent.getByRole('button', { name: 'Развернуть чат', exact: true }).waitFor();
    compactHeader = await chat.evaluate(host => ({ height: host.shadowRoot.querySelector('.session-heading').getBoundingClientRect().height,
      contextHeight: host.shadowRoot.querySelector('.context-area').getBoundingClientRect().height,
      transcriptHeight: host.shadowRoot.querySelector('.transcript').getBoundingClientRect().height,
      titleSize: getComputedStyle(host.shadowRoot.querySelector('.session-heading h2')).fontSize }));
    assert(compactHeader.height <= 96, 'The main header should be one compact row at the actual maximized window.');
    assert.equal(compactHeader.titleSize, '20px');
    await screenshot('native-header-compact');
    const composer = chat.getByRole('textbox', { name: 'Сообщение в OpenCode', exact: true }), draft = await composer.inputValue();
    const scratch = 'Проверка сохранности черновика — не отправлять'; await composer.fill(scratch);
    await chat.getByRole('button', { name: 'Настройки', exact: true }).click();
    const details = chat.getByRole('region', { name: 'Текущее подключение', exact: true });
    await details.waitFor(); assert.equal(await details.locator('code').innerText(), link.session.sessionId);
    assert.equal(await details.locator('[data-directory=worktree]').innerText(), directory);
    if (link.session.nativeDirectory !== directory) assert.equal(await details.locator('[data-directory=session]').innerText(), link.session.nativeDirectory);
    await details.getByText('Подключение не переносит сессию.', { exact: false }).waitFor();
    await screenshot('native-header-settings');
    if (expectedVersion === '1.3.4') {
      const candidate = chat.getByRole('textbox', { name: 'Session ID OpenCode', exact: true });
      const originalCandidate = await candidate.inputValue(); await candidate.fill('ses_header_candidate_fixture');
      await chat.getByRole('button', { name: 'Вернуться к переписке', exact: true }).click();
      await chat.getByRole('button', { name: 'Настройки', exact: true }).click();
      assert.equal(await candidate.inputValue(), 'ses_header_candidate_fixture', 'Settings navigation must preserve an unsubmitted session ID.');
      await candidate.fill(originalCandidate); compactHeader.candidatePreserved = true;
    }
    await chat.getByRole('button', { name: 'Вернуться к переписке', exact: true }).click();
    assert.equal(await composer.inputValue(), scratch); await composer.fill(draft);
    compactHeader.settingsRoundTrip = true; compactHeader.draftPreserved = true;
    if (!basicHeader) {
    // Controlled read-only rendering states. Never start or archive the real session.
    const linkPattern = base + prefix + 'links/' + connection.linkId;
    for (const [state, label] of [['Running', 'Агент работает'], ['Archived', 'Архив']]) {
      const fixture = route => route.fulfill({ json: { ...link, session: { ...link.session, state } } });
      await page.route(linkPattern, fixture);
      await chat.getByRole('button', { name: 'Обновить чат OpenCode', exact: true }).click();
      await chat.locator('.session-heading .state').filter({ hasText: label }).waitFor();
      await page.unroute(linkPattern, fixture);
    }
    const historyPattern = linkPattern + '/messages*';
    const errorFixture = route => route.fulfill({ status: 503, json: { error: 'Контролируемая ошибка чтения истории для проверки шапки' } });
    await page.route(historyPattern, errorFixture);
    await chat.getByRole('button', { name: 'Обновить чат OpenCode', exact: true }).click();
    await chat.getByRole('alert').filter({ hasText: 'История не обновлена' }).waitFor();
    await page.waitForFunction(host => !host.reading, await chat.elementHandle());
    const lastGood = await chat.locator('.last-updated').getAttribute('datetime');
    await chat.getByRole('button', { name: 'Обновить чат OpenCode', exact: true }).click();
    await page.waitForFunction(host => !host.reading, await chat.elementHandle());
    assert.equal(await chat.locator('.last-updated').getAttribute('datetime'), lastGood, 'Read errors must preserve actual last-good time.');
    assert(await chat.locator('.message').count() >= geometry.messages, 'Read error must preserve the transcript.');
    await screenshot('native-header-read-error');
    await page.unroute(historyPattern, errorFixture);
    await chat.getByRole('button', { name: 'Обновить чат OpenCode', exact: true }).click();
    await page.waitForFunction(host => !host.reading && !host.readError, await chat.elementHandle());
    if (link.session.state === 'Idle') await chat.locator('.session-heading .state').filter({ hasText: /Агент работает|Архив/ }).waitFor({ state: 'hidden' });
    compactHeader.controlledRenderingStates = ['Running', 'Archived', 'ReadErrorWithLastGood', 'Recovered'];
    } else compactHeader.controlledRenderingStates = 'Not run live; covered by isolated browser fixture';
    await writeFile(resolve(output, 'header-result.json'), JSON.stringify({ passed: true, scope: 'Header/settings navigation', expectedVersion, compactHeader, writes, errors, images }, null, 2));
  }
  await screenshot('native-feed-latest');
  const prose = chat.locator('.message').filter({ has: page.locator('.markdown') }).last();
  if (await prose.count()) { await prose.scrollIntoViewIfNeeded(); await screenshot('native-feed-answer'); }
  const failed = chat.locator('.tool-failed').last();
  if (await failed.count()) { await failed.scrollIntoViewIfNeeded(); await screenshot('native-feed-tool-error'); }
  let olderPages = 0;
  for (; olderPages < 3 && !await chat.locator('.message.input').count(); olderPages++) {
    const previous = chat.getByRole('button', { name: 'Предыдущие сообщения OpenCode', exact: true });
    if (!await previous.count()) break;
    const count = await chat.locator('.message').count();
    await previous.scrollIntoViewIfNeeded(); await previous.click();
    await page.waitForFunction(({ host, count }) => host.shadowRoot.querySelectorAll('.message').length > count,
      { host: await chat.elementHandle(), count });
  }
  const incoming = chat.locator('.message.input').last();
  let inputGeometry = null;
  if (await incoming.count()) {
    await incoming.scrollIntoViewIfNeeded();
    inputGeometry = await incoming.evaluate(node => {
      const css = getComputedStyle(node), body = node.querySelector('.markdown');
      return { background: css.backgroundColor, border: css.borderLeftWidth, bodySize: body ? getComputedStyle(body).fontSize : null,
        role: node.querySelector('.meta strong').textContent, overflow: node.scrollWidth > node.clientWidth + 1 };
    });
    assert.equal(inputGeometry.background, 'rgb(244, 246, 243)'); assert.equal(inputGeometry.border, '0px');
    assert.equal(inputGeometry.role, 'Входное сообщение'); assert.equal(inputGeometry.overflow, false);
    if (inputGeometry.bodySize) assert.equal(inputGeometry.bodySize, '16px');
    await screenshot('native-feed-incoming');
  }
  assert.deepEqual(writes, []); assert.deepEqual(errors, []);
  const current = await read(prefix + 'connection?' + new URLSearchParams({ directory }));
  assert.deepEqual(current, connection, 'The saved connection must remain unchanged.');
  await writeFile(resolve(output, 'result.json'), JSON.stringify({ passed: true, scope: basicHeader ? 'Actual installed feed/header/settings only' : 'Actual installed feed plus controlled rendering states', readOnly: true, projectId, directory, expectedVersion, geometry, compactHeader, inputGeometry, olderPages, writes, errors, images, timings }, null, 2));
  console.log('PASS actual installed feed; no attach, prompts or permission replies. ' + output);
} catch (error) {
  if (page) {
    try { const file = resolve(output, 'failure.png'); await page.screenshot({ path: file, timeout: 5000 }); images.push(file); } catch { }
  }
  await writeFile(resolve(output, 'failure.json'), JSON.stringify({ error: error.stack, url: page?.url(), writes, errors, images, timings, pending: [...requests.keys()].map(request => new URL(request.url()).pathname) }, null, 2));
  throw error;
} finally {
  if (browser) await browser.close();
  clearTimeout(watchdog);
}
