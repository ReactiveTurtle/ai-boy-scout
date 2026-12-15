import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
import { promisify } from 'node:util';
import { execFile } from 'node:child_process';
import { checkLocalFontBrowser } from '../LocalMaterialSymbolsSmoke/check.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Run through scripts/invoke-verify.ps1.');
const live = process.argv.includes('--live');
const output = live ? resolve('artifacts/task-git-status/live') : resolve(process.argv[3] ?? 'artifacts/task-git-status/browser');
await mkdir(output, { recursive: true });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA,
  'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null });
const page = await context.newPage(); page.setDefaultTimeout(15000);
const external = [], writes = [], errors = [], evidence = [];
page.on('pageerror', error => errors.push(error.message));
await context.route('**/*', route => {
  const url = new URL(route.request().url());
  if (['http:', 'https:'].includes(url.protocol) && !['127.0.0.1', 'localhost', '[::1]'].includes(url.hostname)) {
    external.push(url.href); return route.abort();
  }
  return route.continue();
});
const region = page.getByRole('region', { name: 'Git задачи', exact: true });
const fetchButton = region.getByRole('button', { name: 'Обновить origin базы', exact: true });
const readButton = region.getByRole('button', { name: 'Обновить состояние', exact: true });
let gitPath;
await page.route('**/api/**', route => {
  if (['GET', 'HEAD', 'OPTIONS'].includes(route.request().method())) return route.continue();
  writes.push({ method: route.request().method(), path: new URL(route.request().url()).pathname });
  if (!live && new URL(route.request().url()).pathname === gitPath + '/fetch') return route.continue();
  return route.abort();
});
const cdp = await context.newCDPSession(page);
const { windowId } = await cdp.send('Browser.getWindowForTarget');
const narrow = async () => {
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 500, height: 900 } });
  await page.waitForFunction(() => innerWidth <= 650);
};
const check = async (name, scale = 1) => {
  await region.waitFor();
  const layout = await region.evaluate(el => {
    const visible = node => !!node.getClientRects().length;
    const nodes = [...el.querySelectorAll('button, code, dt, dd, p, summary')].filter(visible);
    const buttons = [...el.querySelectorAll('button')].map(node => node.getBoundingClientRect());
    return { width: innerWidth, overflow: document.documentElement.scrollWidth > innerWidth + 1,
      clipped: nodes.filter(node => node.clientWidth && (node.scrollWidth > node.clientWidth + 2 || node.scrollHeight > node.clientHeight + 2)).map(node => node.textContent),
      sizes: [...el.querySelectorAll('button, code')].filter(visible).map(node => getComputedStyle(node).fontSize),
      buttonOverlap: buttons.some((a, i) => buttons.slice(i + 1).some(b => Math.min(a.right, b.right) - Math.max(a.left, b.left) > 1 && Math.min(a.bottom, b.bottom) - Math.max(a.top, b.top) > 1)),
      aboveTabs: el.getBoundingClientRect().bottom <= document.querySelector('app-task-panels').getBoundingClientRect().top,
    };
  });
  assert.equal(layout.overflow, false, name); assert.deepEqual(layout.clipped, [], name);
  assert.equal(layout.buttonOverlap, false, name); assert.equal(layout.aboveTabs, true, name);
  assert(layout.sizes.every(size => size === `${14 * scale}px`), JSON.stringify(layout));
  evidence.push({ name, ...layout });
  await page.screenshot({ path: resolve(output, name + '.png'), fullPage: true });
};

