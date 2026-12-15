import assert from 'node:assert/strict';
import { saveAiProfile } from '../Fixtures/ai-profile-browser.mjs';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const live = process.argv.includes('--live');
const base = live ? process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207' : process.argv[2];
let projectId = live ? null : process.argv[3];
let liveComparison = null;
const output = live ? resolve('artifacts/repository-workspace/live') : resolve(process.argv[4]);
await mkdir(output, { recursive: true });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA,
  'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null });
const page = await context.newPage(); page.setDefaultTimeout(30000);
const errors = [], writes = [], taskRequests = [], checks = [];
page.on('pageerror', error => errors.push(error.message));
page.on('request', request => {
  const path = new URL(request.url()).pathname;
  if (path.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) writes.push(path);
  if (path.startsWith('/api/') && /\/(tasks|processes)(\/|$)/.test(path)) taskRequests.push(path);
});
await context.route('**/*', route => {
  const url = new URL(route.request().url());
  if (['http:', 'https:'].includes(url.protocol) && !['127.0.0.1', 'localhost', '[::1]'].includes(url.hostname)) return route.abort();
  if (live && url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(route.request().method())) return route.abort();
  return route.continue();
});
async function geometry(name, scale = 1) {
  // CDP/window bounds are observable before ResizeObserver + Angular have switched the actual pane layout.
  // Wait for the existing responsive contract, not a delay or a relaxed clipping assertion.
  await page.waitForFunction(() => [...document.querySelectorAll('app-git-diff')].every(host => {
    const frame = host.querySelector('.workspace'), page = host.closest('.page-host');
    return !host.getClientRects().length || !frame || !page ||
      frame.classList.contains('pane-layout') === (host.clientWidth >= 760 && page.clientHeight >= 240);
  }));
  const state = await page.locator('app-repository-page,app-worktree-page').evaluate(root => {
    const visible = node => !!node.getClientRects().length;
     const controls = [...root.querySelectorAll('button,input,label,h1,h2,h3,a')].filter(visible);
     // The compact catalog intentionally ellipsizes long branch labels. Allow only
     // that documented case, and require its full text to remain available in title.
     const clipped = node => {
       const intentionalBranch = root.matches('app-repository-page') && node.matches('.worktree-heading h3') &&
         node.title === node.textContent?.trim() && getComputedStyle(node).textOverflow === 'ellipsis';
       return node.scrollHeight > node.clientHeight + 3 || !intentionalBranch && node.scrollWidth > node.clientWidth + 3;
     };
    return { overflow: document.documentElement.scrollWidth > innerWidth + 1,
      diffLayout: [...root.querySelectorAll('app-git-diff')].map(node => ({ width: node.clientWidth, height: node.closest('.page-host')?.clientHeight, paneLayout: node.querySelector('.workspace')?.classList.contains('pane-layout') })),
       clipped: controls.filter(clipped).map(node => node.textContent?.slice(0, 100)),
       clippingDetails: controls.filter(clipped).map(node => ({ tag: node.tagName, className: node.className, width: node.clientWidth, scrollWidth: node.scrollWidth, height: node.clientHeight, scrollHeight: node.scrollHeight, text: node.textContent?.slice(0, 100) })),
       inputSizes: [...root.querySelectorAll('input,textarea,select')].filter(visible).map(node => getComputedStyle(node).fontSize),
      buttonSizes: [...root.querySelectorAll('button')].filter(visible).map(node => getComputedStyle(node).fontSize) };
  });
  await writeFile(resolve(output, `${name}-geometry.json`), JSON.stringify(state, null, 2));
  await page.screenshot({ path: resolve(output, `${name}.png`), fullPage: true });
  assert.equal(state.overflow, false, name); assert.deepEqual(state.clipped, [], name);
  assert(state.inputSizes.every(size => size === `${16 * scale}px`), JSON.stringify(state));
  assert(state.buttonSizes.every(size => Number.parseFloat(size) >= 14 * scale), JSON.stringify(state));
  checks.push({ name, ...state });
}
try {
  if (live) {
    const projects = await (await page.request.get(base + '/api/projects')).json();
    for (const project of projects) {
      const response = await page.request.get(`${base}/api/projects/${project.id}/git/worktrees`);
      if (!response.ok()) continue;
      const inventory = await response.json();
      const primary = inventory.worktrees.find(tree => tree.isMainWorktree && tree.exists && !tree.prunable);
      if (!primary) continue;
      projectId ??= project.id;
       for (const tree of inventory.worktrees.filter(tree => tree.exists && !tree.prunable)) {
         const query = new URLSearchParams({ directory: tree.path, comparison: 'Unstaged' });
         const diff = await page.request.get(`${base}/api/projects/${project.id}/git/changes?${query}`);
        if (diff.ok()) {
          const snapshot = await diff.json();
           if (snapshot.state === 'Ready' && snapshot.files.length) { projectId = project.id; liveComparison = { directory: tree.path, snapshot }; break; }
        }
      }
      if (liveComparison) break;
    }
    assert(projectId, 'At least one readable repository is required');
  }
  const inventory = await (await page.request.get(`${base}/api/projects/${projectId}/git/worktrees`)).json();
  const primary = inventory.worktrees.find(tree => tree.isMainWorktree && tree.exists && !tree.prunable);
  const linked = inventory.worktrees.find(tree => !tree.isMainWorktree && tree.exists && !tree.prunable);
  assert(primary, 'Native primary worktree'); if (!live) assert(linked, 'Native linked worktree');
  const repoUrl = `${base}/projects/${projectId}`;
  await page.goto(repoUrl); await page.getByRole('heading', { name: /^Worktree/ }).waitFor();
  assert.equal(await page.locator('.worktree-card').count(), inventory.worktrees.length);
  await geometry('repository-wide');
  await page.getByRole('link', { name: `Открыть worktree ${primary.branch ?? 'Detached HEAD'} ${primary.path}`, exact: true }).click();
   await page.getByRole('button', { name: 'Unstaged · В рабочем дереве', exact: true }).waitFor();
  assert(new URL(page.url()).searchParams.get('directory') === primary.path);
   assert.equal(await page.getByLabel('Ветка origin', { exact: true }).count(), 0, 'No base setup');
    assert.equal(await page.getByRole('button', { name: 'Обновить Diff из origin', exact: true }).count(), 0, 'No fetch control');
    assert.equal(await page.getByRole('button', { name: 'Сбросить ширины', exact: true }).count(), 0, 'Width reset control removed; splitter remains available');
  if (liveComparison) {
    if (liveComparison.directory !== primary.path) {
      await page.getByRole('link', { name: 'Worktree репозитория', exact: true }).click();
      const selected = inventory.worktrees.find(tree => tree.path === liveComparison.directory);
      await page.getByRole('link', { name: `Открыть worktree ${selected.branch ?? 'Detached HEAD'} ${selected.path}`, exact: true }).click();
       await page.getByRole('button', { name: 'Unstaged · В рабочем дереве', exact: true }).waitFor();
    }
    await page.locator('app-git-diff .base code').filter({ hasText: liveComparison.snapshot.baseRef }).waitFor();
    await page.locator('app-git-diff .total-count').filter({ hasText: `${liveComparison.snapshot.files.length} файлов` }).waitFor();
     await geometry('installed-diff-wide');
     const separator = page.locator('app-git-diff').getByRole('separator');
     await separator.waitFor();
     const width = await page.locator('app-git-diff .tree-pane').evaluate(node => node.getBoundingClientRect().width);
     await separator.focus(); await separator.press('ArrowRight');
     await page.waitForFunction(width => document.querySelector('app-git-diff .tree-pane').getBoundingClientRect().width > width + 10, width);
     await page.waitForFunction(() => Number(localStorage.getItem('todograph:diff-layout:v1')) > 0);
     const resized = await page.locator('app-git-diff .tree-pane').evaluate(node => node.getBoundingClientRect().width);
     await page.reload();
     await page.locator('app-git-diff .total-count').filter({ hasText: `${liveComparison.snapshot.files.length} файлов` }).waitFor();
     await page.waitForFunction(width => Math.abs(document.querySelector('app-git-diff .tree-pane')?.getBoundingClientRect().width - width) < 3, resized);
     assert.equal(await page.getByRole('button', { name: 'Сбросить ширины', exact: true }).count(), 0);
     checks.push({ name: 'installed-pane-resize-and-reload-preservation-without-reset-control', width, resized });
  }
  if (!live) {
    await page.getByRole('article', { name: 'Diff файла пример.ts', exact: true }).waitFor();
    await page.getByText('export const value = 3;', { exact: true }).waitFor();
     assert.equal(new URL(page.url()).searchParams.get('base'), null);
     await page.getByRole('button', { name: 'Staged · В индексе', exact: true }).click();
     await page.locator('app-git-diff .base code').getByText('HEAD → индекс', { exact: true }).waitFor();
     await page.getByText('export const value = 4;', { exact: true }).waitFor();
     assert.equal(new URL(page.url()).searchParams.get('changes'), 'staged');
     await page.getByRole('button', { name: 'Unstaged · В рабочем дереве', exact: true }).click();
     await page.locator('app-git-diff .base code').getByText('Индекс → рабочее дерево', { exact: true }).waitFor();
     await page.getByText('export const value = 3;', { exact: true }).waitFor();
    await geometry('primary-diff-wide');
    await page.reload(); await page.getByRole('article', { name: 'Diff файла пример.ts', exact: true }).waitFor();
     assert.equal(await page.getByLabel('Ветка origin', { exact: true }).count(), 0);
    const savedWorktreeUrl = page.url();
    const menu = page.getByRole('navigation', { name: 'Основная навигация', exact: true });
    await menu.getByRole('link', { name: /^Входящие/ }).click();
    await page.waitForURL(base + '/inbox');
    await menu.getByRole('link', { name: 'Проекты', exact: true }).click();
    await page.waitForURL(savedWorktreeUrl); await page.getByRole('article', { name: 'Diff файла пример.ts', exact: true }).waitFor();
    await page.getByRole('link', { name: 'Worktree репозитория', exact: true }).click();
    await page.getByRole('link', { name: `Открыть worktree ${linked.branch ?? 'Detached HEAD'} ${linked.path}`, exact: true }).click();
    await page.getByRole('article', { name: 'Diff файла пример.ts', exact: true }).waitFor();
     await page.getByRole('table', { name: 'Строки изменений', exact: true }).getByText('export const value = 2;', { exact: true }).waitFor();
    await page.getByRole('searchbox', { name: 'Фильтр файлов' }).fill('нет-такого-файла');
    await page.getByText('По этому фильтру файлы не найдены.', { exact: true }).waitFor();
    await page.getByRole('button', { name: 'Показать все файлы', exact: true }).click();
    await geometry('linked-diff-wide');
     await page.getByRole('button', { name: 'Staged · В индексе', exact: true }).click();
     await page.getByText('В индексе нет изменений.', { exact: true }).waitFor();
     await page.getByRole('button', { name: 'Unstaged · В рабочем дереве', exact: true }).click();
     await page.getByRole('button', { name: 'Замечание к строке 1 (Стало) файла пример.ts', exact: true }).click();
     await page.getByRole('textbox', { name: 'Текст замечания worktree' }).fill('Почему значение меняется на 2? Предложите проверку без изменения кода.');
     await page.getByRole('button', { name: 'Сохранить замечание', exact: true }).click();
     await page.getByText('Замечание сохранено. Обработка ИИ запускается отдельно.', { exact: true }).waitFor();
     await page.getByRole('button', { name: /^Замечания 1 открыто/ }).click();
     const remarks = page.locator('.remarks');
     await remarks.getByRole('combobox', { name: 'Модель ревью', exact: true }).selectOption('fixture/reviewer');
     await saveAiProfile(remarks);
     await remarks.getByRole('button', { name: 'Обработать все открытые (1)', exact: true }).click();
     await remarks.locator('.reply[data-status="Answered"]').waitFor();
     const comment = remarks.locator('.remark').filter({ hasText: 'Почему значение меняется на 2?' });
     await comment.getByRole('button', { name: 'Закрыть замечание', exact: true }).click();
     await comment.waitFor({ state: 'hidden' });
     await remarks.getByRole('button', { name: 'Закрытые', exact: true }).click();
     await comment.getByRole('button', { name: 'Открыть заново', exact: true }).click();
     await remarks.getByRole('button', { name: 'Открытые', exact: true }).click();
     await comment.getByRole('button', { name: 'Исходная версия и история ответов', exact: true }).click();
     await comment.locator('.original-context pre').filter({ hasText: '+export const value = 2;' }).waitFor();
     await geometry('remarks-wide');
     await page.getByRole('button', { name: 'Diff', exact: true }).click();
    await page.evaluate(() => document.documentElement.style.fontSize = '125%'); await geometry('linked-diff-125', 1.25);
    await page.evaluate(() => document.documentElement.style.fontSize = '');
  }
  const cdp = await context.newCDPSession(page); const { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } });
   await page.waitForFunction(() => innerWidth <= 650); await geometry('worktree-narrow');
   await page.getByRole('button', { name: /^Замечания \d+ открыто/ }).click();
   await geometry('remarks-narrow');
  await page.getByRole('link', { name: 'Worktree репозитория', exact: true }).click();
  await page.getByRole('heading', { name: /^Worktree/ }).waitFor(); await geometry('repository-narrow');
  assert.deepEqual(taskRequests, [], 'Repository pages must not call Task/Process APIs');
   assert(writes.every(path => path.includes('/git/review/')), 'Only explicitly requested review actions can write');
   if (live) assert.deepEqual(writes, [], 'Installed check is read-only');
   assert.deepEqual(errors, [], 'Browser errors');
  await writeFile(resolve(output, 'browser-result.json'), JSON.stringify({ live, projectId, liveDiffChecked: !!liveComparison, checks, writes, taskRequests, errors }, null, 2));
   console.log('PASS visible Chrome repository/worktree: ' + checks.length + ' layouts; local comparisons, explicit review actions, no task/process API. ' + output);
} finally { await browser.close(); }
