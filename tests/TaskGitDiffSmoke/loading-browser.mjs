import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
const output = resolve(process.argv[2] ?? 'artifacts/task-git-diff/loading');
await mkdir(output, { recursive: true });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA,
  'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null });
const page = await context.newPage();
page.setDefaultTimeout(60000);
const errors = [], writes = [], evidence = { api: [], opens: [] };
page.on('pageerror', error => errors.push(error.message));
await context.route('**/*', route => {
  const request = route.request(), url = new URL(request.url());
  if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) {
    writes.push(url.pathname); return route.abort();
  }
  if (['http:', 'https:'].includes(url.protocol) && !['127.0.0.1', 'localhost', '[::1]'].includes(url.hostname)) return route.abort();
  return route.continue();
});
await page.addInitScript(() => {
  window.__diffLongTasks = [];
  new PerformanceObserver(list => window.__diffLongTasks.push(...list.getEntries().map(entry => ({ start: entry.startTime, duration: entry.duration }))))
    .observe({ type: 'longtask', buffered: true });
});

try {
  let taskPath = process.env.DIFF_TASK_PATH;
  if (!taskPath) {
    const projects = await (await page.request.get(base + '/api/projects')).json();
    for (const project of projects) {
      const tasks = await (await page.request.get(`${base}/api/projects/${project.id}/tasks`)).json();
      const task = tasks.find(task => !task.isArchived);
      if (task) { taskPath = `/projects/${project.id}/tasks/${task.id}`; break; }
    }
  }
  assert(taskPath, 'Need an existing task; optionally set DIFF_TASK_PATH.');
  evidence.taskPath = taskPath;
  const api = base + '/api' + taskPath + '/git/diff';
  for (let index = 0; index < 3; index++) {
    const start = performance.now();
    const response = await page.request.get(api);
    const body = await response.body(), snapshot = JSON.parse(body);
    assert(response.ok());
    evidence.api.push({ ms: performance.now() - start, state: snapshot.state, message: snapshot.message, baseCommit: snapshot.baseCommit,
      version: snapshot.version, bytes: body.length, files: snapshot.files.length,
      untracked: snapshot.files.filter(file => file.source === 'Untracked').length,
      patchChars: snapshot.files.reduce((sum, file) => sum + (file.patch?.length ?? 0), 0) });
    console.log('API', JSON.stringify(evidence.api.at(-1)));
    await writeFile(resolve(output, 'timing.json'), JSON.stringify(evidence, null, 2));
  }
  for (let index = 0; index < 3; index++) {
    await page.goto(base + taskPath + '?panel=task');
    const tab = page.getByRole('tab', { name: 'Diff', exact: true });
    await tab.waitFor();
    const start = await page.evaluate(() => performance.now());
    const response = page.waitForResponse(response => response.url() === api);
    await tab.click();
    const snapshot = await (await response).json();
    const responseAt = await page.evaluate(() => performance.now());
    await page.waitForFunction(() => {
      const panel = document.querySelector('#task-diff-panel');
      return panel?.querySelector('[aria-busy="false"]') && (panel.querySelector('.base code') || panel.querySelector('[role="alert"]'));
    });
    const ready = await page.evaluate(start => ({ elapsedMs: performance.now() - start,
      longTasks: window.__diffLongTasks.filter(task => task.start >= start),
      cards: document.querySelectorAll('#task-diff-panel article').length,
      rows: document.querySelectorAll('#task-diff-panel tbody tr').length,
      error: document.querySelector('#task-diff-panel [role="alert"]')?.textContent ?? null }), start);
    assert.equal(ready.cards, snapshot.state === 'Ready' ? Math.min(5, snapshot.files.length) : 0);
    if (snapshot.state !== 'Ready') assert(ready.error?.includes(snapshot.message), 'The API limitation must be visible, not an endless spinner or a partial Diff.');
    evidence.opens.push({ ...ready, state: snapshot.state, message: snapshot.message, responseMs: responseAt - start });
    console.log('Open', JSON.stringify(evidence.opens.at(-1)));
  }
  assert.deepEqual(errors, []); assert.deepEqual(writes, []);
  await page.screenshot({ path: resolve(output, 'opened.png'), fullPage: true });
  console.log(JSON.stringify(evidence, null, 2));
} catch (error) {
  evidence.failure = String(error);
  evidence.panelText = await page.locator('#task-diff-panel').innerText().catch(() => 'unavailable');
  await page.screenshot({ path: resolve(output, 'failure.png'), fullPage: true }).catch(() => {});
  throw error;
} finally {
  await writeFile(resolve(output, 'timing.json'), JSON.stringify({ ...evidence, errors, writes }, null, 2));
  await browser.close();
}
