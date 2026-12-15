import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
import path from 'node:path';
import os from 'node:os';

assert(process.env.BOY_SCOUT_VERIFY_SESSION, 'Run through scripts/invoke-verify.ps1');
const require = createRequire(import.meta.url);
const { chromium } = require(path.join(os.tmpdir(), 'opencode', 'node_modules', 'playwright'));
const base = 'http://127.0.0.1:5207';
const project = '37db93da-0111-4b8f-ba22-db7b003d91bb';
const task = 'b10316b4-1c55-4b35-b726-ccfc10630d2f';
const api = `/api/projects/${project}/tasks/${task}/process-run`;
const before = await (await fetch(base + api)).json();
const nonexistent = await fetch(`${base}/api/projects/00000000-0000-0000-0000-000000000000/tasks/00000000-0000-0000-0000-000000000000/process-run/refresh/restart`, {
  method: 'POST', headers: { 'content-type': 'application/json' },
  body: JSON.stringify({ expectedRunId: '00000000-0000-0000-0000-000000000000', expectedRefreshId: 1 }),
});
assert.equal(nonexistent.status, 404, 'Published restart route/DI did not resolve');
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
try {
  const page = await browser.newPage({ viewport: null, locale: 'ru-RU' });
  const errors = [];
  const mutations = [];
  page.on('pageerror', error => errors.push(error.message));
  page.on('request', request => { if (request.method() !== 'GET' && request.url().includes(`/tasks/${task}/process-run/refresh`)) mutations.push(request.url()); });
  await page.goto(`${base}/projects/${project}/tasks/${task}`);
  const scripts = await page.locator('script[src]').evaluateAll(nodes => nodes.map(node => node.src));
  assert(scripts.length > 0);
  if (before.refresh && ['Interrupted', 'Failed'].includes(before.refresh.status) && ['Stopped', 'Completed'].includes(before.status) && before.hasProcessChanges) {
    const restart = page.getByRole('button', { name: 'Начать оценку заново', exact: true });
    await restart.waitFor();
    assert(await restart.isEnabled());
    if (before.refresh.canContinue) await page.getByRole('button', { name: 'Продолжить обновление', exact: true }).waitFor();
    page.once('dialog', dialog => dialog.dismiss());
    await restart.click();
    assert.deepEqual(mutations, [], 'Cancelled installed restart sent a real assessment request');
    const after = await (await fetch(base + api)).json();
    assert.equal(after.id, before.id); assert.equal(after.refresh.id, before.refresh.id); assert.equal(after.refresh.sessionId, before.refresh.sessionId);
    console.log('PASS: installed real Interrupted/Failed panel exposes Restart, preserves Continue and cancellation makes no mutation');
  } else if (before.refresh?.status === 'Completed' && !before.hasProcessChanges && before.refresh.runId !== before.id) {
    await page.getByRole('status', { name: 'Процесс обновлён', exact: true }).waitFor();
    await page.reload();
    await page.getByRole('status', { name: 'Процесс обновлён', exact: true }).waitFor();
    console.log('PASS: installed real completed assessment displays durable success after reload');
  } else {
    await page.locator('app-task-progress-page').waitFor();
    console.log('NOTE: real task is no longer in the restart/success eligibility state; controlled UI cases cover both');
  }
  assert.deepEqual(errors, []);
  console.log('PASS: published restart endpoint and task UI in visible maximized Google Chrome; no existing task was restarted');
} finally { await browser.close(); }
