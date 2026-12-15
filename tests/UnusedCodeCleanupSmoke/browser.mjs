import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { readFile, mkdir, writeFile } from 'node:fs/promises';
import { resolve, extname, sep } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1 with -SessionId.');
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.USERPROFILE, '.config/opencode/node_modules/playwright/index.mjs')));
const installed = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
const get = async path => {
  const response = await fetch(installed + path, { signal: AbortSignal.timeout(15000) });
  assert.equal(response.ok, true, `Read-only snapshot ${path}: ${response.status}`);
  return response.json();
};
// Real process snapshot; task data is synthetic. Never write to the installed API.
const processes = await get('/api/processes');
assert.ok(processes.length);
const definition = processes.find(item => item.blocks.some(block => block.stages.length)) ?? processes[0];
const stage = definition.blocks.flatMap(block => block.stages)[0];
assert.ok(stage);
const project = { id: 'cleanup-project', name: 'Проверка очистки кода', fullPath: 'C:\\fixture' };
const task = { id: 'cleanup-task', projectId: project.id, title: 'Проверка неизменности интерфейса', description: 'Изолированные данные без записи в пользовательскую базу.', images: [], isArchived: false };
const taskPath = `/api/projects/${project.id}/tasks/${task.id}`;
const run = { id: 'cleanup-run', processId: definition.id, projectTaskId: task.id, processName: definition.name, definitionRevision: definition.definitionRevision,
  status: 'WaitingForUser', currentStageId: stage.id, currentUserPrompt: 'Проверьте документ.', currentWaitRequestId: 'cleanup-wait',
  stages: [{ stageId: stage.id, title: stage.title, position: '1.1' }], stageExecutions: [], taskLog: [], artifacts: [
    { id: 'cleanup-document', kind: 'Markdown', name: 'Требования', content: '# Требования\n\nСохранить действующий интерфейс и возможность обсуждения строк.',
      documentType: 'Requirements', role: 'Material', status: 'Processed', createdAt: new Date().toISOString(), sourceArtifactId: null },
  ] };
