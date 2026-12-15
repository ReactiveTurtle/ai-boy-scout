import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { readFile } from 'node:fs/promises';
import { resolve, extname, sep } from 'node:path';
import { pathToFileURL } from 'node:url';

// UI contract fixture: no connection to the installed application or its database.
const { chromium } = await import(pathToFileURL(resolve(process.argv[2], 'index.mjs')));
const root = resolve(process.argv[3], 'browser');
const project = { id: 'reference-project', name: 'ServiceManagement', fullPath: 'C:\\projects\\service-management' };
const processProfile = { id: 'reference-process', name: 'Продолжение текущей задачи', openCodeModel: 'test/model', openCodePrompt: 'Instructions', blocks: [], sourceText: '', definitionRevision: 1 };
const task = (id, title, taskNumber, description, isArchived = false) => ({ id, projectId: project.id, title, taskNumber, description, initialDescription: description, isArchived, images: [], gitLabMergeRequestUrl: null });
const tasks = [
  task('first', 'Создание почасовой услуги с гибкими ценами', 'TRAVELLINE-34759', 'Связать визард ExtranetWeb с ExtranetApi для создания услуги'),
  task('second', 'Гибкие цены при редактировании услуги', 'TRAVELLINE-34760', 'Обновить получение цен и отображение формы редактирования'),
  task('archived-a', 'Завершённая задача', 'ARCHIVE-1', 'Сохранённая история', true),
  task('archived-b', 'Задача из архива', null, 'Можно вернуть в работу', true),
];
const makeRun = (id, total, current, title) => ({ id: 'run-' + id, projectTaskId: id, processId: processProfile.id, processName: processProfile.name, status: 'Blocked', currentStageId: 'stage-' + current, stageExecutions: [], artifacts: [], taskLog: [], currentStageWorkflow: null, description: '', stages: Array.from({ length: total }, (_, i) => ({ stageId: 'stage-' + (i + 1), title: i + 1 === current ? title : 'Этап ' + (i + 1), position: String(i + 1) })) });
const runs = new Map([
  ['first', makeRun('first', 26, 4, 'Критика обсуждения: понимание и границы')],
  ['second', { ...makeRun('second', 31, 5, 'Fetch и влияние изменений базовой цепочки'), processName: 'Каскад MR и послойная разработка' }],
]);
const mutations = [];
let failCreate = false;
let browser;
const server = createServer(async (request, response) => {
  const path = new URL(request.url, 'http://localhost').pathname;
  const json = (value, status = 200) => { response.writeHead(status, { 'content-type': 'application/json' }); response.end(JSON.stringify(value)); };
  try {
    if (path.startsWith('/api/')) {
      const body = []; for await (const chunk of request) body.push(chunk);
      const raw = Buffer.concat(body).toString('utf8');
      if (request.method !== 'GET') mutations.push({ path, body: raw });
      if (path === '/api/inbox') return json([]);
      if (path === '/api/projects') return json([project]);
      if (path === '/api/processes') return json([processProfile]);
      if (path === '/api/opencode/models') return json([]);
      if (path === `/api/projects/${project.id}/application-profile`) return json({ services: [], version: 'fixture' });
      if (path === `/api/projects/${project.id}/application-profile/preparation`) return json(null);
      const base = `/api/projects/${project.id}/tasks`;
      if (path === base && request.method === 'POST') {
        if (failCreate) { failCreate = false; return json({ detail: 'Не удалось создать задачу. Попробуйте ещё раз.' }, 503); }
        const description = raw.match(/name="description"\r\n\r\n([\s\S]*?)\r\n--/)?.[1];
        assert(description, 'Multipart description missing');
        const created = task('created', null, null, description);
        if (raw.includes('filename="fixture.png"')) created.images = [{ id: 'image', fileName: 'fixture.png' }];
        tasks.unshift(created); return json(created);
      }
      if (path === base || path === base + '/archived') return json(tasks.filter(item => item.isArchived === path.endsWith('/archived')));
      const match = path.match(new RegExp(`^${base}/([^/]+)(?:/(.*))?$`));
      if (match) {
        const [, id, action] = match;
        const found = tasks.find(item => item.id === id);
        if (action === 'archive' || action === 'restore') { found.isArchived = action === 'archive'; return json(found); }
        if (action === 'process-run' && request.method === 'POST') { assert.equal(JSON.parse(raw).processId, processProfile.id); const run = makeRun(id, 1, 1, 'Первый этап'); runs.set(id, run); return json(run); }
        if (action === 'process-run') return runs.has(id) ? json(runs.get(id)) : json({ detail: 'Not found' }, 404);
        if (action === 'process-run/history' || action === 'artifact-comments') return json([]);
        if (action === 'timeline') return json({ entries: [], nextCursor: null, timing: null });
        if (action?.startsWith('images/')) { response.writeHead(200, { 'content-type': 'image/png' }); return response.end(Buffer.from(png, 'base64')); }
        if (!action) return json(found);
      }
      return json({ detail: 'Fixture endpoint not supplied' }, 404);
    }
    const relative = decodeURIComponent(path).replace(/^\/+/, '');
    const file = resolve(root, relative || 'index.html');
    assert(file.startsWith(root + sep) || file === resolve(root, 'index.html'));
    const mime = { '.js': 'text/javascript', '.css': 'text/css', '.wasm': 'application/wasm', '.svg': 'image/svg+xml', '.ico': 'image/x-icon' };
    const data = await readFile(file).catch(() => readFile(resolve(root, 'index.html')));
    response.writeHead(200, { 'content-type': mime[extname(file)] ?? 'text/html' }); response.end(data);
  } catch (error) { console.error(error); response.writeHead(500); response.end(String(error)); }
});
const png = 'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAusB9Wl6RkAAAAAASUVORK5CYII=';
await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
const base = `http://127.0.0.1:${server.address().port}`;
try {
  browser = await chromium.launch({ channel: 'msedge', headless: true });
  const context = await browser.newContext({ viewport: { width: 1672, height: 941 }, permissions: ['clipboard-read', 'clipboard-write'] });
  const page = await context.newPage();
  const errors = []; page.on('pageerror', error => errors.push(error.message));
  const openProject = async () => { await page.goto(base + '/projects/' + project.id); await page.locator('.task-card').first().waitFor(); };
  const card = id => page.locator('.task-card').filter({ has: page.locator(`.task-menu button[aria-controls="task-menu-${id}"]`) });
  const assertLayout = async label => {
    const result = await page.evaluate(() => {
      const host = document.querySelector('.page-host');
      const topbar = document.querySelector('.topbar').getBoundingClientRect();
      const breadcrumb = document.querySelector('.breadcrumbs').getBoundingClientRect();
      const overlapping = [...document.querySelectorAll('.task-card-heading')].some(heading => {
        const main = heading.querySelector('.task-main').getBoundingClientRect();
        const actions = heading.querySelector('.task-card-actions').getBoundingClientRect();
        return Math.min(main.right, actions.right) - Math.max(main.left, actions.left) > 1 && Math.min(main.bottom, actions.bottom) - Math.max(main.top, actions.top) > 1;
      });
      const clippedText = [...document.querySelectorAll('h1, .task-main strong, .stage-title, .task-number, .status-pill, .button')]
        .filter(el => el.getClientRects().length && (el.scrollWidth > el.clientWidth + 2 || el.scrollHeight > el.clientHeight + 2)).map(el => el.textContent);
      return { overflow: host.scrollWidth > host.clientWidth + 1 || document.documentElement.scrollWidth > innerWidth, overlapping: overlapping || breadcrumb.bottom > topbar.bottom, clippedText };
    });
    if (result.overflow) console.log(label, await page.evaluate(() => {
      const host = document.querySelector('.page-host').getBoundingClientRect();
      return [...document.querySelectorAll('app-project-page *')].filter(el => el.getClientRects().length && el.getBoundingClientRect().right > host.right - 5).map(el => ({ tag: el.tagName, class: el.className, width: el.getBoundingClientRect().width, text: el.textContent.slice(0, 80) }));
    }));
    assert.deepEqual(result, { overflow: false, overlapping: false, clippedText: [] }, label);
  };
  await openProject();
  assert.equal(await page.locator('.breadcrumbs strong').innerText(), project.name);
  assert.equal(await page.locator('.main-nav a.active > span').first().innerText(), 'Проекты');
  assert.equal(await page.locator('.task-card').count(), 2);
  assert.equal(await card('first').getByRole('progressbar').getAttribute('aria-valuetext'), 'Этап 4 из 26');
  await assertLayout('reference desktop');
  await page.screenshot({ path: 'artifacts/itr171-project-desktop.png', fullPage: true });
  assert((await page.locator('.new-task-card').boundingBox()).height >= 160, 'Expanded composer was not restored');
  assert.equal(await page.getByRole('navigation', { name: 'Разделы проекта' }).count(), 1, 'Project navigation is duplicated');
  await page.locator('.new-task-card').getByRole('heading', { name: 'Новая задача', exact: true }).waitFor();
  const firstCardBounds = await card('first').boundingBox();
  const secondCardBounds = await card('second').boundingBox();
  assert(secondCardBounds.y - firstCardBounds.y - firstCardBounds.height >= 12, 'Separate task cards were not restored');
  const numberBounds = await card('first').locator('.task-number').boundingBox();
  const titleBounds = await card('first').locator('.task-main strong').boundingBox();
  assert(numberBounds.y + numberBounds.height <= titleBounds.y + 1, 'Task number is not above its title');
  await page.setViewportSize({ width: 390, height: 844 }); await assertLayout('reference mobile');
  await page.screenshot({ path: 'artifacts/itr171-project-mobile.png' });
  await page.locator('.task-list').scrollIntoViewIfNeeded();
  await page.screenshot({ path: 'artifacts/itr171-project-mobile-cards.png' });
  await page.setViewportSize({ width: 1672, height: 941 });
   await page.getByRole('navigation', { name: 'Разделы проекта' }).getByRole('link', { name: 'Настройки проекта', exact: true }).click();
   await page.waitForURL('**/projects/' + project.id + '/settings');
   assert.match(await page.getByRole('region', { name: 'Локальный проект', exact: true }).innerText(), /C:\\projects\\service-management/);
   await page.getByRole('navigation', { name: 'Разделы проекта' }).getByRole('link', { name: 'Задачи', exact: true }).click();
   await page.locator('.task-card').first().waitFor();
  await page.getByRole('button', { name: 'Скопировать путь к проекту' }).click();
  assert.equal(await page.evaluate(() => navigator.clipboard.readText()), project.fullPath);

  // A real pointer click at each content surface must hit the stretched task link.
  for (const selector of ['.task-main strong', '.task-description', '.status-pill', '.stage-title', '.process-name', '.open-task']) {
    const surface = card('second').locator(selector);
    await surface.scrollIntoViewIfNeeded();
    const bounds = await surface.boundingBox();
    await page.mouse.click(bounds.x + bounds.width / 2, bounds.y + bounds.height / 2);
    await page.waitForURL('**/tasks/second');
    await openProject();
  }
  const rowBounds = await card('first').boundingBox();
  await page.mouse.click(rowBounds.x + 5, rowBounds.y + 5);
  await page.waitForURL('**/tasks/first'); await openProject();
  await card('second').getByRole('link', { name: /^Открыть задачу:/ }).focus();
  await page.keyboard.press('Enter'); await page.waitForURL('**/tasks/second'); await openProject();
  const newTaskTab = context.waitForEvent('page');
  await card('second').getByRole('link', { name: /^Открыть задачу:/ }).click({ modifiers: ['Control'] });
  const tab = await newTaskTab; await tab.waitForURL('**/tasks/second'); await tab.close();
  assert.equal(new URL(page.url()).pathname, '/projects/' + project.id);

  const search = page.getByRole('searchbox', { name: 'Поиск задач' });
  await search.fill('travelline-34760'); assert.equal(await page.locator('.task-card').count(), 1);
  await search.fill('КРИТИКА'); assert.equal(await page.locator('.task-card').count(), 1);
  await search.fill('ничего не найдено'); await page.getByRole('heading', { name: 'Задачи не найдены' }).waitFor();
  await page.getByRole('button', { name: 'Сбросить фильтры' }).click();
  await page.getByRole('button', { name: 'Фильтр по статусу' }).click();
  await page.getByLabel('Статус задачи', { exact: true }).selectOption('Running');
  await page.getByRole('heading', { name: 'Задачи не найдены' }).waitFor();
  await page.getByLabel('Статус задачи', { exact: true }).selectOption('Blocked');
  assert.equal(await page.locator('.task-card').count(), 2);
  await page.getByRole('button', { name: 'Сбросить фильтры' }).click();
  await page.getByRole('button', { name: 'Фильтр по статусу' }).click();

  await card('first').getByRole('button', { name: /^Действия с задачей/ }).click();
  await page.locator('.task-menu-panel').waitFor();
  assert.equal(new URL(page.url()).pathname, '/projects/' + project.id, 'Menu opened the task');
  await page.keyboard.press('Escape'); await page.locator('.task-menu-panel').waitFor({ state: 'hidden' });
  await card('first').getByRole('button', { name: /^Действия с задачей/ }).click();
  await page.locator('h1').click(); await page.locator('.task-menu-panel').waitFor({ state: 'hidden' });
   await card('first').getByRole('button', { name: /^Действия с задачей/ }).click();
   page.once('dialog', dialog => dialog.accept());
   await page.getByRole('button', { name: 'Архивировать задачу', exact: true }).click();
  await page.waitForFunction(() => document.querySelectorAll('.task-card').length === 1);
  assert.equal((await page.locator('.task-tabs button').first().innerText()).replace(/\s/g, ''), 'Задачи1');
  await page.getByRole('button', { name: /^Архив\s*3/ }).click(); await page.waitForFunction(() => document.querySelectorAll('.task-card').length === 3);
  assert.equal(await page.locator('.new-task-card').count(), 0);
  await card('first').getByRole('button', { name: /^Действия с задачей/ }).click();
  await page.getByRole('button', { name: 'Вернуть из архива', exact: true }).click();
  await page.waitForFunction(() => document.querySelectorAll('.task-card').length === 2);
  await page.getByRole('button', { name: /^Задачи\s*2/ }).click(); await page.locator('.new-task-card').waitFor();

  const composer = page.locator('.new-task-card app-agent-context-form');
  const description = composer.getByRole('textbox', { name: 'Описание новой задачи' });
  const previews = composer.locator('app-reply-image-attachments figure');
  const create = composer.getByRole('button', { name: 'Создать задачу', exact: true });
  await description.waitFor();
  assert(await create.isDisabled());
  const draftText = 'Новая задача с изображением\nВторая строка описания';
  await description.fill(draftText);
  const fileChooser = page.waitForEvent('filechooser');
  await composer.getByRole('button', { name: 'Прикрепить изображения', exact: true }).click();
  await (await fileChooser).setFiles({ name: 'fixture.png', mimeType: 'image/png', buffer: Buffer.from(png, 'base64') });
  await composer.getByRole('button', { name: 'Удалить изображение fixture.png' }).click();
  await previews.waitFor({ state: 'detached' });
  await description.evaluate((el, base64) => {
    const transfer = new DataTransfer();
    transfer.items.add(new File([Uint8Array.from(atob(base64), ch => ch.charCodeAt(0))], 'fixture.png', { type: 'image/png' }));
    el.dispatchEvent(new ClipboardEvent('paste', { clipboardData: transfer, bubbles: true, cancelable: true }));
  }, png);
  await previews.locator('img').evaluate(img => img.decode());
  failCreate = true;
  await create.click();
  await page.getByRole('alert').filter({ hasText: 'Не удалось создать задачу' }).waitFor();
  assert.equal(await description.inputValue(), draftText);
  assert.equal(await previews.count(), 1);
  await create.click(); await card('created').waitFor();
  assert.equal(await description.inputValue(), '');
  assert.equal(await previews.count(), 0);
  assert.equal(tasks[0].images.length, 1);
  assert.match(mutations.findLast(item => item.path.endsWith('/tasks')).body, /filename="fixture.png"/);
  assert.equal(tasks[0].description.replace(/\r\n/g, '\n'), draftText, 'Textarea lost multiline content');
  const thumbnail = await card('created').getByRole('img', { name: 'fixture.png' }).boundingBox();
  await page.mouse.click(thumbnail.x + thumbnail.width / 2, thumbnail.y + thumbnail.height / 2);
  await page.waitForURL('**/tasks/created'); await openProject();
  tasks.find(item => item.id === 'created').gitLabMergeRequestUrl = 'https://gitlab.example/merge_requests/7';
  await context.route('https://gitlab.example/**', route => route.fulfill({ contentType: 'text/html', body: '<p>Merge request fixture</p>' }));
  await openProject();
  const mergeRequestTab = context.waitForEvent('page');
  await card('created').getByRole('link', { name: /GitLab/ }).click();
  const mergeTab = await mergeRequestTab; await mergeTab.waitForURL('https://gitlab.example/merge_requests/7'); await mergeTab.close();
  assert.equal(new URL(page.url()).pathname, '/projects/' + project.id, 'GitLab link opened the task');
  assert.equal(await card('created').getByRole('button', { name: 'Запустить', exact: true }).isDisabled(), true);
  await card('created').getByLabel('Запустить процесс').click(); await page.keyboard.press('Escape');
  await card('created').getByLabel('Запустить процесс').selectOption(processProfile.id);
  assert.equal(new URL(page.url()).pathname, '/projects/' + project.id, 'Process select opened the task');
  await card('created').getByRole('button', { name: 'Запустить', exact: true }).click();
  await page.waitForURL('**/tasks/created');
  assert(mutations.some(item => item.path.endsWith('/created/process-run')));
  await openProject();
  await card('second').getByRole('link', { name: /^Открыть задачу:/ }).click(); await page.waitForURL('**/tasks/second');
  await openProject();
   await page.getByRole('link', { name: 'Профили процессов', exact: true }).click(); await page.waitForURL('**/processes');

  // All statuses, completed run without a current stage, and long unbroken Russian labels.
  const statuses = ['Running', 'WaitingForUser', 'WaitingForGitLabReview', 'Completed', 'Blocked', 'Stopping', 'Stopped', 'Superseded'];
  for (const [index, status] of statuses.entries()) {
    const id = 'status-' + status;
    tasks.push(task(id, 'Очень длинное русское название задачи и ещё одна часть для проверки переноса ' + 'Длинноесловобезпробелов'.repeat(3), 'TASK-' + index, 'Описание задачи для проверки адаптивной компоновки.'));
    runs.set(id, { ...makeRun(id, 2, 1, 'Очень длинное название текущего этапа: проверка границ и влияния изменений ' + 'Длинноесловобезпробелов'.repeat(2)), status, ...(status === 'Completed' ? { currentStageId: null } : {}) });
  }
  project.name = 'ОченьДлинноеНазваниеПроектаБезПробеловДляПроверки';
  project.fullPath += '\\очень-длинная-папка-для-проверки-русских-названий\\'.repeat(3);
  await openProject();
  for (const width of [1672, 1440, 850, 680, 390, 320]) {
    await page.setViewportSize({ width, height: 941 });
    await assertLayout('long labels at ' + width);
  }
  await page.setViewportSize({ width: 390, height: 844 });
  await page.screenshot({ path: 'artifacts/itr171-project-mobile-long-labels.png' });
  const sizes = await page.evaluate(() => Object.fromEntries(['textarea', '.task-search input', '.task-description', '.new-task-card .button', '.task-main strong', 'h1'].map(selector => [selector, getComputedStyle(document.querySelector(selector)).fontSize])));
  assert.deepEqual(sizes, { textarea: '16px', '.task-search input': '16px', '.task-description': '16px', '.new-task-card .button': '14px', '.task-main strong': '20px', h1: '32px' });
  // Honor a larger browser default without shrinking typography at mobile widths.
  await page.addStyleTag({ content: 'html { font-size: 125%; }' }); await assertLayout('390px with larger user font');
  assert.equal(await page.locator('textarea').evaluate(el => getComputedStyle(el).fontSize), '20px');
  await page.locator('.task-tabs button').first().click();
   await page.goto(base + '/projects/' + project.id + '/settings#application-launch');
  await page.locator('#application-launch').waitFor();
   assert.equal(await page.getByRole('navigation', { name: 'Разделы проекта' }).getByRole('link', { name: 'Настройки проекта', exact: true }).getAttribute('aria-current'), 'page');
  assert.deepEqual(errors, []);
  console.log('PASS: unified navigation, expanded composer and separate readable cards; full-card pointer, keyboard and modified-click navigation; nested menus/select/start/GitLab actions; tabs/counts, search/status, details/copy, archive/restore, multipart images and multiline retry; all statuses and long labels at 1672/1440/850/680/390/320px, semantic sizes and larger user font.');
} finally {
  await browser?.close();
  server.closeAllConnections();
  await new Promise(resolve => server.close(resolve));
}
