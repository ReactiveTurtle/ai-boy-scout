import assert from 'node:assert/strict';
import { mkdir, writeFile, readFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchChrome } from '../ProjectContentSmoke/chrome.mjs';
import { sizeAlertMessage } from '../../src/Plugins/GitWorktrees/Web/size-alert.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1. Run AFTER the installed screenshot, not before deployment.');
if (!process.argv[2]) throw new Error('Pass a new output directory.');
const output = resolve(process.argv[2]); await mkdir(output, { recursive: false });
const project = '37db93da-0111-4b8f-ba22-db7b003d91bb';
const root = 'http://127.0.0.1:5207', url = `${root}/projects/${project}`;
const sizesPath = `/api/plugins/git-worktrees/projects/${project}/sizes`;
const failure = 'Не удалось сохранить снимок. Проверьте доступ и свободное место; данные на экране оставлены.';
const result = { url, installed: true, browser: 'visible Google Chrome, start-maximized, viewport:null initially',
  fixture: 'Only sizes GET/refresh responses are simulated AFTER real installed capture. No backend failure or API writes.',
  checks: [], screenshots: [], blockedWrites: [], simulatedRefreshes: 0, passed: false };
const check = (condition, name) => { assert.ok(condition, name); result.checks.push(name); };
let owned, mode = 'live', releaseRefresh;
let refreshIntercepted;
const refreshAccepted = new Promise(resolve => { refreshIntercepted = resolve; });
try {
  const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? 'C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/workshop-images-browser-itr048-dc8cee/node_modules/playwright/index.mjs'));
  owned = await launchChrome(chromium, output);
  const context = await owned.browser.newContext({ viewport: null });
  const response = await context.request.get(root + sizesPath);
  assert.ok(response.ok(), 'Real installed sizes GET');
  const baseline = await response.json();
  check(baseline.loaded && Array.isArray(baseline.snapshot?.worktrees), 'Real sizes projection available');
  const hasMeasurements = baseline.snapshot.worktrees.some(row => Number.isSafeInteger(row.bytes) && row.bytes >= 0 && row.observedAt);
  check(hasMeasurements, 'Real last-good measurements exist for retention checks');
  const projection = () => {
    const data = structuredClone(baseline);
    data.error = null; data.storageError = mode === 'healthy' ? null : failure;
    if (mode === 'empty') data.snapshot.worktrees = data.snapshot.worktrees.map(row => ({ ...row, bytes: null, observedAt: null }));
    return data;
  };
  await context.route('**/api/**', async route => {
    const request = route.request(), path = new URL(request.url()).pathname;
    if (mode !== 'live' && request.method() === 'POST' && path === sizesPath + '/refresh') {
      result.simulatedRefreshes++;
      const held = new Promise(resolve => { releaseRefresh = resolve; }); refreshIntercepted();
      await held;
      return route.fulfill({ json: projection() });
    }
    if (!['GET', 'HEAD', 'OPTIONS'].includes(request.method())) {
      result.blockedWrites.push(request.url()); return route.abort();
    }
    if (mode !== 'live' && request.method() === 'GET' && path === sizesPath)
      return route.fulfill({ json: projection() });
    return route.continue();
  });
  const page = await context.newPage(); page.setDefaultTimeout(20000);
  await page.goto(url, { waitUntil: 'domcontentloaded', timeout: 20000 });
  const catalog = page.locator('tg-worktree-catalog');
  await catalog.locator('.branch-name').first().waitFor();
  const capture = async (name, target = page) => {
    const path = join(output, name + '.png'); await target.screenshot({ path, timeout: 10000 }); result.screenshots.push(path);
  };
  await capture('installed-live-before-fixture');
  const refreshRead = () => catalog.evaluate(async element => { await element.loadSizes(); await element.updateComplete; });
  mode = 'error'; await refreshRead();
  const alert = catalog.locator('tg-alert.size-read-error');
  await alert.locator('.heading').waitFor();
  check(await alert.count() === 1, 'One common size alert, not an alert per row');
  check(await alert.locator('.heading').innerText() === 'Размеры не обновлены', 'Clear short heading');
  const text = await alert.locator('.message').innerText();
  check(text.includes('Не удалось сохранить снимок.') && text.includes('актуальность не подтверждена'), 'Cause and last-good consequence visible');
  check(!text.includes('данные на экране оставлены') && !text.includes('Последние успешные замеры сохранены'), 'No duplicated preservation wording');
  check(await alert.locator('[role=status]').count() === 1, 'Warning uses polite status role');
  const before = await catalog.evaluate(element => structuredClone(element.sizes));
  await capture('fixture-alert-wide'); await capture('fixture-alert-detail', alert);
  const fonts = await alert.evaluate(element => Object.fromEntries(['.heading', '.message', 'button'].map(selector => [selector, getComputedStyle(element.shadowRoot.querySelector(selector)).fontSize])));
  result.fonts = fonts;
  check(fonts['.heading'] === '16px' && fonts['.message'] === '16px' && fonts.button === '14px', 'Standard typography 16/16/14px');
  const action = alert.getByRole('button', { name: 'Повторить обновление', exact: true });
  await action.focus();
  check(await action.evaluate(button => button.matches(':focus-visible')), 'Keyboard focus visible on recovery action');
  await page.keyboard.press('Enter');
  await alert.getByRole('button', { name: 'Запрашиваем обновление', exact: true }).waitFor();
  await Promise.race([refreshAccepted, new Promise((_, reject) => setTimeout(() => reject(new Error('Fixture refresh was not intercepted')), 10000))]);
  check(await alert.locator('button').isDisabled(), 'Repeat disabled while the original request is delayed');
  await alert.locator('button').evaluate(button => { button.click(); button.click(); });
  check(result.simulatedRefreshes === 1, 'Repeated clicks do not send another refresh');
  const search = catalog.getByRole('searchbox', { name: 'Поиск worktree' });
  await search.fill('main');
  check(await search.inputValue() === 'main', 'Independent input remains usable during retry');
  check(await alert.count() === 1, 'Sending retry does not optimistically hide the error');
  await capture('fixture-alert-pending');
  assert.ok(releaseRefresh, 'Fixture refresh route reached'); releaseRefresh(); releaseRefresh = null;
  await action.waitFor();
  check(!await alert.locator('button').isDisabled(), 'Failure releases only the local retry action');
  const after = await catalog.evaluate(element => structuredClone(element.sizes));
  assert.deepEqual(after, before); result.checks.push('Last-good values and successful timestamps unchanged after failed retry');
  check(await search.inputValue() === 'main', 'Retry preserves search input');
  await search.fill('');

  mode = 'empty'; await refreshRead();
  check((await alert.locator('.message').innerText()).includes('Успешных замеров пока нет.'), 'Queue metadata is not misrepresented as previous successful measurements');
  check(!(await alert.locator('.message').innerText()).includes('Показаны последние'), 'No false last-good claim before first measurement');
  await capture('fixture-alert-no-measurements', alert);
  mode = 'error'; await refreshRead();
  for (const [tone, role] of [['error', 'alert'], ['info', 'status'], ['success', 'status'], ['warning', 'status']]) {
    await alert.evaluate(async (element, tone) => { element.tone = tone; await element.updateComplete; }, tone);
    check(await alert.locator(`[role=${role}]`).count() === 1, 'Shared component role for ' + tone);
  }
  await page.emulateMedia({ reducedMotion: 'reduce' });
  await page.setViewportSize({ width: 560, height: 1000 });
  await alert.scrollIntoViewIfNeeded();
  const layout = await alert.evaluate(element => {
    const root = element.shadowRoot, box = root.querySelector('.alert').getBoundingClientRect();
    const message = root.querySelector('.message').getBoundingClientRect(), button = root.querySelector('button').getBoundingClientRect();
    return { width: box.width, right: box.right, viewport: innerWidth, buttonBelow: button.top >= message.bottom,
      font: getComputedStyle(root.querySelector('.message')).fontSize,
      noTextOverflow: ['.copy', '.heading', '.message', 'button'].every(selector => { const node = root.querySelector(selector); return node.scrollWidth <= node.clientWidth + 1; }) };
  });
  result.narrow = layout;
  check(layout.buttonBelow && layout.noTextOverflow && layout.right <= layout.viewport + 1 && layout.font === '16px', 'Narrow: action below text, readable font, no clipping');
  await capture('fixture-alert-narrow'); await capture('fixture-alert-narrow-detail', alert);
  mode = 'healthy'; await refreshRead();
  check(await alert.count() === 0, 'Alert clears only after a confirmed healthy source read');
  await context.close();

  check(!sizeAlertMessage(failure, { worktrees: [{ bytes: null, observedAt: null }] }).includes('Показаны'), 'Presentation model rejects empty measurements');
  check(sizeAlertMessage('Другой конкретный сбой', baseline.snapshot).startsWith('Другой конкретный сбой\n'), 'Unknown causes are preserved, not reclassified');
  const rulesSource = await readFile('src/TodoGraph.Api/Workshop/WorkshopFileTools.cs', 'utf8');
  const sdk = await readFile('src/Plugins/UI/sdk.mjs', 'utf8'), guidance = await readFile('docs/todograph-plugins.md', 'utf8');
  check(rulesSource.includes('"src/Plugins/UI/sdk.mjs"') && rulesSource.includes('"docs/todograph-plugins.md"') && sdk.includes('Inline alert v1') && guidance.includes('UI-001 v1'), 'Actual owner_rules fixed input files contain alert guidance (source check, not a live workshop session)');
  check(result.blockedWrites.length === 0, 'No unexpected API writes attempted; refresh stayed inside browser fixture');
  const finalContext = await owned.browser.newContext({ viewport: null });
  await finalContext.route('**/api/**', route => ['GET', 'HEAD', 'OPTIONS'].includes(route.request().method()) ? route.continue() : route.abort());
  const finalPage = await finalContext.newPage();
  await finalPage.goto(url, { waitUntil: 'domcontentloaded', timeout: 20000 });
  await finalPage.locator('tg-worktree-catalog .branch-name').first().waitFor();
  await capture('installed-live-final', finalPage);
  result.passed = true;
  console.log('PASS shared alert operational UI checks: ' + result.checks.length + '; real backend failure/retry NOT tested. ' + output);
} catch (error) { result.error = error.stack; throw error; }
finally {
  releaseRefresh?.();
  await writeFile(join(output, 'result.json'), JSON.stringify(result, null, 2));
  await owned?.close();
}