try {
  let url = process.argv[2];
  if (live) {
    const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
    const response = await page.request.get(base + '/api/projects'); assert(response.ok());
    for (const project of await response.json()) {
      const tasks = await (await page.request.get(`${base}/api/projects/${project.id}/tasks`)).json();
      for (const task of tasks) {
        const response = await page.request.get(`${base}/api/projects/${project.id}/tasks/${task.id}/git`);
        if (response.ok() && (await response.json()).state === 'Ready') { url = `${base}/projects/${project.id}/tasks/${task.id}?panel=progress`; break; }
      }
      if (url !== '--live') break;
    }
    assert(url !== '--live', 'A task with a registered worktree is required for the installed read-only check');
  }
  assert(url?.startsWith('http'), 'Pass isolated fixture task URL or --live');
  const taskPath = new URL(url).pathname;
  gitPath = '/api' + taskPath + '/git';
  const snapshotResponse = await page.request.get(new URL(gitPath, url).href); assert(snapshotResponse.ok());
  const snapshot = await snapshotResponse.json(); assert.equal(snapshot.state, 'Ready');
  if (live) {
    const { stdout } = await promisify(execFile)('git.exe', ['-C', snapshot.worktreePath, 'rev-parse', '--abbrev-ref', 'HEAD'], { windowsHide: true });
    assert.equal(snapshot.detached ? 'HEAD' : snapshot.branch, stdout.trim(), 'Installed API branch agrees with independent real Git read');
  }
  await page.goto(url); await region.locator('.branch').waitFor();
  assert.equal(await region.locator('.branch').innerText(), snapshot.detached ? 'Detached HEAD' : snapshot.branch);
  if (snapshot.originBaseRef) assert((await region.innerText()).includes(snapshot.originBaseRef));
  if (snapshot.ahead !== null && snapshot.behind !== null)
    assert.match(await region.locator('.counts').innerText(), new RegExp(`ahead\\s+${snapshot.ahead}[\\s\\S]*behind\\s+${snapshot.behind}`));
  else {
    assert.equal(await region.locator('.counts').count(), 0, 'Unknown counts are not shown as zero');
    assert(snapshot.originError && (await region.innerText()).includes(snapshot.originError));
  }
  assert.equal(await region.locator('details').getAttribute('open'), null, 'Paths and technical details collapsed by default');
  await check(live ? 'deployed-wide' : 'real-http-wide');
  if (!live) {
    assert.equal(snapshot.ahead, 2); assert.equal(snapshot.behind, 0); assert.equal(snapshot.originFetchedAt, null);
    assert.match(await region.locator('.freshness').innerText(), /актуальность не проверена/);
    await fetchButton.click();
    await page.waitForFunction(() => document.querySelector('app-task-git .counts')?.textContent?.includes('behind 1'));
    assert.match(await region.locator('.freshness').innerText(), /Последнее получение из origin/);
    await check('real-http-after-fetch');
  }
  await region.locator('summary').click();
  assert.equal(await region.locator('dd code').innerText(), snapshot.worktreePath);
  await check(live ? 'deployed-details' : 'real-http-details');
  await region.locator('summary').click();
  for (const name of ['Задача', 'Артефакты', 'История', 'Анализ', 'Приложение', 'Сейчас']) {
    await page.getByRole('tab', { name, exact: true }).click(); assert(await region.isVisible(), name);
  }
  await narrow(); await check(live ? 'deployed-narrow' : 'real-http-narrow');
  await page.evaluate(() => document.documentElement.style.fontSize = '125%');
  await check(live ? 'deployed-enlarged-font' : 'real-http-enlarged-font', 1.25);
  await page.evaluate(() => document.documentElement.style.fontSize = '');
  if (!live) {
    // Presentation-only edge cases supplement, not replace, the real Git/HTTP flow above.
    let shown = { ...snapshot, branch: 'task/' + 'длинное-русское-название-'.repeat(9), worktreePath: 'C:\\worktrees\\' + 'очень-длинная-рабочая-папка-'.repeat(12) };
    let failed = false;
    await page.route('**' + gitPath, route => route.fulfill({ status: failed ? 503 : 200, contentType: 'application/json', body: JSON.stringify(failed ? { error: 'Проверочная недоступность Git API' } : shown) }));
    await readButton.click(); await page.waitForFunction(branch => document.querySelector('app-task-git .branch')?.textContent === branch, shown.branch);
    await check('long-branch-narrow'); await region.locator('summary').click(); await check('long-path-expanded-narrow');
    shown = { ...snapshot, originBaseRef: null, ahead: null, behind: null, originError: 'Базовая ветка не указана.' };
    await readButton.click(); await region.getByText('Базовая ветка не указана.', { exact: true }).waitFor();
    assert(await fetchButton.isDisabled()); assert.equal(await region.locator('.counts').count(), 0);
    shown = { ...snapshot, detached: true, branch: null, hasConflicts: true, operation: 'Rebase', isDirty: true };
    await readButton.click(); await region.getByText('Detached HEAD', { exact: true }).waitFor();
    assert.match(await region.locator('.state').innerText(), /конфликты/); assert.match(await region.locator('.state').innerText(), /Rebase/);
    await check('conflicted-rebase-detached');
    shown = { ...snapshot, originFetchedAt: new Date().toISOString(), originError: 'Не удалось обновить origin базы. Показана предыдущая копия.' };
    await readButton.click(); await region.getByText(shown.originError, { exact: true }).waitFor();
    await check('failed-origin-warning');
    failed = true; await readButton.click(); await region.getByRole('alert').waitFor();
    assert.equal(await region.locator('.branch').innerText(), snapshot.branch, 'HTTP failure retains last known snapshot with visible warning');
    await check('api-failure-preserves-snapshot');
    failed = false; shown = { ...snapshot, state: 'ProjectCheckout', message: 'Это основная рабочая копия проекта, не worktree задачи.', branch: null, worktreePath: null, originBaseRef: null, ahead: null, behind: null };
    await readButton.click(); await region.getByText(shown.message, { exact: true }).waitFor();
    assert.equal(await fetchButton.count(), 0); assert.equal(await region.locator('.branch').count(), 0);
    await check('main-checkout-not-task-worktree');
  }
  const localFont = await checkLocalFontBrowser(page);
  assert.deepEqual(errors, []); assert.deepEqual(external, []);
  assert.deepEqual(writes, live ? [] : [{ method: 'POST', path: gitPath + '/fetch' }]);
  await writeFile(resolve(output, 'browser-result.json'), JSON.stringify({ live, evidence, writes, errors, external, localFont, snapshot }, null, 2));
  console.log(`PASS ${live ? 'installed read-only' : 'real Git/HTTP + presentation edge cases'} task Git UI: ${evidence.length} checks; ${output}`);
} catch (error) {
  await page.screenshot({ path: resolve(output, 'failure.png'), fullPage: true }).catch(() => {});
  console.error(await region.innerText().catch(() => 'Git panel unavailable')); throw error;
} finally { await browser.close(); }
