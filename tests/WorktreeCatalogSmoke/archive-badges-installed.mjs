import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchChrome } from '../ProjectContentSmoke/chrome.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1. Read-only installed UI.');
const output = resolve(process.argv[2]); await mkdir(output);
const historyOnly = process.argv.includes('--missing-history-only');
const warningsFixture = process.argv.includes('--warnings-fixture');
const unverifiedOnly = process.argv.includes('--unverified-only');
const pausedOnly = process.argv.includes('--paused-only');
const base = 'http://127.0.0.1:5207', projectId = '37db93da-0111-4b8f-ba22-db7b003d91bb';
const result = { installed: true, fixture: false, writes: [], errors: [], checks: [], screenshots: [], numericWindowSizesSet: false };
const get = async path => { const response = await fetch(base + path, { signal: AbortSignal.timeout(15000) }); assert(response.ok, String(response.status)); return response.json(); };
let owned;
try {
  result.version = (await get('/api/plugins')).plugins.find(plugin => plugin.id === 'git-worktrees')?.version;
  assert.equal(result.version, '2.2.1');
  const queue = await get(`/api/plugins/git-worktrees/projects/${projectId}/removal-queue`);
  if (warningsFixture) {
    const candidate = queue.items.filter(job => job.state === 'Completed').flatMap(job => job.archive?.archives ?? [])
      .find(file => !file.complete && file.warnings.length && !['Deleted', 'Missing'].includes(file.retention?.state));
    assert(candidate, 'Need an existing historical-warning record; never modify a user ZIP to create one.');
    candidate.availability = { ...candidate.availability, state: 'Present', canDelete: true, canRestore: false,
      restoreDisabledReason: 'Автоматическое разархивирование недоступно: успешное создание архива не подтверждено. Подробности — в операции архивирования в очереди удаления.' };
    result.fixture = true; result.fixtureArchiveId = candidate.id;
  }
  const missingHistory = queue.items.flatMap(job => (job.archive?.archives ?? []).map(file => ({ job, file }))).find(({ file }) => file.availability?.state === 'Missing');
  const files = queue.items.filter(job => job.state === 'Completed').flatMap(job => (job.archive?.archives ?? []).filter(file => file.path && !file.restoredAt && !['Deleted', 'Missing'].includes(file.retention?.state)));
  const present = files.find(file => file.availability?.state === 'Present' && file.availability.canDelete);
  const incomplete = files.find(file => !file.complete && file.availability?.state === 'Present');
  const cases = present ? [[present, 'present', 'rgb(255, 240, 189)', 'rgb(123, 84, 25)', 'inventory_2В архиве']] : [];
  if (incomplete && incomplete !== present) cases.push([incomplete, 'historical-warnings', 'rgb(255, 240, 189)', 'rgb(123, 84, 25)', 'inventory_2В архиве']);
  for (const [state, label] of [['Missing', 'warningАрхив отсутствует'], ['Unverified', 'warningАрхив не проверен'], ['Unavailable', 'warningZIP недоступен']]) {
    const file = files.find(file => file.availability?.state === state);
    if (file) cases.push([file, state.toLowerCase(), 'rgb(255, 240, 238)', 'rgb(172, 55, 53)', label]);
  }
  result.incompletePresentAvailable = !!incomplete;
  result.presentArchiveAvailable = !!present;
  assert(historyOnly || pausedOnly || cases.length, 'Need an existing ZIP record; never create one in user data.');
  assert(!unverifiedOnly || cases.some(value => value[1] === 'unverified'), 'Need an existing unverified ZIP; never create one in user data.');
  const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
  owned = await launchChrome(chromium, output);
  const context = await owned.browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  await context.route('**/api/**', route => {
    const request = route.request(); if (['GET', 'HEAD', 'OPTIONS'].includes(request.method())) return route.continue();
    result.writes.push({ method: request.method(), path: new URL(request.url()).pathname }); return route.abort();
  });
  if (warningsFixture) await context.route('**/api/plugins/git-worktrees/projects/*/removal-queue', route => {
    if (route.request().method() === 'GET') return route.fulfill({ json: queue });
    result.writes.push({ method: route.request().method(), path: new URL(route.request().url()).pathname }); return route.abort();
  });
  const page = await context.newPage(); page.setDefaultTimeout(20000);
  page.on('pageerror', error => result.errors.push(error.message));
  result.fontRequests = [];
  page.on('request', request => { if (/\.(woff2?|ttf)(\?|$)/i.test(request.url())) result.fontRequests.push({ url: request.url(), started: true }); });
  page.on('response', response => { if (/\.(woff2?|ttf)(\?|$)/i.test(response.url())) result.fontRequests.push({ url: response.url(), status: response.status() }); });
  page.on('requestfailed', request => { if (/\.(woff2?|ttf)(\?|$)/i.test(request.url())) result.fontRequests.push({ url: request.url(), error: request.failure()?.errorText }); });
  await page.goto(`${base}/projects/${projectId}`, { waitUntil: 'domcontentloaded', timeout: 20000 });
  const shot = async name => {
    result.fonts = await page.evaluate(() => ({ status: document.fonts.status, faces: [...document.fonts].map(font => ({ family: font.family, status: font.status })) }));
    // A cold 5 MiB local icon font is a separate readiness condition, not a
    // reason to bypass Playwright's font wait or screenshot fallback glyphs.
    await page.waitForFunction(() => document.fonts.status === 'loaded', null, { timeout: 30000 });
    result.fonts = await page.evaluate(() => ({ status: document.fonts.status, faces: [...document.fonts].map(font => ({ family: font.family, status: font.status })) }));
    assert(result.fonts.faces.every(font => font.status === 'loaded'), 'Do not accept fallback rendering as successful font readiness');
    const path = join(output, name + '.png'); await page.screenshot({ path, timeout: 10000 }); result.screenshots.push(path);
  };
  for (const [file, name, background, color, label] of historyOnly || pausedOnly ? [] : unverifiedOnly ? cases.filter(value => value[1] === 'unverified') : cases) {
    const row = page.locator(`tg-worktree-catalog article[data-archive-id="${file.id}"]`);
    await row.scrollIntoViewIfNeeded();
    if (!result.screenshots.length) await shot('archive-badges-first-view');
    assert(!(await row.innerText()).includes('Папка и регистрация worktree удалены.'));
    const badge = row.locator('.archive-badge'), tooltip = row.locator('tg-tooltip').first();
    assert.equal((await badge.textContent()).trim(), label);
    assert.equal(await badge.getAttribute('title'), null, 'No competing native title');
    const palette = await badge.evaluate(node => ({ background: getComputedStyle(node).backgroundColor, color: getComputedStyle(node).color }));
    assert.deepEqual(palette, { background, color });
    await badge.hover();
    const tip = tooltip.getByRole('tooltip'); await tip.waitFor();
    await page.waitForFunction(() => [...document.querySelectorAll('tg-worktree-catalog')].some(catalog => [...catalog.shadowRoot.querySelectorAll('tg-tooltip')].some(node => {
      const tip = node.shadowRoot?.querySelector('[popover]'); return tip?.matches(':popover-open') && getComputedStyle(tip).visibility === 'visible';
    })));
    const view = await tip.evaluate(node => { const box = node.getBoundingClientRect(), style = getComputedStyle(node); return {
      background: style.backgroundColor, color: style.color, fontSize: style.fontSize, topLayer: node.matches(':popover-open'),
      inWindow: box.left >= -1 && box.top >= -1 && box.right <= innerWidth + 1 && box.bottom <= innerHeight + 1,
      text: node.textContent, window: { width: innerWidth, height: innerHeight },
    }; });
    assert.equal(view.background, 'rgb(34, 34, 34)'); assert.equal(view.color, 'rgb(255, 255, 255)');
    assert(parseFloat(view.fontSize) >= 14); assert(view.topLayer && view.inWindow);
    if (!file.complete && file.availability?.state === 'Present') {
      assert.doesNotMatch(view.text, /Архив неполон|Полнота архива/);
      assert.match(view.text, /Перед действием проверяется.*SHA-256/);
      assert.equal(await row.getByRole('button', { name: 'Разархивировать', exact: true }).count(), 0);
      assert.equal(await row.getByText(file.availability.restoreDisabledReason, { exact: true }).count(), 0);
    }
    if (['Present', 'Unverified'].includes(file.availability?.state)) assert.match(view.text, /Срок хранения архива/);
    else {
      assert(view.text.includes(file.availability.message));
      assert.equal(await row.getByRole('button', { name: 'Удалить архив', exact: true }).count(), 0);
      assert.equal(await row.getByRole('button', { name: 'Разархивировать', exact: true }).count(), 0);
      assert.equal(await row.getByText(/Автоудаление после/).count(), 0);
      if (file.availability.state === 'Missing') assert.match(view.text, /отсутствует/);
    }
    await shot('archive-' + name + '-black-tooltip');
    await tip.hover(); assert(await tip.isVisible(), 'Tooltip must remain hoverable');
    const trigger = tooltip.locator('.trigger'); await trigger.focus();
    assert.equal(await trigger.getAttribute('aria-describedby'), 'tooltip-text');
    await trigger.press('Escape'); await tip.waitFor({ state: 'hidden' });
    await trigger.blur(); await trigger.focus(); await tip.waitFor();
    await trigger.press('Escape'); await tip.waitFor({ state: 'hidden' });
    result.checks.push({ name, archiveId: file.id, availability: file.availability, palette, tooltip: view, keyboardFocusAndEscape: true });
    if (name === 'unverified' && file.availability.canDelete) {
      assert.equal(file.availability.message, 'Файл ZIP найден, но его исходная контрольная сумма не сохранена.');
      assert.equal(await row.getByText('Исходная контрольная сумма ZIP не сохранена. Автоматическое разархивирование недоступно.', { exact: true }).count(), 0);
      assert(file.availability.deleteCurrentVersion);
      assert.equal(await row.getByRole('button', { name: 'Разархивировать', exact: true }).count(), 0);
      const actions = row.locator('tg-worktree-archive-actions');
      await actions.locator('.actions').getByRole('button', { name: 'Удалить архив', exact: true }).click();
      const dialog = actions.getByRole('dialog', { name: 'Удалить архив?', exact: true });
      await dialog.getByText('Исходная контрольная сумма не сохранена. Удалится выбранный найденный ZIP; его пригодность для восстановления не подтверждается.', { exact: true }).waitFor();
      assert(await dialog.getByRole('button', { name: 'Удалить архив', exact: true }).isEnabled());
      await shot('delete-unverified-archive-dialog');
      await dialog.getByRole('button', { name: 'Закрыть', exact: true }).click();
      result.checks.push({ name: 'delete-unverified-dialog', canceled: true, commandSent: false });
    }
    if (name === 'present') {
      const actions = row.locator('tg-worktree-archive-actions');
      await actions.locator('.actions').getByRole('button', { name: 'Удалить архив', exact: true }).click();
      const dialog = actions.getByRole('dialog', { name: 'Удалить архив?', exact: true });
      await dialog.getByText('Удалится выбранный архив.', { exact: true }).waitFor();
      assert(!(await dialog.innerText()).includes('Рабочие папки, ветки и история Git не удаляются.'));
      await shot('delete-archive-dialog');
      await dialog.getByRole('button', { name: 'Закрыть', exact: true }).click();
      result.checks.push({ name: 'delete-dialog-copy', canceled: true, commandSent: false });
    }
  }
  if (!historyOnly && !warningsFixture && !unverifiedOnly) {
    const paused = queue.items.find(job => job.archiveWorktree && !job.archive?.deletionStarted && ['AwaitingDecision', 'Deferred'].includes(job.state));
    assert(!pausedOnly || paused, 'No paused archive available; never create one in user data.');
    if (paused) {
      const owner = page.locator('tg-worktree-remove').filter({ has: page.getByRole('button', { name: 'Продолжить архивирование', exact: true }) }).first();
      await owner.getByRole('button', { name: 'Продолжить архивирование', exact: true }).waitFor();
      await owner.getByRole('button', { name: 'Удалить без архива', exact: true }).waitFor();
      assert.equal(await owner.getByRole('button', { name: 'Подробности', exact: true }).count(), 0);
      assert.equal(await owner.locator('.attention-state').count(), 0);
      assert.equal(await owner.getByText('Архивирование не завершено', { exact: true }).count(), 0);
      assert.equal(await owner.locator('.removal-entry').evaluate(node => getComputedStyle(node).justifyContent), 'flex-start');
       assert.equal(await owner.locator('.row-decision').count(), 0);
       assert(!(await owner.innerText()).includes('Запрос AInbox №'));
       assert.equal(await owner.locator('.removal-entry').getByRole('checkbox').count(), 0);
       await owner.scrollIntoViewIfNeeded(); await shot('paused-archive-original-actions');
       await owner.locator('.removal-entry').getByRole('button', { name: 'Продолжить архивирование', exact: true }).click();
       const archiveDialog = owner.getByRole('dialog', { name: 'Продолжить архивирование?', exact: true });
       const archiveCheckbox = archiveDialog.getByRole('checkbox', { name: 'Удалить локальную ветку', exact: true });
       assert.equal(await archiveCheckbox.isChecked(), paused.deleteBranch === true);
       await archiveCheckbox.check();
       await archiveDialog.getByText('История ветки будет сохранена в ZIP. Восстановить ветку можно отдельно от файлов.', { exact: true }).waitFor();
       await shot('paused-archive-branch-confirmation'); await archiveCheckbox.uncheck();
       await archiveDialog.getByRole('button', { name: 'Закрыть', exact: true }).click();
      await owner.getByRole('button', { name: 'Удалить без архива', exact: true }).click();
       const dialog = owner.getByRole('dialog', { name: 'Удалить без архива?', exact: true });
       await dialog.getByText('Файлы будут потеряны безвозвратно', { exact: true }).waitFor();
       const dialogCheckbox = dialog.getByRole('checkbox', { name: 'Удалить локальную ветку', exact: true });
       assert.equal(await dialogCheckbox.isChecked(), false); await dialogCheckbox.check();
       await dialog.getByText('Все локальные файлы этой копии и выбранная локальная ветка будут удалены без архива. Неслитые коммиты без других ссылок могут быть безвозвратно потеряны.', { exact: true }).waitFor();
       assert(await dialog.getByRole('button', { name: 'Удалить без архива', exact: true }).isEnabled());
       await shot('paused-archive-delete-confirmation');
       await dialogCheckbox.uncheck();
      await dialog.getByRole('button', { name: 'Закрыть', exact: true }).click();
      result.checks.push({ name: 'paused-original-actions', requestId: paused.requestId, commandSent: false });
     }
     const active = page.locator('tg-worktree-remove').filter({ has: page.getByRole('button', { name: 'Архивировать', exact: true }) }).first();
     if (await active.count()) {
       await active.locator('.removal-entry').getByRole('button', { name: 'Архивировать', exact: true }).click();
       const dialog = active.getByRole('dialog', { name: 'Архивировать worktree?', exact: true });
       const checkbox = dialog.getByRole('checkbox', { name: 'Удалить локальную ветку', exact: true });
       assert.equal(await checkbox.isChecked(), false); await checkbox.check();
       await dialog.getByText('История ветки будет сохранена в ZIP. Восстановить ветку можно отдельно от файлов.', { exact: true }).waitFor();
       assert(parseFloat(await checkbox.evaluate(node => getComputedStyle(node.parentElement).fontSize)) >= 14);
       await shot('archive-delete-branch-confirmation'); await checkbox.uncheck();
       await dialog.getByRole('button', { name: 'Закрыть', exact: true }).click();
       result.checks.push({ name: 'archive-branch-checkbox-default-off', commandSent: false });
     }
  }
  if (!historyOnly && !unverifiedOnly && !pausedOnly) {
    const warningHistory = queue.items.flatMap(job => (job.archive?.archives ?? []).map(file => ({ job, file }))).find(({ file }) => file.warnings.length);
    assert(warningHistory, 'Need existing warnings to check their operation-level display.');
    const panel = page.locator('tg-worktree-removal-queue');
    await panel.getByRole('button', { name: 'Очередь удаления', exact: true }).click();
    const dialog = panel.getByRole('dialog', { name: 'Очередь удаления worktree', exact: true });
    const archive = dialog.locator(`[data-archive-id="${warningHistory.file.id}"]`);
    await archive.getByRole('button', { name: /Предупреждения при архивировании/ }).click();
    const warnings = panel.getByRole('dialog', { name: 'Предупреждения при архивировании', exact: true });
    await warnings.getByText('Сохранены при создании этого архива. Это не результат текущей проверки ZIP.', { exact: true }).waitFor();
    for (const warning of warningHistory.file.warnings) assert((await warnings.innerText()).includes(warning));
    assert(!(await dialog.innerText()).includes('Архив неполон'));
    await shot('archive-operation-warnings');
    await warnings.getByRole('button', { name: 'Закрыть', exact: true }).click();
    await dialog.getByRole('button', { name: 'Закрыть', exact: true }).click();
    result.checks.push({ name: 'operation-warnings', archiveId: warningHistory.file.id, warningCount: warningHistory.file.warnings.length });
  }
  if (missingHistory && !unverifiedOnly && !pausedOnly) {
    const panel = page.locator('tg-worktree-removal-queue');
    await panel.getByRole('button', { name: 'Очередь удаления', exact: true }).click();
    const dialog = panel.getByRole('dialog', { name: 'Очередь удаления worktree', exact: true });
    const archive = dialog.locator(`[data-archive-id="${missingHistory.file.id}"]`);
    await archive.scrollIntoViewIfNeeded();
    await archive.getByText('Архив отсутствует', { exact: true }).waitFor();
    assert.equal(await archive.getByRole('button', { name: 'Удалить архив', exact: true }).count(), 0);
    assert.equal(await archive.getByRole('button', { name: 'Разархивировать', exact: true }).count(), 0);
    await archive.getByText('Файл архива отсутствует. Удалять или восстанавливать нечего.', { exact: true }).waitFor();
    const job = dialog.locator(`[data-request-id="${missingHistory.job.requestId}"]`);
    assert(!(await job.innerText()).includes('Архивы прежних попыток сохранены.'));
    await shot('queue-missing-archive');
    await dialog.getByRole('button', { name: 'Закрыть', exact: true }).click();
    result.checks.push({ name: 'missing-history', archiveId: missingHistory.file.id, availability: missingHistory.file.availability, commandsUnavailable: true });
  } else assert(!historyOnly, 'No existing missing archive in this project; do not create one for the test.');
  await shot('archive-badges-final');
  assert.deepEqual(result.writes, []); assert.deepEqual(result.errors, []); result.passed = true;
  console.log('PASS actual installed archive badges/black hover+focus tooltip/reasons/Escape/real maximized window/no writes: ' + output);
} catch (error) { result.passed = false; result.error = error.message; throw error; }
finally { await writeFile(join(output, 'result.json'), JSON.stringify(result, null, 2)); await owned?.close(); }
