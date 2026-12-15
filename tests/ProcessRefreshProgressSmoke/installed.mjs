import assert from 'node:assert/strict';
import { mkdir } from 'node:fs/promises';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
import { randomUUID } from 'node:crypto';

assert(process.env.BOY_SCOUT_VERIFY_SESSION, 'Run through scripts/invoke-verify.ps1');
const base = 'http://127.0.0.1:5207';
const get = async path => {
  const response = await fetch(base + path, { signal: AbortSignal.timeout(15000) });
  assert(response.ok, `${path}: HTTP ${response.status}`);
  return response.json();
};
assert.equal((await get('/api/health')).status, 'ok');
let selected;
for (const project of await get('/api/projects')) {
  const tasks = await get(`/api/projects/${project.id}/tasks`);
  for (const task of tasks.slice(0, 12)) {
    const timeline = await get(`/api/projects/${project.id}/tasks/${task.id}/timeline?pageSize=50`);
    assert.equal(typeof timeline.timing.measuredRefreshes, 'number');
    assert.equal(typeof timeline.timing.unmeasuredRefreshes, 'number');
    const attempt = timeline.items.find(item => item.kind === 'ProcessRefresh');
    if (attempt) { selected = { project, task, attempt }; break; }
  }
  if (selected) break;
}
const { chromium } = await import(pathToFileURL(resolve(process.argv[2], 'index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
try {
  const page = await browser.newPage({ viewport: null, locale: 'ru-RU' });
  const errors = [];
  const scripts = [];
  page.on('pageerror', error => errors.push(error.message));
  page.on('response', response => {
    if (response.ok() && response.url().endsWith('.js')) scripts.push(response.text().catch(() => ''));
  });
  await page.goto(`${base}/projects/${selected?.project.id ?? randomUUID()}/tasks/${selected?.task.id ?? randomUUID()}`);
  if (selected) {
    await page.getByRole('tab', { name: 'Хронология', exact: true }).click();
    const timeline = page.getByRole('region', { name: 'Хронология этапов', exact: true });
    await timeline.locator('.pagination[aria-busy="false"]').waitFor();
    const attempt = timeline.locator(`[data-execution-id="${selected.attempt.id}"]`);
    for (let count = 0; count < 5 && !await attempt.count(); count++) {
      const more = timeline.getByRole('button', { name: 'Загрузить ещё', exact: true });
      if (!await more.count()) break;
      await more.click();
      await timeline.locator('.pagination[aria-busy="false"]').waitFor();
    }
    await attempt.waitFor();
    await attempt.getByRole('region', { name: 'Обновление процесса в хронологии', exact: true }).waitFor();
    await mkdir(resolve('artifacts/process-refresh-progress'), { recursive: true });
    await attempt.scrollIntoViewIfNeeded();
    await page.screenshot({ path: resolve('artifacts/process-refresh-progress/installed-chronology.png'), fullPage: true });
    console.log(`PASS installed chronology: actual saved attempt ${selected.attempt.refresh.id}, status ${selected.attempt.refresh.status}, timing ${selected.attempt.refresh.timing ? 'measured' : 'honestly unknown'}. Read-only; no assessment started/continued.`);
  } else {
    await page.getByRole('heading', { name: 'Задача не найдена', exact: true }).waitFor();
    console.log('No existing attempt found in the sampled tasks; installed task-page bundle checked without creating fixture data.');
  }
  // Minification may encode localized labels as Unicode escapes.
  const source = (await Promise.all(scripts)).join('\n')
    .replace(/\\u([0-9a-fA-F]{4})/g, (_, hex) => String.fromCharCode(parseInt(hex, 16)))
    .replace(/\\x([0-9a-fA-F]{2})/g, (_, hex) => String.fromCharCode(parseInt(hex, 16)));
  assert(source.includes('Прогресс обновления процесса') && source.includes('Обновление процесса · попытка №'), 'Published UI lacks progress/chronology changes');
  assert.deepEqual(errors, []);
  console.log('PASS installed API/UI: healthy, timing contract present, updated task page loads in maximized visible Google Chrome without page errors.');
} finally { await browser.close(); }
