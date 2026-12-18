import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { execFileSync } from 'node:child_process';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1. Read-only installed UI; never submit user retry/check/decision/SM commands.');
const [destination, packagePath] = process.argv.slice(2), output = resolve(destination);
await mkdir(output, { recursive: false });
const base = 'http://127.0.0.1:5207', projectId = '37db93da-0111-4b8f-ba22-db7b003d91bb';
let context, page; const checks = [], errors = [], blockedWrites = [];
try {
  execFileSync('powershell.exe', ['-NoProfile', '-File', 'tests/ProjectScreenChromeProbe/desktop.ps1', '-Output', join(output, 'desktop.json')]);
  const desktop = JSON.parse((await readFile(join(output, 'desktop.json'), 'utf8')).replace(/^\uFEFF/, ''));
  assert(desktop.inputDesktopOpened && desktop.inputDesktop === 'Default' && desktop.userInteractive, 'Unlock Windows before visible UI verification; no lock-screen bypass.');
  const manifest = JSON.parse(await readFile(join(resolve(packagePath), 'plugin.json'), 'utf8'));
  const catalog = await (await fetch(base + '/api/plugins')).json();
  assert.equal(catalog.plugins.find(item => item.id === 'git-worktrees')?.version, manifest.version);
  const served = Buffer.from(await (await fetch(`${base}/api/plugins/git-worktrees/assets/ui/main.js?v=${manifest.version}`)).arrayBuffer());
  const hash = data => createHash('sha256').update(data).digest('hex');
  assert.equal(hash(served), hash(await readFile(join(resolve(packagePath), 'ui/main.js'))));
  const queuePath = `/api/plugins/git-worktrees/projects/${projectId}/removal-queue`;
  const queue = (await (await fetch(base + queuePath)).json()).items;
  const before = queue.find(job => !job.archiveOnly && job.state === 'Unknown') ?? queue.find(job => !job.archiveOnly && ['Deferred', 'AwaitingDecision', 'AwaitingDelivery'].includes(job.state));
  assert(before, 'No existing failed/Unknown deletion. Never fabricate or resume a user deletion for verification.');
  const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? 'C:/Users/denis.aktuganov/AppData/Local/npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs'));
  context = await chromium.launchPersistentContext(join(output, 'owned-profile'), { channel: 'chrome', headless: false, viewport: null, args: ['--start-maximized'] });
  await context.route('**/api/**', route => {
    if (!['GET', 'HEAD', 'OPTIONS'].includes(route.request().method())) { blockedWrites.push({ method: route.request().method(), url: route.request().url() }); return route.abort(); }
    return route.continue();
  });
  page = context.pages()[0]; page.setDefaultTimeout(60000); page.on('pageerror', error => errors.push(error.message));
  await page.goto(`${base}/projects/${projectId}`, { waitUntil: 'domcontentloaded', timeout: 60000 });
  const owner = page.locator('tg-worktree-removal-queue');
  await owner.getByRole('button', { name: 'Очередь удаления', exact: true }).click();
  const panel = owner.getByRole('dialog', { name: 'Очередь удаления worktree', exact: true });
  const operation = panel.locator(`[data-request-id="${before.requestId}"]`); await operation.waitFor();
  const action = operation.getByRole('button', { name: before.state === 'Unknown' || !before.archive?.canRetry ? 'Проверить результат' : 'Повторить', exact: true });
  await action.waitFor(); assert(await action.isEnabled());
  assert.equal(await operation.locator('.decision-delivery').count(), 0);
  const text = await operation.innerText();
  assert(!text.includes('Восстановите подключение AInbox') && !text.includes('Ожидаем подтверждения запроса в AInbox'));
  assert.equal(await action.evaluate(button => getComputedStyle(button).fontSize), '14px');
  await operation.scrollIntoViewIfNeeded(); await page.screenshot({ path: join(output, 'installed-local-result.png'), timeout: 10000 });
  const detail = operation.getByRole('button', { name: 'Подробности предыдущей попытки', exact: true });
  if (await detail.count()) {
    await detail.click(); const problems = owner.locator('dialog.removal-problems-dialog[open]'); await problems.waitFor();
    await page.screenshot({ path: join(output, 'installed-original-history.png'), timeout: 10000 });
    await problems.getByRole('button', { name: 'Закрыть', exact: true }).click();
  }
  const after = (await (await fetch(base + queuePath)).json()).items.find(job => job.requestId === before.requestId);
  assert(after); assert.equal(after.state, before.state);
  assert.equal(after.archive?.decisionId, before.archive?.decisionId); assert.equal(after.archive?.inboxId, before.archive?.inboxId);
  assert.equal(after.recovery?.decisionId, before.recovery?.decisionId); assert.equal(after.recovery?.inboxId, before.recovery?.inboxId);
  assert.equal(after.recovery?.continuedBy, before.recovery?.continuedBy);
  await operation.scrollIntoViewIfNeeded(); await page.screenshot({ path: join(output, 'installed-final.png'), timeout: 10000 });
  checks.push('Actual installed version and bundle SHA256 match; existing failed/Unknown operation exposes local action without delivery gate');
  checks.push('Cause/history accessible in original operation; UUIDs/Inbox IDs/state unchanged; no user mutation submitted');
  assert.deepEqual(blockedWrites, []); assert.deepEqual(errors, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, installed: true, version: manifest.version, bundleSha256: hash(served), requestId: before.requestId,
    state: before.state, checks, errors, blockedWrites, realCommands: false, numericViewport: false, unverified: 'Native retries/Unknown reconciliation/decisions exercised only on owned fixtures, not user worktrees.' }, null, 2));
  console.log('PASS actual installed read-only failed-deletion UI in visible maximized Chrome: ' + output);
} catch (error) {
  try { await page?.screenshot({ path: join(output, 'failure-actual.png'), timeout: 5000 }); } catch {}
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: false, error: error.message, checks, errors, blockedWrites }, null, 2)); throw error;
} finally { await context?.close(); }
