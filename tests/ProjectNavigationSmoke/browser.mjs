import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { readFile, mkdir } from 'node:fs/promises';
import { resolve, extname, sep } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';

// Real built UI, isolated HTTP fixture: does not change the installed app or database.
const repository = fileURLToPath(new URL('../../', import.meta.url));
const root = resolve(repository, 'src/TodoGraph.Api/wwwroot');
const output = resolve(repository, 'artifacts/project-navigation');
const playwright = process.argv[2] ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/node_modules/playwright/index.mjs');
const { chromium } = await import(pathToFileURL(playwright));
const project = { id: 'navigation-project', name: 'Проект с длинным русским названием для проверки навигации', fullPath: 'C:\\projects\\проект-с-длинным-названием' };
const task = (id, isArchived) => ({ id, projectId: project.id, title: isArchived ? 'Архивная задача' : 'Активная задача', description: 'Описание задачи', initialDescription: 'Описание задачи', taskNumber: null, isArchived, images: [], gitLabMergeRequestUrl: null });
const requests = [];
const server = createServer(async (request, response) => {
  const pathname = new URL(request.url, 'http://localhost').pathname;
  const json = (data, status = 200) => { response.writeHead(status, { 'content-type': 'application/json' }); response.end(JSON.stringify(data)); };
  try {
    if (pathname.startsWith('/api/')) {
      requests.push(pathname);
      if (pathname === '/api/projects') return json([project]);
      if (pathname === '/api/processes' || pathname === '/api/inbox') return json([]);
      if (pathname === `/api/projects/${project.id}/tasks`) return json([task('active', false)]);
      if (pathname === `/api/projects/${project.id}/tasks/archived`) return json([task('archived', true)]);
      return json({ detail: 'Not found' }, 404);
    }
    const file = resolve(root, decodeURIComponent(pathname).replace(/^\/+/, '') || 'index.html');
    assert(file.startsWith(root + sep));
    const data = await readFile(file).catch(() => readFile(resolve(root, 'index.html')));
    const mime = { '.js': 'text/javascript', '.css': 'text/css', '.svg': 'image/svg+xml', '.wasm': 'application/wasm' };
    response.writeHead(200, { 'content-type': mime[extname(file)] ?? 'text/html' }); response.end(data);
  } catch (error) { response.writeHead(500); response.end(String(error)); }
});
await mkdir(output, { recursive: true });
await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
const base = `http://127.0.0.1:${server.address().port}/projects/${project.id}`;
let browser;
try {
  browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  const context = await browser.newContext({ viewport: null });
  const page = await context.newPage();
  const errors = [];
  page.on('pageerror', error => errors.push(error.message));
  const navigation = page.getByRole('navigation', { name: 'Разделы проекта', exact: true });
  const checkNavigation = async active => {
    await navigation.waitFor();
    assert.equal(await navigation.count(), 1);
    assert.equal(await page.locator('app-project-navigation').count(), 1);
    assert.deepEqual(await navigation.getByRole('link').allTextContents(), ['Worktree', 'Задачи', 'Архив', 'Настройки проекта', 'Правила ревью']);
    assert.deepEqual(await navigation.locator('[aria-current="page"]').allTextContents(), [active]);
    return navigation.getByRole('link').evaluateAll(links => links.map(link => ({ text: link.textContent, href: link.getAttribute('href'), font: getComputedStyle(link).fontSize })));
  };
  const checkLayout = async label => {
    const result = await navigation.evaluate(nav => {
      const links = [...nav.querySelectorAll('a')];
      const bounds = links.map(link => link.getBoundingClientRect());
      return {
        overflow: document.documentElement.scrollWidth > innerWidth + 1,
        clipped: links.some(link => link.scrollWidth > link.clientWidth + 1 || link.scrollHeight > link.clientHeight + 1),
        overlap: bounds.some((a, i) => bounds.slice(i + 1).some(b => Math.min(a.right, b.right) - Math.max(a.left, b.left) > 1 && Math.min(a.bottom, b.bottom) - Math.max(a.top, b.top) > 1)),
      };
    });
    assert.deepEqual(result, { overflow: false, clipped: false, overlap: false }, label);
  };
  await page.goto(base + '/tasks');
  await page.getByRole('heading', { name: 'Активные задачи' }).waitFor();
  const links = await checkNavigation('Задачи');
  assert(links.every(link => link.font === '14px'));
  await checkLayout('maximized project');
  await page.screenshot({ path: resolve(output, 'tasks-wide.png') });
  await navigation.getByRole('link', { name: 'Настройки проекта', exact: true }).click();
  await page.getByRole('region', { name: 'Локальный проект', exact: true }).waitFor();
  assert.deepEqual(await checkNavigation('Настройки проекта'), links);
  assert.equal(await page.locator('app-project-application, #application-launch').count(), 0);
  assert.equal(requests.filter(path => path.includes('application-profile')).length, 0);
  await checkLayout('maximized settings');
  await page.screenshot({ path: resolve(output, 'settings-wide.png') });
  // The same Archive link must work directly from settings and survive reload/history.
  await navigation.getByRole('link', { name: 'Архив', exact: true }).click();
  await page.getByRole('heading', { name: 'Архив задач' }).waitFor();
  assert.equal(new URL(page.url()).search, '?view=archive');
  assert.deepEqual(await checkNavigation('Архив'), links);
  assert.equal(await page.locator('.new-task-card').count(), 0);
  assert.match(await page.locator('.task-main').innerText(), /Архивная задача/);
  await page.reload();
  await page.getByRole('heading', { name: 'Архив задач' }).waitFor();
  await checkNavigation('Архив');
  await navigation.getByRole('link', { name: 'Задачи', exact: true }).click();
  await page.locator('.new-task-card').waitFor();
  await checkNavigation('Задачи');
  await page.goBack();
  await page.getByRole('heading', { name: 'Архив задач' }).waitFor();
  await checkNavigation('Архив');
  await page.goForward();
  await page.locator('.new-task-card').waitFor();
  await checkNavigation('Задачи');
  // Explicit narrow-layout scenario; default launch above uses the actual maximized window.
  await page.setViewportSize({ width: 390, height: 844 });
  await checkLayout('390px project');
  await page.screenshot({ path: resolve(output, 'tasks-narrow.png') });
  await navigation.getByRole('link', { name: 'Настройки проекта', exact: true }).click();
  await page.getByRole('region', { name: 'Локальный проект', exact: true }).waitFor();
  assert.deepEqual(await checkNavigation('Настройки проекта'), links);
  await checkLayout('390px settings');
  await page.setViewportSize({ width: 320, height: 844 });
  await checkLayout('320px settings');
  await page.addStyleTag({ content: 'html { font-size: 125%; }' });
  await checkLayout('320px settings, enlarged browser font');
  assert.equal(await navigation.getByRole('link').first().evaluate(link => getComputedStyle(link).fontSize), '17.5px');
  await page.screenshot({ path: resolve(output, 'settings-narrow-large-font.png') });
  assert.equal(requests.filter(path => path.includes('application-profile')).length, 0);
  assert.deepEqual(errors, []);
  console.log('PASS: shared project tabs and identical links/styles; settings → archive; reload/back/forward; one active tab; launch settings removed without profile requests; maximized and narrow Chrome, semantic fonts and no clipping/overlap.');
} finally {
  await browser?.close();
  server.closeAllConnections();
  await new Promise(resolve => server.close(resolve));
}
