import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [destination, expectedVersion, project = '58fdc758-a4ff-41f7-b9c0-dae4ed019fc1'] = process.argv.slice(2);
assert(destination && expectedVersion, 'Usage: current-ui.mjs <NEW-output> <installed-version> [projectId]');
const output = resolve(destination), base = 'http://127.0.0.1:5207';
await mkdir(output, { recursive: false });
let context;
const checks = [], errors = [], blockedWrites = [];
let projectId = null;
try {
  const response = await fetch(base + '/api/plugins', { signal: AbortSignal.timeout(10000) });
  assert(response.ok);
  const catalog = await response.json();
  assert.equal(catalog.plugins.find(plugin => plugin.id === 'git-worktrees')?.version, expectedVersion);
  const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? 'C:/Users/denis.aktuganov/AppData/Local/npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs'));
  context = await chromium.launchPersistentContext(join(output, 'owned-profile'), {
    channel: 'chrome', headless: false, viewport: null, args: ['--start-maximized'], timeout: 15000,
  });
  await context.route('**/api/**', route => {
    if (!['GET', 'HEAD', 'OPTIONS'].includes(route.request().method())) {
      blockedWrites.push({ method: route.request().method(), url: route.request().url() });
      return route.abort();
    }
    return route.continue();
  });
  const page = context.pages()[0] ?? await context.newPage();
  page.setDefaultTimeout(10000);
  page.on('pageerror', error => errors.push(error.message));
  const shot = name => page.screenshot({ path: join(output, name + '.png'), timeout: 8000 });
  async function checkButton(button, pressed, iconOnly = false) {
    await page.waitForFunction(({ node, pressed }) => node?.getAttribute('aria-pressed') === String(pressed), { node: await button.elementHandle(), pressed });
    assert.equal(await button.getAttribute('aria-pressed'), String(pressed));
    const text = (await button.innerText()).replace('push_pin', '').trim();
    assert.equal(text, iconOnly ? '' : pressed ? 'Открепить' : 'Закрепить');
    if (iconOnly) assert.equal(await button.getAttribute('title'), pressed ? 'Открепить' : 'Закрепить');
    assert((await button.getAttribute('aria-label')).startsWith(pressed ? 'Открепить ' : 'Закрепить '));
    assert(await button.evaluate(node => parseFloat(getComputedStyle(node).fontSize) >= 14));
  }
  if (!process.env.PIN_WORKTREES_ONLY) {
  await page.goto(base, { waitUntil: 'domcontentloaded', timeout: 15000 });
  const projectRows = page.locator('.project-card');
  await projectRows.first().waitFor();
  projectId = await projectRows.last().getAttribute('data-project-id');
  const projectPin = page.locator(`[data-project-id=${JSON.stringify(projectId)}] .pin-action`);
  await checkButton(projectPin, false);
  await projectPin.click();
  await checkButton(projectPin, true);
  assert.equal(await projectRows.first().getAttribute('data-project-id'), projectId);
  assert.equal(new URL(page.url()).pathname, '/');
  await projectPin.focus(); await page.keyboard.press('Space'); await checkButton(projectPin, false);
  await page.keyboard.press('Enter'); await checkButton(projectPin, true);
  await page.reload({ waitUntil: 'domcontentloaded' }); await projectPin.waitFor(); await checkButton(projectPin, true);
  await shot('projects-current');
  checks.push('Projects: native click/Space/Enter, labels/pressed state, pin-first/reload, no navigation');
  }

  await page.goto(`${base}/projects/${project}`, { waitUntil: 'domcontentloaded', timeout: 15000 });
  const widget = page.locator('tg-worktree-catalog'), trees = widget.locator('.worktree-card[data-tree]');
  await trees.first().waitFor();
  const path = await trees.last().getAttribute('data-tree');
  const row = widget.locator(`[data-tree=${JSON.stringify(path)}]`), pin = row.locator('.pin-action');
  await checkButton(pin, false, true);
   assert(await pin.evaluate(node => node.classList.contains('copy-value') && node.nextElementSibling?.classList.contains('worktree-name')));
   assert.equal(await row.locator('.pin-action').count(), 1);
  await pin.click(); await checkButton(pin, true, true);
  assert.equal(await trees.first().getAttribute('data-tree'), path);
  await pin.focus(); await page.keyboard.press('Space'); await checkButton(pin, false, true);
  assert(await pin.evaluate(node => node === node.getRootNode().activeElement), 'Focus lost after reorder');
  await page.keyboard.press('Enter'); await checkButton(pin, true, true);
  await page.reload({ waitUntil: 'domcontentloaded' }); await pin.waitFor(); await checkButton(pin, true, true);
  await shot('worktrees-current');
  checks.push('Worktrees: icon-only before name/no duplicate, native click/Space/Enter, retained focus, title/accessibility/pressed, pin-first/reload');

  // Only the owned browser profile gets this storage failure; no API response is replaced.
  await page.evaluate(() => {
    window.pinOriginalRemove = Storage.prototype.removeItem;
    Storage.prototype.removeItem = function(key) {
      if (key.startsWith('todograph.pins.')) throw new DOMException('Controlled browser-only storage failure', 'SecurityError');
      return window.pinOriginalRemove.call(this, key);
    };
  });
  await pin.click(); await checkButton(pin, true, true);
  const alert = widget.locator('tg-alert.pin-error'); await alert.waitFor();
  await alert.getByText('Закрепления недоступны', { exact: true }).waitFor();
  assert(await pin.isDisabled());
  await shot('fixture-browser-storage-error');
  await page.evaluate(() => { Storage.prototype.removeItem = window.pinOriginalRemove; delete window.pinOriginalRemove; });
  await alert.getByRole('button', { name: 'Перечитать закрепления', exact: true }).click();
  await alert.waitFor({ state: 'detached' });
  await pin.click(); await checkButton(pin, false, true);
  await pin.click(); await checkButton(pin, true, true);
  checks.push('Browser-only storage failure: last pin retained, shared alert, explicit retry/recovery; no backend fixture');
  await shot('worktrees-final-real');
  assert.deepEqual(errors, []);
  assert.deepEqual(blockedWrites, [], 'Some writes were blocked: screenshots may reflect a changed read-refresh path; inspect before claiming a live PASS');
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, installed: true, version: expectedVersion, checks, errors, blockedWrites, project, projectId, worktreePath: path, ownProfileOnly: true, numericViewport: false, serverWrites: false }, null, 2));
  console.log('PASS current installed pin UI; visible maximized Chrome, no numeric viewport/server writes. Storage-error image is a browser-only fixture.');
} catch (error) {
  try { await context?.pages()[0]?.screenshot({ path: join(output, 'failure-actual.png'), timeout: 5000 }); } catch {}
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: false, error: error.message, checks, errors, blockedWrites }, null, 2));
  throw error;
} finally { await context?.close(); }
