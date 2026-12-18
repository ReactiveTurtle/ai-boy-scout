import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { execFileSync } from 'node:child_process';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1. Read-only installed UI; no clear/retry/decision/SM writes.');
const [destination, packagePath] = process.argv.slice(2), output = resolve(destination);
await mkdir(output, { recursive: false });
const base = 'http://127.0.0.1:5207', projectId = '37db93da-0111-4b8f-ba22-db7b003d91bb';
const originalId = '50d7d8da-2824-4d45-ae96-0e0e71b4ed66';
let context, page; const checks = [], errors = [], blockedWrites = [], screenshots = [];
try {
  execFileSync('powershell.exe', ['-NoProfile', '-File', 'tests/ProjectScreenChromeProbe/desktop.ps1', '-Output', join(output, 'desktop.json')], { stdio: 'pipe' });
  const desktop = JSON.parse((await readFile(join(output, 'desktop.json'), 'utf8')).replace(/^\uFEFF/, ''));
  assert(desktop.inputDesktopOpened && desktop.inputDesktop === 'Default' && desktop.userInteractive, 'Interactive desktop is not confirmed available; no visible UI proof.');
  const manifest = JSON.parse(await readFile(join(resolve(packagePath), 'plugin.json'), 'utf8'));
  const catalog = await (await fetch(base + '/api/plugins')).json();
  assert.equal(catalog.plugins.find(item => item.id === 'git-worktrees')?.version, manifest.version);
  const served = Buffer.from(await (await fetch(`${base}/api/plugins/git-worktrees/assets/ui/main.js?v=${manifest.version}`)).arrayBuffer());
  const hash = data => createHash('sha256').update(data).digest('hex');
  assert.equal(hash(served), hash(await readFile(join(resolve(packagePath), 'ui/main.js'))));
  const queuePath = `/api/plugins/git-worktrees/projects/${projectId}/removal-queue`;
  const before = (await (await fetch(base + queuePath)).json()).items.find(job => job.requestId === originalId);
  assert(before && before.archive.canRetry && before.archive.inboxId === 1835208 && !before.archive.deletionStarted);
  const name = before.directory.replaceAll('\\', '/').split('/').at(-1);
  const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? 'C:/Users/denis.aktuganov/AppData/Local/npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs'));
  context = await chromium.launchPersistentContext(join(output, 'owned-profile'), { channel: 'chrome', headless: false, viewport: null, args: ['--start-maximized'] });
  await context.route('**/api/**', route => {
    if (!['GET', 'HEAD', 'OPTIONS'].includes(route.request().method())) { blockedWrites.push({ method: route.request().method(), url: route.request().url() }); return route.abort(); }
    return route.continue();
  });
  page = context.pages()[0]; page.setDefaultTimeout(60000); page.on('pageerror', error => errors.push(error.message));
  const shot = async name => { const path = join(output, name + '.png'); await page.screenshot({ path, timeout: 10000 }); screenshots.push(path); };
  await page.goto(`${base}/projects/${projectId}`, { waitUntil: 'domcontentloaded', timeout: 60000 });
  const list = page.locator('tg-worktree-catalog');
  await list.getByRole('searchbox', { name: 'Поиск worktree' }).fill(name);
  const row = list.locator('.worktree-card[data-tree]').filter({ hasText: name });
  await row.waitFor(); assert.equal(await row.count(), 1);
  const owner = row.locator('tg-worktree-remove'), decision = owner.locator('.row-decision .removal-decision');
  await decision.getByRole('button', { name: 'Повторить', exact: true }).waitFor();
  assert(await decision.getByRole('button', { name: 'Повторить', exact: true }).isEnabled());
  assert((await owner.locator('.removal-state').innerText()).includes('Можно повторить'));
  assert.equal(await decision.locator('.decision-delivery').count(), 0);
  assert((await decision.innerText()).includes('1835208'));
  await row.scrollIntoViewIfNeeded(); await shot('installed-local-retry');
  const repair = decision.locator('tg-worktree-git-lock');
  const inspect = repair.getByRole('button', { name: 'Проверить Git-lock', exact: true });
  await inspect.focus(); await page.keyboard.press('Enter');
  const clear = repair.getByRole('button', { name: 'Удалить подтверждённый lock…', exact: true });
  await clear.waitFor(); assert(await clear.isDisabled());
  assert(!(await repair.getByRole('checkbox').isChecked()));
  await repair.getByText(/Это не доказывает, что Git завершён/).waitFor();
  const font = await inspect.evaluate(node => getComputedStyle(node).fontSize); assert.equal(font, '14px');
  await decision.scrollIntoViewIfNeeded(); await shot('installed-git-lock');
  await decision.getByRole('button', { name: 'Подробности предыдущей попытки', exact: true }).click();
  const details = owner.locator('dialog.removal-problems-dialog[open]'); await details.waitFor();
  assert((await details.innerText()).includes('git-metadata/index.lock'));
  await shot('installed-original-cause'); await details.getByRole('button', { name: 'Закрыть', exact: true }).click();
  const after = (await (await fetch(base + queuePath)).json()).items.find(job => job.requestId === originalId);
  assert.equal(after.requestId, before.requestId); assert.equal(after.archive.decisionId, before.archive.decisionId);
  assert.equal(after.archive.inboxId, before.archive.inboxId); assert.equal(after.state, before.state);
  assert.equal(after.archive.deletionStarted, false);
  await decision.scrollIntoViewIfNeeded(); await shot('installed-final');
  checks.push('Exact installed version/bundle SHA256; original legacy request and AInbox1835208 preserved; enabled direct retry without AInbox delivery gate');
  checks.push('Actual read-only Git-lock GET via Enter; available file is not declared stale; confirmation unchecked/clear disabled; 14px button; original full cause remains discoverable');
  assert.deepEqual(blockedWrites, []); assert.deepEqual(errors, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, installed: true, version: manifest.version, bundleSha256: hash(served), checks, screenshots, errors, blockedWrites,
    originalId, inboxId: before.archive.inboxId, decisionId: before.archive.decisionId, realCommands: false, numericViewport: false }, null, 2));
  console.log('PASS actual installed read-only Git-lock UI, visible maximized Chrome: ' + output);
} catch (error) {
  try { await page?.screenshot({ path: join(output, 'failure-actual.png'), timeout: 5000 }); } catch {}
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: false, error: error.message, checks, screenshots, errors, blockedWrites }, null, 2)); throw error;
} finally { await context?.close(); }
