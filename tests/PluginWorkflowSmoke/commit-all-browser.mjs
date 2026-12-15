import assert from 'node:assert/strict';
import { saveAiProfile } from '../Fixtures/ai-profile-browser.mjs';
import { execFileSync } from 'node:child_process';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join, sep } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [base, projectId, directory, folder] = process.argv.slice(2), output = resolve(folder);
assert(resolve(directory).startsWith(output + sep), 'Mutations only in owned fixture');
await mkdir(output, { recursive: true });
const git = (...args) => execFileSync('git', ['--no-pager', '--no-optional-locks', ...args], { cwd: directory, encoding: 'utf8', windowsHide: true }).trim();
await writeFile(join(directory, 'browser-new.txt'), 'committed by the AI button\n');
await writeFile(join(directory, 'browser-staged-only.txt'), 'staged-only content\n');
await writeFile(join(directory, 'browser-both.txt'), 'staged content\n');
git('add', 'browser-staged-only.txt', 'browser-both.txt');
await writeFile(join(directory, 'browser-both.txt'), 'staged and unstaged final content\n');
const head = git('rev-parse', 'HEAD');
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const errors = [], posts = [], geometry = [];
try {
  const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(60000);
  page.on('pageerror', error => errors.push(error.message));
  page.on('request', request => { if (request.method() === 'POST') posts.push(new URL(request.url()).pathname); });
  const commit = page.locator('tg-git-commit');
  await page.goto(`${base}/projects/${projectId}/worktree?${new URLSearchParams({ directory })}`);
  await page.waitForFunction(() => !!document.querySelector('tg-git-commit')?.state?.allToken && !document.querySelector('tg-git-commit')?.loading);
  await commit.locator('summary[aria-label="Создать коммит"]').click();
  await commit.getByRole('combobox', { name: 'Модель сообщения коммита', exact: true }).selectOption('fixture/commit-message');
  await saveAiProfile(commit);
  const button = commit.getByRole('button', { name: 'Закоммитить с ИИ', exact: true });
  assert(await button.isEnabled(), 'Both staged and unstaged changes must enable the AI commit without a message');
  const counts = await commit.evaluate(node => ({ staged: node.state.staged.files.length, unstaged: node.state.unstaged.files.length, unique: node.allFiles.length }));
  assert(counts.staged >= 2 && counts.unstaged >= 2);
  await commit.locator('.commit-counts').getByText(`Staged · ${counts.staged}`, { exact: true }).waitFor();
  await commit.locator('.commit-counts').getByText(`Unstaged · ${counts.unstaged}`, { exact: true }).waitFor();
  await commit.locator('summary').filter({ hasText: `Состав ИИ-коммита · файлов: ${counts.unique}` }).click();
  const stagedGroup = commit.getByRole('region', { name: 'Staged · В индексе', exact: true }), unstagedGroup = commit.getByRole('region', { name: 'Unstaged · В рабочем дереве', exact: true });
  assert((await stagedGroup.innerText()).includes('browser-staged-only.txt'));
  assert((await stagedGroup.innerText()).includes('browser-both.txt') && (await unstagedGroup.innerText()).includes('browser-both.txt'), 'Same file visible in both groups, not overwritten by path deduplication');
  assert((await unstagedGroup.innerText()).includes('browser-new.txt'));
  assert.equal(await commit.getByRole('textbox', { name: 'Сообщение коммита', exact: true }).isVisible(), false, 'Manual workflow is secondary');
  async function layout(name, scale = 1) {
    const result = await commit.evaluate(node => {
      const editor = node.shadowRoot.querySelector('.editor'), rect = editor.getBoundingClientRect();
      const picker = editor.querySelector('tg-ai-profile').shadowRoot;
      const controls = [...editor.querySelectorAll('button,select'), ...picker.querySelectorAll('button,select')].filter(node => node.getClientRects().length);
      return { left: rect.left, right: rect.right, top: rect.top, bottom: rect.bottom, height: innerHeight, width: innerWidth, overflow: document.documentElement.scrollWidth > innerWidth + 1,
        clipped: controls.filter(node => node.scrollWidth > node.clientWidth + 3).map(node => node.textContent),
        select: getComputedStyle(picker.querySelector('select')).fontSize,
        buttons: controls.filter(node => node.matches('button')).map(node => getComputedStyle(node).fontSize) };
    });
    assert(result.left >= 0 && result.right <= result.width + 1 && !result.overflow, name); assert.deepEqual(result.clipped, [], name);
    assert(result.top >= 0 && result.bottom <= result.height - 8, `${name}: editor must stay vertically inside the window`);
    assert.equal(result.select, `${16 * scale}px`); assert(result.buttons.every(size => parseFloat(size) >= 14 * scale));
    geometry.push({ name, ...result }); await page.screenshot({ path: join(output, `${name}.png`), fullPage: true });
  }
  await layout('ai-commit-wide');
  await page.evaluate(() => document.documentElement.style.fontSize = '125%'); await layout('ai-commit-125', 1.25);
  await page.evaluate(() => document.documentElement.style.fontSize = '');
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } });
  await page.waitForFunction(() => innerWidth <= 650); await layout('ai-commit-narrow');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } }); await page.waitForFunction(() => innerWidth > 1000);
  let release, captured; const gate = new Promise(resolve => release = resolve), capture = new Promise(resolve => captured = resolve);
  await page.route('**/commit-all', async route => { captured(); await gate; await route.continue(); });
  await button.click(); await capture;
  const status = commit.getByRole('status', { name: 'Подготовка коммита', exact: true }); await status.waitFor();
  assert.equal(await commit.locator('.editor').getAttribute('aria-busy'), 'true');
  assert(await status.evaluate(node => getComputedStyle(node, '::before').borderTopStyle === 'solid' && getComputedStyle(node, '::before').animationName === 'plugin-loading'));
  await page.emulateMedia({ reducedMotion: 'reduce' }); assert.equal(await status.evaluate(node => getComputedStyle(node, '::before').animationName), 'none');
  assert.equal(git('rev-parse', 'HEAD'), head, 'No commit before the request is admitted');
  release(); await commit.getByRole('status').filter({ hasText: 'ИИ-коммит всех изменений создан локально.' }).waitFor();
  assert.notEqual(git('rev-parse', 'HEAD'), head); assert.equal(git('show', 'HEAD:browser-new.txt'), 'committed by the AI button'); assert.equal(git('show', 'HEAD:browser-staged-only.txt'), 'staged-only content'); assert.equal(git('show', 'HEAD:browser-both.txt'), 'staged and unstaged final content'); assert.equal(git('status', '--porcelain'), '');
  assert.deepEqual(posts.filter(path => /\/(commit-all|commit|suggest)$/.test(path)), [`/api/plugins/git-commit/projects/${projectId}/commit-all`], 'One click, one automatic workflow, no second manual commit');
  assert(await button.isDisabled(), 'Clean state blocks an empty follow-up commit');
  await page.screenshot({ path: join(output, 'ai-commit-result.png'), fullPage: true });
  assert.deepEqual(errors, []);
  await writeFile(join(output, 'commit-all-browser-result.json'), JSON.stringify({ passed: true, head: git('rev-parse', 'HEAD'), posts, errors, geometry, spinner: true, reducedMotion: true }, null, 2));
  console.log(`PASS visible Chrome one-click all-worktree AI commit: ${output}`);
} finally { await browser.close(); }
