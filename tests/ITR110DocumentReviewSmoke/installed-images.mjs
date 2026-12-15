import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve } from 'node:path';

// Server-read-only operational check of the installed UI; never submit a user's comment or approval.
const { chromium } = createRequire(import.meta.url)(process.argv[2]);
const base = 'http://127.0.0.1:5207';
const evidence = resolve('artifacts/agent-context-installed');
await mkdir(evidence, { recursive: true });
async function get(path) {
  const response = await fetch(base + path);
  assert(response.ok, `${path}: HTTP ${response.status}`);
  return response.json();
}
assert.equal((await get('/api/health')).status, 'ok');
let target;
for (const project of await get('/api/projects')) {
  for (const task of await get(`/api/projects/${project.id}/tasks`)) {
    const response = await fetch(`${base}/api/projects/${project.id}/tasks/${task.id}/process-run`);
    if (!response.ok) continue;
    const run = await response.json();
    if (run.status !== 'Superseded' && run.artifacts.some(artifact => artifact.kind === 'Markdown')) {
      target = { project, task, run }; break;
    }
  }
  if (target) break;
}
assert(target, 'No task with a document is available for a read-only composer check');
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
try {
  const page = await browser.newPage({ viewport: null });
  const errors = [], writes = [];
  page.on('pageerror', error => errors.push(error.message));
  await page.route('**/api/**', route => {
    if (!['GET', 'HEAD'].includes(route.request().method())) {
      writes.push(route.request().url()); return route.abort('blockedbyclient');
    }
    return route.continue();
  });
  const path = `/projects/${target.project.id}/tasks/${target.task.id}`;
  await page.goto(base + path);
  await page.getByRole('tab', { name: 'Артефакты', exact: true }).click();
  const workspace = page.getByRole('region', { name: 'Документы задачи', exact: true });
  await workspace.getByRole('button', { name: 'Комментарий к документу', exact: true }).click();
  const form = workspace.locator('app-agent-context-form');
  const text = form.getByRole('textbox', { name: 'Замечание', exact: true });
  await text.fill('Проверочный локальный черновик — не отправлять');
  const png = Buffer.from(await readFile('tests/Fixtures/reply-image.png.base64', 'utf8'), 'base64');
  await form.locator('input[type=file]').setInputFiles({ name: 'Проверка вложения.png', mimeType: 'image/png', buffer: png });
  await form.getByRole('img').evaluate(img => img.decode());
  await form.getByRole('button', { name: 'Открыть изображение «Проверка вложения.png»', exact: true }).click();
  const dialog = page.getByRole('dialog', { name: 'Просмотр изображений' });
  await dialog.getByRole('img').evaluate(img => img.decode());
  await page.keyboard.press('Escape');
  await dialog.waitFor({ state: 'detached' });
  assert.equal(await text.inputValue(), 'Проверочный локальный черновик — не отправлять');
  assert.equal(await text.evaluate(el => getComputedStyle(el).fontSize), '16px');
  await form.screenshot({ path: resolve(evidence, 'document-comment-form.png') });
  await form.getByRole('button', { name: 'Отмена', exact: true }).click();
  await form.waitFor({ state: 'detached' });
  assert.deepEqual(writes, [], 'Installed check attempted to change the task');
  assert.deepEqual(errors, []);
  await writeFile(resolve(evidence, 'result.json'), JSON.stringify({ passed: true, url: base + path, writes, errors, scope: 'read-only local draft, attachment preview and cancel; no agent submission' }, null, 2));
  console.log(`PASS installed TodoGraph: shared document-comment form, local PNG preview, viewer and cancel; no task changes. Evidence: ${evidence}`);
} finally { await browser.close(); }
