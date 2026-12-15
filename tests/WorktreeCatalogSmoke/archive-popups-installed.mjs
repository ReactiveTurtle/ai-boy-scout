import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchChrome } from '../ProjectContentSmoke/chrome.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1. Read-only installed popup verification.');
const output = resolve(process.argv[2]); await mkdir(output);
const base = 'http://127.0.0.1:5207', projectId = '37db93da-0111-4b8f-ba22-db7b003d91bb';
const result = { fixture: false, writes: [], screenshots: [], checks: [], errors: [], numericWindowSizesSet: false };
let owned, page;
try {
  const plugins = await (await fetch(base + '/api/plugins', { signal: AbortSignal.timeout(15000) })).json();
  result.version = plugins.plugins.find(plugin => plugin.id === 'git-worktrees')?.version;
  assert(/^2\.2\.(?:[2-9]|[1-9]\d+)$/.test(result.version), 'Need an installed version containing the popup correction; record the actual version, do not publish from this check.');
  const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE)); owned = await launchChrome(chromium, output);
  const context = await owned.browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  await context.route('**/api/**', route => {
    if (['GET', 'HEAD', 'OPTIONS'].includes(route.request().method())) return route.continue();
    result.writes.push(route.request().url()); return route.abort();
  });
  page = await context.newPage(); page.setDefaultTimeout(20000); page.on('pageerror', error => result.errors.push(error.message));
  await page.goto(`${base}/projects/${projectId}`, { waitUntil: 'domcontentloaded', timeout: 20000 });
  await page.locator('tg-worktree-catalog .worktree-card').first().waitFor();
  const shot = async name => {
    await page.waitForFunction(() => document.fonts.status === 'loaded', null, { timeout: 30000 });
    const path = join(output, name + '.png'); await page.screenshot({ path, timeout: 15000 }); result.screenshots.push(path);
  };
  const regular = page.locator('tg-worktree-remove').filter({ has: page.locator('.removal-entry').getByRole('button', { name: 'Архивировать', exact: true }) }).first();
  await regular.locator('.removal-entry').getByRole('button', { name: 'Архивировать', exact: true }).waitFor();
  assert.equal(await regular.locator('.removal-entry input[type=checkbox]').count(), 0);
  await regular.scrollIntoViewIfNeeded(); await shot('worktree-actions-no-checkbox');
  for (const [mode, title, action] of [['archive', 'Архивировать worktree?', 'Архивировать'], ['permanent', 'Удалить без архива?', 'Удалить без архива']]) {
    await regular.locator('.removal-entry').getByRole('button', { name: action, exact: true }).click();
    const dialog = regular.getByRole('dialog', { name: title, exact: true }); await dialog.waitFor();
    const checkbox = dialog.getByRole('checkbox', { name: 'Удалить локальную ветку', exact: true }); assert.equal(await checkbox.isChecked(), false);
    const typography = await checkbox.evaluate(node => ({ label: getComputedStyle(node.parentElement).fontSize, input: getComputedStyle(node).fontSize }));
    assert(parseFloat(typography.label) >= 14); await shot(mode + '-popup-default');
    await checkbox.check();
    if (mode === 'archive') await dialog.getByText('История ветки будет сохранена в ZIP. Восстановить ветку можно отдельно от файлов.', { exact: true }).waitFor();
    else await dialog.getByText('Все локальные файлы этой копии и выбранная локальная ветка будут удалены без архива. Неслитые коммиты без других ссылок могут быть безвозвратно потеряны.', { exact: true }).waitFor();
    await shot(mode + '-popup-delete-branch'); await checkbox.uncheck(); await dialog.getByRole('button', { name: 'Закрыть', exact: true }).click();
    result.checks.push({ mode, popupOpened: true, checkboxOnlyInPopup: true, defaultOff: true, typography, commandSent: false });
  }
  const paused = page.locator('tg-worktree-remove').filter({ has: page.locator('.removal-entry').getByRole('button', { name: 'Продолжить архивирование', exact: true }) }).first();
  if (await paused.count()) {
    assert.equal(await paused.locator('.removal-entry input[type=checkbox]').count(), 0);
    await paused.locator('.removal-entry').getByRole('button', { name: 'Продолжить архивирование', exact: true }).click();
    const dialog = paused.getByRole('dialog', { name: 'Продолжить архивирование?', exact: true }); await dialog.waitFor();
    await dialog.getByRole('checkbox', { name: 'Удалить локальную ветку', exact: true }).waitFor(); await shot('continue-archive-popup');
    await dialog.getByRole('button', { name: 'Закрыть', exact: true }).click(); result.checks.push({ mode: 'continue', popupOpened: true, commandSent: false });
  } else result.unverified = ['No visible paused worktree remained; no live job created or changed to manufacture continuation.'];
  await shot('final-worktree-actions'); assert.deepEqual(result.writes, []); assert.deepEqual(result.errors, []);
  const after = await (await fetch(base + '/api/plugins', { signal: AbortSignal.timeout(15000) })).json();
  assert.equal(after.plugins.find(plugin => plugin.id === 'git-worktrees')?.version, result.version, 'Plugin version changed during capture; do not combine UI evidence from different generations.');
  result.passed = true;
  console.log('PASS actual installed archive/permanent popups/default-off checkbox/no writes: ' + output);
} catch (error) {
  result.passed = false; result.error = error.message;
  if (page) {
    let timer;
    try { result.dom = await Promise.race([page.evaluate(() => {
      const catalog = document.querySelector('tg-worktree-catalog');
      const walk = root => [...root.querySelectorAll('*')].flatMap(node => [node, ...(node.shadowRoot ? walk(node.shadowRoot) : [])]);
      return { url: location.href, text: document.body.innerText, catalog: catalog?.shadowRoot?.textContent?.slice(-16000), widgets: walk(document).filter(node => node.localName === 'tg-worktree-remove').map(node => ({ branch: node.context?.tree?.branch, available: node.context?.tree?.available, text: node.shadowRoot?.textContent?.slice(-1800) })) };
    }), new Promise((_, reject) => { timer = setTimeout(() => reject(new Error('DOM diagnostic timeout')), 3000); })]); } catch (failure) { result.diagnosticError = failure.message; } finally { clearTimeout(timer); }
  }
  throw error;
} finally { await writeFile(join(output, 'result.json'), JSON.stringify(result, null, 2)); await owned?.close(); }
