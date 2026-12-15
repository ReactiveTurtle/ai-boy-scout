import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join, dirname } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1. Read-only browser check.');
const output = resolve(process.argv[2]), before = process.argv.includes('--before'), fixtures = process.argv.includes('--fixtures'), copy = process.argv.includes('--copy');
await mkdir(dirname(output), { recursive: true });
await mkdir(output, { recursive: false });
const base = 'http://127.0.0.1:5207', project = '37db93da-0111-4b8f-ba22-db7b003d91bb';
const endpoint = `/api/plugins/git-worktrees/projects/${project}/catalog`;
const result = { passed: false, before, fixtures, screenshots: [], errors: [], blockedWrites: [], realMutations: false };
let browser, page;
try {
  const plugins = await (await fetch(base + '/api/plugins')).json();
  assert.equal(plugins.plugins.find(plugin => plugin.id === 'git-worktrees')?.version, before ? '2.3.4' : copy ? '2.3.7' : '2.3.5');
  const catalogRead = await (await fetch(base + endpoint)).json();
  const target = catalogRead.snapshot.worktrees.find(tree => tree.exists && !tree.prunable && tree.summary?.state === 'Ready' && tree.summary?.isDirty && tree.summary?.changedFileCount === 1)
    ?? catalogRead.snapshot.worktrees.find(tree => tree.exists && !tree.prunable && tree.summary?.state === 'Ready' && tree.summary?.isDirty);
  assert(target, 'A real dirty worktree is required; do not modify Git to create one.');
  result.target = { directory: target.path, branch: target.branch, count: target.summary.changedFileCount };
  const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
  browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized', '--disable-gpu'] });
  const context = await browser.newContext({ viewport: null });
  await context.route('**/api/**', route => {
    if (['GET', 'HEAD', 'OPTIONS'].includes(route.request().method())) return route.continue();
    result.blockedWrites.push({ method: route.request().method(), url: route.request().url() }); return route.abort();
  });
  page = await context.newPage(); page.setDefaultTimeout(20000);
  page.on('pageerror', error => result.errors.push(error.message));
  const shot = async name => { const path = join(output, name + '.png'); await page.screenshot({ path }); result.screenshots.push(path); };
  await page.goto(`${base}/projects/${project}`, { waitUntil: 'domcontentloaded', timeout: 60000 });
  const catalog = page.locator('tg-worktree-catalog');
  const search = catalog.getByRole('searchbox', { name: 'Поиск worktree' });
  await search.fill(target.branch);
  const row = catalog.locator(`.worktree-card[data-tree=${JSON.stringify(target.path)}]`);
  await row.waitFor();
  if (before) {
    await row.locator('.row-tags').getByText(`Изменённых файлов: ${target.summary.changedFileCount}`, { exact: true }).waitFor();
    await shot('before-changed-files-live'); result.passed = true;
  } else {
    const chip = row.locator('.branch-value .changed-files-chip');
    await chip.waitFor();
    assert.equal(await row.locator('.row-tags .changed-files-chip').count(), 0);
    assert(!(await row.locator('.row-tags').innerText()).includes('Изменённых файлов:'));
    const layout = await chip.evaluate(node => {
      const rect = node.getBoundingClientRect(), branch = node.closest('.branch-value').querySelector('.branch-name').getBoundingClientRect();
      const css = getComputedStyle(node);
      return { x: rect.x, y: rect.y, right: rect.right, width: rect.width, height: rect.height, branchRight: branch.right, branchTop: branch.top, fontSize: css.fontSize, border: css.borderTopWidth, withinWindow: rect.right <= innerWidth && rect.bottom <= innerHeight };
    });
    assert.equal(layout.fontSize, '14px'); assert.equal(layout.border, '1px'); assert(layout.withinWindow);
    assert(layout.x >= layout.branchRight, 'Ordinary live chip must follow the branch on its right');
    result.liveLayout = layout;
    await shot('changed-files-live');
    const tooltip = row.locator('.branch-value tg-tooltip');
    await tooltip.hover(); await tooltip.locator('[popover]').waitFor();
    assert((await tooltip.locator('[popover]').innerText()).includes('Незакоммиченные изменения'));
    await shot('changed-files-tooltip-live'); await page.keyboard.press('Escape');
    await tooltip.locator('.trigger').focus(); await tooltip.locator('[popover]').waitFor();
    await page.keyboard.press('Escape'); await search.focus();
    result.tooltipHoverKeyboard = true;
    if (copy) {
      await context.grantPermissions(['clipboard-read', 'clipboard-write']);
      const button = row.locator('.branch-copy');
      assert.equal(await row.locator('.branch-name .branch-copy').count(), 1, 'Copy button belongs inside branch parentheses');
      assert(await button.evaluate(node => node.nextSibling?.textContent?.trim() === ')'));
      await button.focus(); await page.keyboard.press('Enter');
      assert(await page.evaluate(async expected => await navigator.clipboard.readText() === expected, target.branch), 'Native Clipboard API must receive the exact branch');
      await button.focus(); await page.keyboard.press('Space');
      assert(await page.evaluate(async expected => await navigator.clipboard.readText() === expected, target.branch));
      assert(await button.evaluate(node => node.matches(':focus-visible')));
      await row.locator('.menu-action').click(); const menu = row.locator('.row-menu'); await menu.waitFor();
      assert.equal(await menu.getByRole('button', { name: 'Копировать ветку', exact: true }).count(), 0);
      assert(await menu.getByRole('button', { name: 'Копировать путь', exact: true }).isVisible());
      assert(await menu.getByRole('button', { name: 'Копировать хеш', exact: true }).isVisible());
      await page.keyboard.press('Escape');
      result.copy = { nativeClipboardExact: true, keyboardEnterSpace: true, noMenuDuplicate: true };
    }
    if (fixtures) {
      await search.fill(target.branch);
      const inventory = await catalog.evaluate(node => structuredClone(node.inventory));
      const original = inventory.worktrees.find(tree => tree.path === target.path); assert(original);
      const mark = async (label, replacement) => {
        await catalog.evaluate((node, { targetPath, inventory, replacement }) => {
          node.inventory = { ...inventory, worktrees: inventory.worktrees.map(tree => tree.path === targetPath ? replacement : tree) };
        }, { targetPath: target.path, inventory, replacement });
        await page.evaluate(label => {
          let mark = document.getElementById('changed-files-fixture-label');
          if (!mark) { mark = document.createElement('p'); mark.id = 'changed-files-fixture-label'; mark.style.cssText = 'background:#fff2c6;padding:12px'; (document.querySelector('main') ?? document.body).prepend(mark); }
          mark.textContent = 'КЛИЕНТСКИЙ ТЕСТ: ' + label + '. Git и пользовательские файлы не меняются.';
        }, label);
      };
      const chipLabel = async text => {
        await chip.waitFor();
        await page.waitForFunction(([node, label]) => node.textContent.replace('edit_note', '').trim() === label, [await chip.elementHandle(), text]);
      };
      result.plurals = [];
      for (const [count, text] of [[1,'1 файл'],[2,'2 файла'],[5,'5 файлов'],[11,'11 файлов'],[21,'21 файл']]) {
        await mark(text, { ...original, summary: { ...original.summary, isDirty: true, changedFileCount: count } });
        await chipLabel(text); result.plurals.push(text);
      }
      await mark('число неизвестно', { ...original, summary: { ...original.summary, changedFileCount: null } });
      await chipLabel('Есть изменения');
      await mark('чистая рабочая копия', { ...original, summary: { ...original.summary, isDirty: false, changedFileCount: 0 } });
      await chip.waitFor({ state: 'hidden' });
      await mark('статус недоступен, не чистый', { ...original, summary: { ...original.summary, state: 'Unavailable' } });
      await chip.waitFor({ state: 'hidden' }); await row.getByText('Git-статус недоступен', { exact: true }).waitFor();
      if (copy) {
        await mark('upstream не настроен', { ...original, summary: { ...original.summary, upstreamState: 'None', upstream: null } });
        await row.locator('.row-tags').getByText('Upstream не настроен', { exact: true }).waitFor();
        await mark('настроенный upstream недоступен', { ...original, summary: { ...original.summary, upstreamState: 'Missing', upstream: 'origin/fixture', ahead: null, behind: null } });
        await row.locator('.row-tags').getByText('Upstream недоступен', { exact: true }).waitFor();
        await search.fill('');
        await mark('detached без ложной кнопки копирования ветки', { ...original, branch: null, summary: { ...original.summary, upstreamState: 'Detached' } });
        await row.waitFor(); await row.locator('.branch-name').getByText('Detached HEAD', { exact: false }).waitFor();
        await row.locator('.branch-copy').waitFor({ state: 'hidden' }); result.upstreamAndDetached = true;
      }
      await mark('конфликт сохраняется отдельно', { ...original, summary: { ...original.summary, hasConflicts: true } });
      await chip.waitFor(); await row.locator('.row-tags').getByText('Конфликты', { exact: true }).waitFor();
      const observedAt = await catalog.evaluate(node => node.observedAt);
      await catalog.evaluate(node => { node.readError = 'Клиентский тест: обновление Git недоступно'; });
      await catalog.getByText('Клиентский тест: обновление Git недоступно', { exact: false }).first().waitFor();
      assert(await chip.isVisible()); assert.equal(await catalog.evaluate(node => node.observedAt), observedAt);
      await catalog.evaluate(node => { node.readError = ''; }); result.lastGoodRetained = true;
      const longBranch = 'feature/' + 'длинное-название-ветки-с-изменениями-'.repeat(7);
      await search.fill('');
      await mark('длинная ветка', { ...original, branch: longBranch });
      await chip.scrollIntoViewIfNeeded();
      assert(await row.locator('.branch-value').evaluate(node => node.scrollWidth <= node.clientWidth + 1));
      await shot('long-branch-client-fixture');
      await catalog.evaluate((node, inventory) => { node.inventory = inventory; }, inventory);
      await page.evaluate(() => document.getElementById('changed-files-fixture-label')?.remove());
      await search.fill(target.branch); await chip.waitFor(); result.clientStates = true;
    }
    await search.fill(target.branch); await chip.waitFor();
    await shot('final-changed-files-live'); result.passed = true;
  }
  assert.deepEqual(result.errors, []); assert.deepEqual(result.blockedWrites, []);
  console.log(`PASS ${before ? 'before capture' : 'installed changed-files chip'}: ${output}`);
} catch (error) {
  result.error = error.message;
  if (page) { try { await page.screenshot({ path: join(output, 'failure-actual.png'), timeout: 5000 }); } catch {} }
  throw error;
} finally { await writeFile(join(output, 'result.json'), JSON.stringify(result, null, 2)); await browser?.close(); }
