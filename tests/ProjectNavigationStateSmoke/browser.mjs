import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { readFile, mkdir } from 'node:fs/promises';
import { resolve, extname, sep } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Run through scripts/invoke-verify.ps1 with a unique SessionId.');
const repository = fileURLToPath(new URL('../../', import.meta.url));
const playwright = process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs');
const { chromium } = await import(pathToFileURL(playwright));
const live = process.argv.includes('--live');
const output = resolve(repository, 'artifacts/project-navigation-state');
await mkdir(output, { recursive: true });
const key = 'todograph.project-navigation.v1';
let server, browser;
const errors = [], writes = [], unknown = [];
let deletedTask = false, deletedProject = false, unavailable = false;
let project = { id: 'navigation-project', name: 'Проект с очень длинным русским названием для проверки хлебных крошек', fullPath: 'C:\projects\navigation' };
let task = { id: 'navigation-task', projectId: project.id, title: 'Длинное русское название задачи для проверки сохранения состояния и переходов', description: 'Описание задачи', initialDescription: 'Описание задачи', taskNumber: null, images: [], isArchived: false, gitLabMergeRequestUrl: null };
const otherTask = { ...task, id: 'second-task', title: 'Другая задача' };
let base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';

try {
  if (!live) {
    const root = resolve(repository, 'src/TodoGraph.Api/wwwroot');
    server = createServer(async (request, response) => {
      const path = new URL(request.url, 'http://localhost').pathname;
      const json = (value, status = 200) => { response.writeHead(status, { 'content-type': 'application/json' }); response.end(JSON.stringify(value)); };
      try {
        if (path.startsWith('/api/')) {
          if (request.method !== 'GET') { writes.push(request.method + ' ' + path); return json({}, 409); }
          if (path === '/api/projects') return unavailable ? json({ detail: 'Temporarily unavailable' }, 503) : json(deletedProject ? [] : [project]);
          if (path === '/api/processes' || path.endsWith('/application-handles') || path.endsWith('/rule-collections')) return json([]);
          if (path === '/api/inbox/entries') return json({ items: [], sourceErrors: [], nextNotificationsBefore: null });
           const projectRoot = `/api/projects/${project.id}`;
           if (path === projectRoot + '/git/worktrees') return json({ repositoryPath: project.fullPath, observedAt: new Date().toISOString(), worktrees: [] });
          if (path === projectRoot + '/tasks') return json(deletedTask ? [otherTask] : [task, otherTask]);
          if (path === projectRoot + '/tasks/archived') return json([]);
          if (path === projectRoot + '/rule-review') return json({ ruleSet: null, policy: null });
          for (const item of [task, otherTask]) {
            const root = projectRoot + '/tasks/' + item.id;
            if (path === root) return deletedTask && item.id === task.id ? json({}, 404) : json(item);
            if (path === root + '/process-run') return json({}, 404);
            if (path === root + '/analyses' || path === root + '/supplements') return json({ items: [], nextCursor: null });
            if (path === root + '/timeline') return json({ items: [], nextCursor: null, timing: null });
            if (path === root + '/rule-review') return json({ required: false, generations: [] });
            if (path === root + '/application') return json({ taskId: item.id, taskLabel: item.title, worktreePath: null,
              profile: { services: [], startComponents: [], version: 'v1' }, services: [], canStart: false, canStop: false, observedAt: new Date().toISOString() });
          }
          unknown.push(path); return json({ detail: 'Unknown fixture endpoint' }, 404);
        }
        const file = resolve(root, decodeURIComponent(path).replace(/^\/+/, '') || 'index.html');
        assert(file.startsWith(root + sep));
        const data = await readFile(file).catch(() => readFile(resolve(root, 'index.html')));
        response.writeHead(200, { 'content-type': ({ '.js': 'text/javascript', '.css': 'text/css', '.svg': 'image/svg+xml', '.wasm': 'application/wasm' })[extname(file)] ?? 'text/html' });
        response.end(data);
      } catch (error) { json({ detail: String(error) }, 500); }
    });
    await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
    base = `http://127.0.0.1:${server.address().port}`;
  }

  browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  const context = await browser.newContext({ viewport: null });
  const page = await context.newPage();
  page.setDefaultTimeout(15000);
  page.on('pageerror', error => errors.push(error.message));
  await page.route('**/api/**', route => {
    if (['GET', 'HEAD', 'OPTIONS'].includes(route.request().method())) return route.continue();
    writes.push(route.request().method() + ' ' + route.request().url());
    return route.abort();
  });
  if (live) {
    const projects = await (await page.request.get(base + '/api/projects')).json();
    let selected;
    for (const item of projects) {
      const tasks = await (await page.request.get(`${base}/api/projects/${item.id}/tasks`)).json();
      if (tasks.length) { selected = { project: item, task: tasks[0] }; break; }
    }
    assert(selected, 'An existing active task is required for the read-only live check');
    ({ project, task } = selected);
  }
  const projectPath = `/projects/${project.id}`;
  const taskPath = `${projectPath}/tasks/${task.id}`;
  const menu = page.getByRole('navigation', { name: 'Основная навигация', exact: true });
  const crumbs = page.getByRole('navigation', { name: 'Хлебные крошки', exact: true });
  const tab = name => page.getByRole('tab', { name, exact: true });
  const checkUrl = async path => page.waitForURL(base + path);
  const checkCrumbs = async labels => {
    await page.waitForFunction(labels => {
      const nav = document.querySelector('nav[aria-label="Хлебные крошки"]');
      return JSON.stringify([...nav.querySelectorAll('a, strong')].map(el => el.textContent.trim())) === JSON.stringify(labels);
    }, labels);
    assert.equal(await crumbs.locator('[aria-current="page"]').count(), 1);
    assert.equal(await crumbs.locator('a[aria-current]').count(), 0);
    assert.deepEqual(await crumbs.locator('a, strong').allTextContents(), labels);
  };
  const select = async (name, value) => {
    await tab(name).click();
    await page.waitForFunction(value => new URL(location.href).searchParams.get('panel') === value, value);
    await tab(name).and(page.locator('[aria-selected="true"]')).waitFor();
    assert.equal(await tab(name).getAttribute('aria-selected'), 'true');
  };
  const leaveAndReturn = async expected => {
    await menu.getByRole('link', { name: /^Входящие/ }).click();
    await checkUrl('/inbox');
    assert.equal(await menu.getByRole('link', { name: 'Проекты', exact: true }).getAttribute('href'), expected);
    await menu.getByRole('link', { name: 'Проекты', exact: true }).click();
    await checkUrl(expected);
  };
  const layout = async label => {
    const result = await crumbs.evaluate(nav => {
      const all = [...nav.querySelectorAll('a, strong, .crumb-separator')];
      const bounds = all.map(el => el.getBoundingClientRect());
      const badge = document.querySelector('.topbar-right').getBoundingClientRect();
      const intersects = (a, b) => Math.min(a.right, b.right) - Math.max(a.left, b.left) > 1 && Math.min(a.bottom, b.bottom) - Math.max(a.top, b.top) > 1;
      return { overflow: document.documentElement.scrollWidth > innerWidth + 1,
        clipped: all.some(el => el.scrollWidth > el.clientWidth + 2 || el.scrollHeight > el.clientHeight + 2),
        overlap: bounds.some((a, i) => intersects(a, badge) || bounds.slice(i + 1).some(b => intersects(a, b))),
        fonts: [...new Set(all.filter(el => el.matches('a, strong')).map(el => getComputedStyle(el).fontSize))] };
    });
    assert.deepEqual(result, { overflow: false, clipped: false, overlap: false, fonts: ['14px'] }, label);
  };

  await page.goto(base + '/inbox');
  await menu.getByRole('link', { name: 'Проекты', exact: true }).click();
  await checkUrl('/');
  await checkCrumbs(['Проекты']);
  await leaveAndReturn('/');

  await page.goto(base + taskPath);
  await checkCrumbs(['Проекты', project.name, task.title]);
  await select('Артефакты', 'artifacts');
  await leaveAndReturn(taskPath + '?panel=artifacts');
  await tab('Артефакты').waitFor();
  assert.equal(await tab('Артефакты').getAttribute('aria-selected'), 'true');
  await page.reload();
  await checkCrumbs(['Проекты', project.name, task.title]);
  assert.equal(await tab('Артефакты').getAttribute('aria-selected'), 'true');
  // A full reload on another section still remembers the project location.
  await menu.getByRole('link', { name: /^Входящие/ }).click();
  await checkUrl('/inbox'); await page.reload();
  await menu.getByRole('link', { name: 'Проекты', exact: true }).click();
  await checkUrl(taskPath + '?panel=artifacts');
  await checkCrumbs(['Проекты', project.name, task.title]);
  await layout('maximized task breadcrumbs');
  await page.screenshot({ path: resolve(output, live ? 'live-wide.png' : 'fixture-wide.png') });

  // The same menu item inside Projects goes to the root, not the saved task.
  await menu.getByRole('link', { name: 'Проекты', exact: true }).click();
  await checkUrl('/'); await checkCrumbs(['Проекты']);
  await page.goto(base + taskPath);
  await checkCrumbs(['Проекты', project.name, task.title]);
  assert.equal(await tab('Артефакты').getAttribute('aria-selected'), 'true', 'Plain task link restores only its own last panel');
  await crumbs.getByRole('link', { name: project.name, exact: true }).click();
  await checkUrl(projectPath); await checkCrumbs(['Проекты', project.name]);
  await page.goBack(); await checkUrl(taskPath);
  await checkCrumbs(['Проекты', project.name, task.title]);
  await page.goForward(); await checkUrl(projectPath);
  await crumbs.getByRole('link', { name: 'Проекты', exact: true }).click();
  await checkUrl('/');

  // Explicit task panel is authoritative, even if storage remembers another one.
  await page.goto(base + taskPath + '?panel=task');
  await checkCrumbs(['Проекты', project.name, task.title]);
  assert.equal(await tab('Задача').getAttribute('aria-selected'), 'true');
  await select('История', 'timeline');
  await leaveAndReturn(taskPath + '?panel=timeline');
  await tab('История').waitFor();
  assert.equal(await tab('История').getAttribute('aria-selected'), 'true');

  if (!live) {
    await page.goto(base + `${projectPath}/tasks/${otherTask.id}`);
    await checkCrumbs(['Проекты', project.name, otherTask.title]);
    assert.equal(await tab('Сейчас').getAttribute('aria-selected'), 'true', 'Other task must not inherit a panel');
    await select('Приложение', 'application');
    await page.goto(base + taskPath);
    await checkCrumbs(['Проекты', project.name, task.title]);
    assert.equal(await tab('История').getAttribute('aria-selected'), 'true');
    for (const [suffix, label] of [['/tasks?view=archive', 'Архив'], ['/settings', 'Настройки проекта'], ['/rules', 'Правила ревью']]) {
      await page.goto(base + projectPath + suffix);
      await checkCrumbs(['Проекты', project.name, label]);
      await leaveAndReturn(projectPath + suffix);
    }
    await page.goto(base + taskPath + '/rule-review');
    await checkCrumbs(['Проекты', project.name, task.title, 'Ревью по правилам']);
    await crumbs.getByRole('link', { name: task.title, exact: true }).click();
    await checkUrl(taskPath);
    await checkCrumbs(['Проекты', project.name, task.title]);

    const cdp = await context.newCDPSession(page);
    const { windowId } = await cdp.send('Browser.getWindowForTarget');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 500, height: 900 } });
    await page.waitForFunction(() => innerWidth <= 650);
    await layout('narrow long Russian breadcrumbs');
    await page.screenshot({ path: resolve(output, 'fixture-narrow.png') });
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });

    await page.goto(base + '/inbox'); deletedTask = true;
    await menu.getByRole('link', { name: 'Проекты', exact: true }).click();
    await checkUrl(projectPath);
    await menu.getByRole('link', { name: /^Входящие/ }).click(); deletedProject = true;
    await menu.getByRole('link', { name: 'Проекты', exact: true }).click();
    await checkUrl('/'); deletedProject = false; deletedTask = false;

    await page.goto(base + taskPath + '?panel=task'); await checkCrumbs(['Проекты', project.name, task.title]);
    await page.goto(base + '/inbox'); unavailable = true;
    await menu.getByRole('link', { name: 'Проекты', exact: true }).click();
    await checkUrl(taskPath + '?panel=task');
    assert.equal(await page.evaluate(key => localStorage.getItem(key), key), taskPath + '?panel=task');
    unavailable = false;

    for (const bad of ['https://example.com/', '//example.com/', '/inbox', '/projects/p/unknown', '/projects/p/tasks/t/unknown', 'broken']) {
      await page.goto(base + '/inbox');
      await page.evaluate(({ key, bad }) => localStorage.setItem(key, bad), { key, bad });
      await page.reload();
      await menu.getByRole('link', { name: 'Проекты', exact: true }).click();
      await checkUrl('/');
    }
    const denied = await browser.newContext({ viewport: null });
    await denied.addInitScript(() => Object.defineProperty(window, 'localStorage', { get() { throw new DOMException('Storage disabled', 'SecurityError'); } }));
    const deniedPage = await denied.newPage();
    deniedPage.on('pageerror', error => errors.push(error.message));
    await deniedPage.goto(base + taskPath);
    await deniedPage.getByRole('tab', { name: 'Артефакты', exact: true }).click();
    const deniedMenu = deniedPage.getByRole('navigation', { name: 'Основная навигация', exact: true });
    await deniedMenu.getByRole('link', { name: /^Входящие/ }).click();
    await deniedMenu.getByRole('link', { name: 'Проекты', exact: true }).click();
    await deniedPage.waitForURL(base + taskPath + '?panel=artifacts');
    await denied.close();
    assert.deepEqual(unknown, [], 'Fixture covers all API reads');
  }
  assert.deepEqual(writes, [], 'Navigation must not mutate API data');
  assert.deepEqual(errors, [], 'No browser runtime errors');
  console.log(`PASS ${live ? 'deployed read-only' : 'fixture'}: saved project route/panel, root click, breadcrumbs, reload, history and direct links${live ? '' : ', scoped panels, archive/settings/rules, narrow layout, deleted entities, unavailable API, invalid/disabled storage'}.`);
} finally {
  await browser?.close();
  if (server) { server.closeAllConnections(); await new Promise(resolve => server.close(resolve)); }
}
