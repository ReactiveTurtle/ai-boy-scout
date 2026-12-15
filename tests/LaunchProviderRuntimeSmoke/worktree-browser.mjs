import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [base, projectId, directory, evidence, port] = process.argv.slice(2);
assert(new URL(base).hostname === '127.0.0.1' && new URL(base).port !== '5207', 'Own fixture only, never production.');
const output = resolve(evidence, 'browser'); await mkdir(output, { recursive: true });
const endpoint = `/api/projects/${projectId}/worktree/application`, url = base + endpoint;
const routeUrl = `${base}/projects/${projectId}/worktree?${new URLSearchParams({ directory, tab: 'plugin:application-launch:tg-application-launch' })}`;
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/sidebar-concept-browser-82d47/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const errors = [], unexpectedWrites = [], checks = [], writes = [];
const get = async path => { const response = await fetch(base + path); assert(response.ok, `${path}: ${response.status}`); return response.json(); };
const control = async path => { const response = await fetch(base + '/fixture/' + path, { method: 'POST' }); assert(response.ok); };
try {
  const context = await browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  await context.route('**/*', route => {
    const request = route.request(), target = new URL(request.url());
    if (target.origin !== base) return route.abort();
    if (target.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) {
      writes.push({ path: target.pathname, method: request.method(), body: request.postDataJSON() });
      if (!target.pathname.startsWith(endpoint + '/')) { unexpectedWrites.push(target.pathname); return route.abort(); }
    }
    return route.continue();
  });
  const page = await context.newPage(); page.setDefaultTimeout(30000); page.on('pageerror', error => errors.push(error.message));
  const widget = page.locator('tg-application-launch'), start = widget.getByRole('button', { name: 'Запустить выбранное', exact: true }), stop = widget.getByRole('button', { name: 'Остановить экземпляр', exact: true });
  const refresh = widget.getByRole('button', { name: 'Перечитать', exact: true });
  const runtimePattern = `${url}?*`;
  let release, entered; const gate = new Promise(resolve => release = resolve), observed = new Promise(resolve => entered = resolve);
  const hold = async route => { entered(); await gate; await route.continue(); };
  await page.route(runtimePattern, hold); await page.goto(routeUrl, { waitUntil: 'domcontentloaded' }); await observed;
  await widget.getByRole('status', { name: 'Чтение состояния приложения', exact: true }).waitFor();
  await page.getByRole('button', { name: 'Изменения', exact: true }).waitFor();
  assert.equal(await widget.getByRole('checkbox').count(), 0); assert.equal((await get('/fixture/state')).tasks, 0);
  await shot('loading.png'); release();
  await widget.getByRole('checkbox', { name: 'Api', exact: true }).waitFor(); await page.unroute(runtimePattern, hold);
  assert(await start.isDisabled()); assert.equal(writes.length, 0);
  await widget.getByRole('checkbox', { name: /Web/ }).check();
  await widget.getByText(/Дополнительно выберите: Api/).waitFor(); assert(await start.isDisabled());
  await widget.getByRole('checkbox', { name: 'Api', exact: true }).check();
  await start.waitFor(); assert(!await start.isDisabled());
  checks.push('actual manifest/tab/slot and primary loader; navigation remains available; no default selection, no task/process or mutation on mount; explicit dependencies');

  const time = await widget.locator('.runtime-updated').getAttribute('datetime');
  let failRelease, failEntered; const failGate = new Promise(resolve => failRelease = resolve), failSeen = new Promise(resolve => failEntered = resolve);
  const failure = async route => { failEntered(); await failGate; await route.fulfill({ status: 503, json: { detail: 'Owned refresh failure' } }); };
  await page.route(runtimePattern, failure); await refresh.click(); await failSeen;
  assert.equal(await widget.getByRole('status', { name: 'Чтение состояния приложения', exact: true }).count(), 0);
  assert(await widget.getByRole('checkbox', { name: 'Api', exact: true }).isChecked()); assert.equal(await widget.locator('.runtime-updated').getAttribute('datetime'), time);
  failRelease(); await widget.getByRole('alert').filter({ hasText: 'Owned refresh failure' }).waitFor(); assert(await start.isDisabled());
  assert.equal(await widget.locator('.runtime-updated').getAttribute('datetime'), time);
  await page.unroute(runtimePattern, failure); await refresh.click(); await widget.getByRole('alert').filter({ hasText: 'Owned refresh failure' }).waitFor({ state: 'detached' });
  assert(await widget.getByRole('checkbox', { name: 'Api', exact: true }).isChecked());
  await shot('ready-wide.png');
  await start.focus(); await page.keyboard.press('Tab'); await start.focus(); await page.keyboard.press('Enter');
  await stop.waitFor(); await page.waitForFunction(() => !!document.querySelector('tg-application-launch')?.shadowRoot?.querySelector('button.danger:not(:disabled)'));
  await widget.getByText('Порты принадлежат процессу', { exact: true }).waitFor();
  assert.equal((await get('/fixture/state')).callbacks, 1);
  const response = await fetch(`http://127.0.0.1:${port}/`); assert.equal(response.status, 204);
  await widget.getByRole('button', { name: 'Вывод сервиса', exact: true }).click(); await widget.getByText('owned UI coordinator', { exact: false }).waitFor();
  await shot('running-wide.png');
  await stop.click(); await page.waitForFunction(() => !document.querySelector('tg-application-launch')?.state?.instanceId);
  checks.push('delayed/failed refresh keeps content/selection/time; real native Start by keyboard, owned TCP/HTTP204, output and exact-instance Stop; no task/process');

  const lostStart = async route => { const result = await route.fetch(); assert.equal(result.status(), 200); await route.abort('failed'); };
  await page.route(url + '/start', lostStart); await start.click();
  await widget.getByRole('alert').filter({ hasText: /Новый запуск автоматически не выполняется|Исход не подтверждён/ }).waitFor();
  await page.unroute(url + '/start', lostStart); await page.reload({ waitUntil: 'domcontentloaded' });
  await page.waitForFunction(() => !!document.querySelector('tg-application-launch')?.state?.instanceId);
  assert.equal((await get('/fixture/state')).callbacks, 2); assert(await start.isDisabled());
  await stop.click(); await page.waitForFunction(() => !document.querySelector('tg-application-launch')?.state?.instanceId);
  assert.equal((await get('/fixture/state')).callbacks, 2);
  checks.push('lost Start acknowledgement and reload reconcile by GET without second POST/callback; explicit Stop preserves original instance');

  await control('provider/false');
  let decisionRelease, decisionEntered; const decisionGate = new Promise(resolve => decisionRelease = resolve), decisionSeen = new Promise(resolve => decisionEntered = resolve);
  const delayDecision = async route => { decisionEntered(); await decisionGate; await route.continue(); };
  await page.route(url + '/decision/request', delayDecision); await start.click(); await decisionSeen;
  const question = widget.getByRole('region', { name: 'Решение по запуску', exact: true });
  await question.locator('.decision-message').waitFor();
  const actual = await get(endpoint + '?' + new URLSearchParams({ directory }));
  assert.equal(await question.locator('.decision-message').textContent(), actual.decision.message);
  await widget.locator('.runtime-summary').getByText('Нужно решение', { exact: true }).waitFor();
  assert.equal((await get('/fixture/state')).callbacks, 2);
  await shot('decision-publishing-wide.png'); decisionRelease();
  await page.waitForFunction(() => !!document.querySelector('tg-application-launch')?.decision?.value?.id); await page.unroute(url + '/decision/request', delayDecision);
  const reply = question.getByRole('textbox', { name: 'Ответ по этой попытке', exact: true });
  await reply.fill('Сначала проверить подключение; исходный текст сохраняется.');
  const lostReply = async route => { const result = await route.fetch(); assert.equal(result.status(), 200); await route.abort('failed'); };
  await page.route(url + '/decision/answer', lostReply); await question.getByRole('button', { name: 'Отложить', exact: true }).click();
  await question.getByRole('alert').waitFor(); assert.equal(await reply.inputValue(), 'Сначала проверить подключение; исходный текст сохраняется.');
  await page.unroute(url + '/decision/answer', lostReply); await question.getByRole('button', { name: 'Перечитать обращение', exact: true }).click();
  await question.getByText('Сохранённый ответ', { exact: true }).waitFor();
  assert.equal((await get('/fixture/state')).replies, 1); assert.equal((await get('/fixture/state')).callbacks, 2); assert(await start.isDisabled());
  await shot('decision-deferred-wide.png');
  await stop.click(); await page.waitForFunction(() => !document.querySelector('tg-application-launch')?.state?.instanceId);
  await control('provider/true'); await control('mode/throw'); await start.click();
  await question.getByText(/Автоматический повтор запрещён/).waitFor();
  await page.waitForFunction(() => document.querySelector('tg-application-launch')?.decision?.value?.state === 'pending');
  await question.getByRole('button', { name: 'Продолжить настройку отдельно', exact: true }).click();
  await question.getByText('Сохранённый ответ', { exact: true }).waitFor(); assert.equal((await get('/fixture/state')).callbacks, 3); assert(await start.isDisabled());
  await shot('unknown-wide.png');
  const session = await context.newCDPSession(page), { windowId } = await session.send('Browser.getWindowForTarget');
  await session.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } }); await session.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 950 } });
  await page.waitForFunction(() => innerWidth < 700);
  await question.scrollIntoViewIfNeeded(); await shot('unknown-narrow.png');
  const geometry = await widget.evaluate(node => ({ overflow: document.documentElement.scrollWidth > innerWidth + 1 || node.scrollWidth > node.clientWidth + 1,
    title: getComputedStyle(node.shadowRoot.querySelector('h2')).fontSize, input: getComputedStyle(node.shadowRoot.querySelector('textarea') ?? node.shadowRoot.querySelector('h2')).fontSize }));
  assert.equal(geometry.overflow, false); assert.equal(geometry.title, '20px');
  checks.push('full exact question visible during publication; runtime independent; addressed defer/lost reply GET recovery/draft; agree to Unknown never replays; real narrow window/typography/no overflow');
  const state = await get('/fixture/state'); assert.equal(state.tasks, 0); assert.equal(state.runs, 0); assert.equal(state.callbacks, 3);
  assert.deepEqual(unexpectedWrites, []); assert.deepEqual(errors, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, installed: false, actualPluginSlot: true, checks, writes, errors, unexpectedWrites, geometry, final: state }, null, 2));
  console.log('PASS visible Chrome application-launch worktree UI: ' + output);
  async function shot(name) { await page.screenshot({ path: join(output, name), fullPage: true }); }
} catch (error) {
  for (const page of browser.contexts().flatMap(context => context.pages())) await page.screenshot({ path: join(output, 'failure.png'), fullPage: true }).catch(() => {});
  throw error;
} finally { await browser.close(); }