const output = resolve('artifacts/unused-code-cleanup', new Date().toISOString().replace(/[:.]/g, '-'));
await mkdir(output, { recursive: true });
const root = resolve('src/TodoGraph.Api/wwwroot');
const writes = [], unknown = [], errors = [], screenshots = [], layouts = [];
const server = createServer(async (request, response) => {
  const pathname = new URL(request.url, 'http://fixture').pathname;
  const json = (value, status = 200) => { response.writeHead(status, { 'content-type': 'application/json' }); response.end(JSON.stringify(value)); };
  try {
    if (request.method !== 'GET') { writes.push(`${request.method} ${pathname}`); return json({ error: 'Writes forbidden' }, 405); }
    if (pathname.startsWith('/api/')) {
      if (pathname === '/api/processes') return json(processes);
      if (pathname === '/api/projects') return json([project]);
      if (pathname === '/api/plugins') return json({ apiVersion: 1, plugins: [], errors: [] });
      if (pathname === `/api/plugins/projects/${project.id}`) return json({ projectId: project.id, plugins: [] });
      if (pathname === '/api/opencode/models') return json([]);
      if (pathname === '/api/inbox/entries') return json({ items: [], sourceErrors: [], nextNotificationsBefore: null });
      if (pathname === taskPath) return json(task);
      if (pathname === taskPath + '/process-run') return json(run);
      if (pathname.endsWith('/artifact-comments') || pathname.endsWith('/history') || pathname.endsWith('/stage-automation')) return json([]);
      if (/\/(analyses|supplements|observations|timeline)$/.test(pathname)) return json({ items: [], nextCursor: null, timing: null });
      if (pathname === taskPath + '/application') { response.writeHead(204); return response.end(); }
      if (pathname === taskPath + '/git') return json({ state: 'NoDirectory', message: 'Папка ещё не выбрана.' });
      unknown.push(pathname); return json({ error: 'Unknown fixture endpoint' }, 404);
    }
    const file = resolve(root, extname(pathname) ? decodeURIComponent(pathname).slice(1) : 'index.html');
    assert.ok(file.startsWith(root + sep));
    const data = await readFile(file);
    response.writeHead(200, { 'content-type': ({ '.html': 'text/html', '.js': 'text/javascript', '.css': 'text/css', '.svg': 'image/svg+xml', '.wasm': 'application/wasm' })[extname(file)] ?? 'application/octet-stream' });
    response.end(data);
  } catch (error) { json({ error: String(error) }, 500); }
});
await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
try {
  const context = await browser.newContext({ viewport: null });
  const page = await context.newPage(); page.setDefaultTimeout(20000);
  page.on('pageerror', error => errors.push(error.message));
  const base = process.argv.includes('--installed') ? installed : `http://127.0.0.1:${server.address().port}`;
  // Even --installed uses controlled GET fixtures: no task is created and no model is called.
  if (process.argv.includes('--installed')) await page.route('**/api/**', async route => {
    const url = new URL(route.request().url());
    const response = await route.fetch({ url: `http://127.0.0.1:${server.address().port}${url.pathname}${url.search}` });
    return route.fulfill({ response });
  });
  const screenshot = async name => {
    const path = resolve(output, name + '.png'); await page.screenshot({ path, fullPage: true }); screenshots.push(path);
    const layout = await page.evaluate(() => ({ width: innerWidth, overflow: document.documentElement.scrollWidth > innerWidth + 1 }));
    layouts.push({ name, ...layout }); assert.equal(layout.overflow, false, name + ' page overflow');
  };
  const cdp = await context.newCDPSession(page);
  const { windowId } = await cdp.send('Browser.getWindowForTarget');
  const windowSize = async narrow => {
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: narrow ? 'normal' : 'maximized' } });
    if (narrow) await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 900 } });
    await page.waitForFunction(narrow => narrow ? innerWidth <= 600 : innerWidth > 700, narrow);
  };
  await page.goto(base + '/processes');
  await page.getByLabel('Текущий процесс', { exact: true }).selectOption(definition.id);
  await page.locator('.graph-panel[data-routing-pending="false"]').waitFor({ timeout: 60000 });
  const node = page.locator('.graph-node:not(.node-terminal)').first();
  const initialX = Number(await node.getAttribute('data-world-x'));
  await node.press('ArrowRight');
  await page.waitForFunction(x => Number(document.querySelector('.graph-node:not(.node-terminal)').dataset.worldX) === x + 10, initialX);
  await node.click();
  const editor = page.getByRole('region', { name: 'Редактор элемента графа', exact: true });
  await editor.getByLabel('Инструкции этапа', { exact: true }).waitFor();
  assert.equal(await editor.getByLabel('Название этапа', { exact: true }).inputValue(), stage.title);
  await screenshot('graph-wide'); await windowSize(true); await screenshot('graph-narrow');
  await windowSize(false);
  await editor.getByRole('button', { name: 'Закрыть редактор', exact: true }).click();
  const box = await node.boundingBox(); assert.ok(box);
  const beforeDrag = Number(await node.getAttribute('data-world-x'));
  await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2);
  await page.mouse.down(); await page.mouse.move(box.x + box.width / 2 + 40, box.y + box.height / 2 + 20, { steps: 8 }); await page.mouse.up();
  await page.waitForFunction(x => Number(document.querySelector('.graph-node:not(.node-terminal)').dataset.worldX) > x, beforeDrag);
  const scale = page.getByLabel('Масштаб графа', { exact: true });
  const beforeZoom = await scale.inputValue();
  await page.locator('.graph-viewport').hover({ position: { x: 100, y: 100 } }); await page.mouse.wheel(0, -100);
  await page.waitForFunction(value => document.querySelector('[aria-label="Масштаб графа"]').value !== value, beforeZoom);
  await page.goto(`${base}/projects/${project.id}/tasks/${task.id}?panel=artifacts`);
  const review = page.locator('app-artifact-review');
  await review.locator('app-rendered-markdown-block').first().waitFor();
  await review.getByRole('button', { name: 'Комментировать строку 3', exact: true }).click();
  const draft = review.getByRole('textbox', { name: 'Замечание', exact: true });
  await draft.fill('Несохранённый локальный черновик');
  await page.getByRole('tab', { name: /^Задача/ }).click();
  await page.getByRole('tab', { name: /^Артефакты/ }).click();
  assert.equal(await draft.inputValue(), 'Несохранённый локальный черновик');
  await screenshot('document-wide'); await windowSize(true); await screenshot('document-narrow');
  await windowSize(false);
  await page.goto(`${base}/projects/${project.id}/tasks/${task.id}?panel=progress`);
  await page.locator('#task-executor-state .run-heading-copy h2').waitFor();
  assert.equal(await page.locator('#task-executor-state .run-heading-copy h2').innerText(), stage.title);
  await screenshot('task-stage-wide');
  await page.goto(`${base}/feedback?processId=${definition.id}`);
  await page.getByRole('region', { name: 'Работа над улучшениями', exact: true }).waitFor();
  await page.getByRole('group', { name: 'Фильтр очереди', exact: true }).waitFor();
  await screenshot('feedback-wide'); await windowSize(true); await screenshot('feedback-narrow');
  assert.deepEqual(errors, []); assert.deepEqual(writes, []); assert.deepEqual(unknown, []);
  console.log('PASS: visible Chrome; graph editor and keyboard movement, current stage, rendered Markdown/local draft, feedback; wide/narrow; no API writes. ' + output);
} catch (error) {
  const pages = browser.contexts().flatMap(context => context.pages());
  if (pages[0]) await pages[0].screenshot({ path: resolve(output, 'failure.png'), fullPage: true });
  throw error;
} finally {
  await writeFile(resolve(output, 'result.json'), JSON.stringify({ screenshots, layouts, writes, unknown, errors, fixture: 'Synthetic task; installed read-only process/feedback snapshots; no backend/model execution proof.' }, null, 2));
  await browser.close(); await new Promise(resolve => server.close(resolve));
}
