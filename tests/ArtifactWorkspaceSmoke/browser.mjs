import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { readFile, mkdir } from 'node:fs/promises';
import { resolve, extname, sep } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Run through scripts/invoke-verify.ps1 with -SessionId.');
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const evidence = resolve('artifacts/artifact-workspace');
await mkdir(evidence, { recursive: true });
const live = process.argv.includes('--live');
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null, permissions: ['clipboard-read', 'clipboard-write'] });
const page = await context.newPage();
page.setDefaultTimeout(15000);
const errors = [], writes = [], unknown = [];
page.on('pageerror', error => errors.push(error.message));
const workspace = page.locator('app-artifact-workspace');
const nav = workspace.getByRole('navigation', { name: 'Выбор артефакта' });
const review = workspace.locator('app-artifact-review');
const chooseDocument = async label => {
  const button = nav.getByRole('button', { name: new RegExp('^' + label) });
  await button.click();
  await page.waitForFunction(el => el.getAttribute('aria-current') === 'true', await button.elementHandle());
  await review.waitFor();
};
const chooseImage = async () => {
  const button = nav.locator('.image-entry').first();
  await button.click();
  await page.waitForFunction(el => el.getAttribute('aria-current') === 'true', await button.elementHandle());
  await workspace.locator('.image-preview').waitFor();
};
const screenshot = name => page.screenshot({ path: resolve(evidence, name + '.png'), fullPage: true });
const checkLayout = async () => {
  assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1), true, 'Page overflows');
  // Line-number buttons intentionally overlay the graphical "+" over their number.
  assert.deepEqual(await workspace.locator('button:not(.line-number), h2, h3, h4, .artifact-entry span').evaluateAll(elements => elements
    .filter(el => el.getClientRects().length && (el.scrollWidth > el.clientWidth + 2 || el.scrollHeight > el.clientHeight + 2)).map(el => el.textContent)), [], 'Visible controls or titles clipped');
};
const narrow = async () => {
  const cdp = await context.newCDPSession(page);
  const { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 500, height: 900 } });
  await page.waitForFunction(() => innerWidth <= 650);
};
let server;
try {
  if (live) {
    const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
    const health = await page.request.get(base + '/api/health');
    assert(health.ok(), 'Installed API is not HTTP-ready');
    const projects = await (await page.request.get(base + '/api/projects')).json();
    let selected;
    let foundImages = false;
    for (const project of projects) {
      const tasks = await (await page.request.get(`${base}/api/projects/${project.id}/tasks`)).json();
      for (const task of tasks) {
        const response = await page.request.get(`${base}/api/projects/${project.id}/tasks/${task.id}/process-run`);
        const run = response.ok() ? await response.json() : null;
        if (run?.artifacts?.some(item => item.kind === 'Markdown')) {
          selected ??= { project, task };
          if (task.images?.length || run.artifacts.some(item => item.kind === 'Image')) { selected = { project, task }; foundImages = true; break; }
        }
      }
      if (foundImages) break;
    }
    assert(selected, 'No real task with documents for a read-only operational check');
    await page.route('**/api/**', route => {
      if (['GET', 'HEAD', 'OPTIONS'].includes(route.request().method())) return route.continue();
      writes.push(route.request().method() + ' ' + route.request().url()); return route.abort();
    });
    await page.goto(`${base}/projects/${selected.project.id}/tasks/${selected.task.id}?panel=artifacts`);
    await nav.locator('.artifact-entry').first().waitFor();
    await nav.locator('.artifact-entry:not(.image-entry)').first().click();
    await review.locator('.current-document').waitFor();
    await checkLayout(); await screenshot('live-wide');
    await review.getByRole('button', { name: 'Комментарий к документу', exact: true }).click();
    const draft = review.getByRole('textbox', { name: 'Замечание', exact: true });
    await draft.fill('Локальный несохранённый черновик проверки навигации');
    const imageCount = await nav.locator('.image-entry').count();
    if (imageCount) {
      await chooseImage(); await workspace.locator('.image-preview').waitFor();
      await workspace.locator('.image-preview .image-open').click();
      await page.getByRole('dialog').getByRole('img').evaluate(img => img.decode());
      await page.keyboard.press('Escape');
    }
    await nav.locator('.artifact-entry:not(.image-entry)').first().click();
    assert.equal(await draft.inputValue(), 'Локальный несохранённый черновик проверки навигации');
    await review.getByRole('button', { name: 'Отмена', exact: true }).click();
    await narrow(); await checkLayout(); await screenshot('live-narrow-detail');
    await workspace.getByRole('button', { name: 'К списку артефактов', exact: true }).click();
    await nav.waitFor(); await checkLayout(); await screenshot('live-narrow-list');
    await nav.locator('.artifact-entry:not(.image-entry)').first().click();
    await review.locator('.current-document').waitFor();
    assert.deepEqual(writes, []);
    console.log(`PASS deployed read-only: document navigation, local draft preservation, narrow list/detail, ${imageCount ? 'real image preview/original' : 'no images in selected task'}. Task: ${selected.task.id}`);
  } else {
    const root = resolve('src/TodoGraph.Api/wwwroot');
    const now = new Date().toISOString();
    const project = { id: 'workspace-project', name: 'Проверка артефактов', fullPath: 'C:\\fixture' };
    const task = { id: 'workspace-task', projectId: project.id, title: 'Рабочее пространство артефактов', description: 'Исходные вводные', initialDescription: '', images: [{ id: 'input-image', fileName: 'Очень длинное русское название эталона для проверки переноса изображения.png', role: 'Reference', contentType: 'image/png' }], isArchived: false };
    const basePath = `/api/projects/${project.id}/tasks/${task.id}`;
    const process = { id: 'process', name: 'Проверочный процесс', openCodeModel: 'fixture/model', blocks: [], definitionRevision: 1 };
    const document = (id, type, name, content) => ({ id, kind: 'Markdown', name, documentType: type, role: 'Material', content, status: 'Processed', createdAt: now, sourceArtifactId: null });
    let documents = [document('requirements', 'Requirements', 'Требования с длинным русским названием документа', '# Требования\n\nСогласованный сценарий.'),
      document('engineering', 'EngineeringDecisions', 'Инженерные решения', '# Решения\n\nКонкретное решение.'),
      document('supporting', 'Supporting', 'Дополнительное исследование причин и доказательств', '# Исследование\n\nДоказательства.')];
    const image = { id: 'result-image', kind: 'Image', name: 'Результат.png', role: 'Result', createdAt: now, content: '', status: 'Processed', image: { contentType: 'image/png' } };
    const comments = [];
    let mode = 'full';
    const run = () => ({ id: 'workspace-run', processId: process.id, projectTaskId: task.id, processName: process.name, definitionRevision: 1, status: 'WaitingForUser',
      stages: [], stageExecutions: [], artifacts: mode === 'empty' ? [] : [...documents, image], taskLog: [], currentUserPrompt: 'Проверьте документы', currentWaitRequestId: 'wait', currentStageId: null });
    const png = Buffer.from(await readFile('tests/Fixtures/reply-image.png.base64', 'utf8'), 'base64');
    server = createServer(async (request, response) => {
      const path = new URL(request.url, 'http://fixture').pathname;
      const json = (value, status = 200) => { response.writeHead(status, { 'content-type': 'application/json' }); response.end(JSON.stringify(value)); };
      try {
        if (path.startsWith('/api/')) {
          if (request.method !== 'GET') {
            const body = []; for await (const part of request) body.push(part);
            const raw = Buffer.concat(body).toString('utf8'); writes.push({ path, raw });
            if (path.endsWith('/comments')) {
              const payload = JSON.parse(raw);
              const artifactId = path.split('/artifacts/')[1].split('/')[0];
              const comment = { id: 'saved-comment', artifactId, text: payload.text, anchor: payload.anchor, createdAt: now, images: [] };
              comments.push(comment); return json(comment);
            }
            if (path.endsWith('/role')) {
              const payload = JSON.parse(raw);
              if (path.includes('/images/input-image')) { task.images[0].role = payload.role; return json(task); }
              const artifact = run().artifacts.find(item => path.includes('/' + item.id + '/'));
              assert(artifact, 'Unknown role target'); artifact.role = payload.role; return json(run());
            }
            return json({ detail: 'Unexpected write' }, 409);
          }
          if (path === '/api/projects') return json([project]);
          if (path === '/api/processes') return json([process]);
          if (path === '/api/inbox/entries') return json({ items: [], sourceErrors: [], nextNotificationsBefore: null });
          if (path === basePath) return json({ ...task, images: mode === 'empty' ? [] : task.images });
          if (path === basePath + '/process-run') return mode === 'unstarted' ? json({ detail: 'Not started' }, 404) : json(run());
          if (path.endsWith('/artifact-comments')) return json(comments);
          if (path.endsWith('/history')) return json([]);
          if (path.endsWith('/analyses') || path.endsWith('/supplements')) return json({ items: [], nextCursor: null });
          if (path.endsWith('/timeline')) return json({ items: [], nextCursor: null, timing: null });
          if (path.endsWith('/application')) { response.writeHead(204); return response.end(); }
          if (path.endsWith('/images/input-image') || path.endsWith('/artifacts/result-image/image')) { response.writeHead(200, { 'content-type': 'image/png' }); return response.end(png); }
          unknown.push(path); return json({ detail: 'Unknown endpoint' }, 404);
        }
        const file = resolve(root, decodeURIComponent(path).replace(/^\/+/, '') || 'index.html');
        assert(file.startsWith(root + sep));
        const data = await readFile(file).catch(() => readFile(resolve(root, 'index.html')));
        response.writeHead(200, { 'content-type': ({ '.js': 'text/javascript', '.css': 'text/css', '.svg': 'image/svg+xml', '.wasm': 'application/wasm' })[extname(file)] ?? 'text/html' }); response.end(data);
      } catch (error) { console.error(error); json({ detail: String(error) }, 500); }
    });
    await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
    const base = `http://127.0.0.1:${server.address().port}`;
    const open = async () => { await page.goto(`${base}/projects/${project.id}/tasks/${task.id}?panel=artifacts`); };
    await open(); await nav.locator('.artifact-entry').first().waitFor();
    assert.equal(await nav.locator('.artifact-entry').count(), 5);
    assert.equal(await nav.getByRole('heading', { name: 'Другие документы', exact: true }).count(), 1);
    const navBox = await nav.boundingBox(), contentBox = await review.boundingBox();
    assert(navBox.x + navBox.width <= contentBox.x + 1, 'Browser is not to the left of content');
    await chooseDocument('Требования');
    await review.getByRole('button', { name: 'Копировать документ', exact: true }).click();
    assert.equal((await page.evaluate(() => navigator.clipboard.readText())).replace(/\r\n/g, '\n'), documents[0].content);
    await review.getByRole('button', { name: 'Комментировать строку 3', exact: true }).click();
    const draft = review.getByRole('textbox', { name: 'Замечание', exact: true });
    await draft.fill('Сохранить точную редакцию и цитату');
    await review.locator('input[type=file]').setInputFiles({ name: 'draft.png', mimeType: 'image/png', buffer: png });
    await chooseImage(); await review.waitFor({ state: 'hidden' });
    await workspace.locator('.image-preview .image-open img').evaluate(img => img.decode());
    await workspace.locator('.image-preview .image-open').click();
    const dialog = page.getByRole('dialog', { name: 'Просмотр изображений', exact: true });
    await dialog.getByRole('img').evaluate(img => img.decode());
    assert.equal(await dialog.getByRole('status').innerText(), '1 из 2');
    await page.keyboard.press('ArrowRight');
    await dialog.getByRole('status').filter({ hasText: '2 из 2' }).waitFor();
    assert.equal(await dialog.getByRole('status').innerText(), '2 из 2');
    await page.keyboard.press('Escape'); await dialog.waitFor({ state: 'detached' });
    assert(await workspace.locator('.image-preview .image-open').evaluate(el => el === document.activeElement));
    await workspace.locator('.image-preview app-artifact-role select').selectOption('Material');
    await nav.getByRole('heading', { name: 'Материалы', exact: true }).waitFor();
    await chooseDocument('Инженерные решения'); await chooseDocument('Требования');
    assert.equal(await draft.inputValue(), 'Сохранить точную редакцию и цитату');
    assert.equal(await review.locator('.quote').innerText(), 'Согласованный сценарий.');
    assert(await review.getByRole('button', { name: 'Удалить изображение draft.png', exact: true }).isVisible());
    await page.getByRole('tab', { name: 'Задача', exact: true }).click();
    await page.getByRole('tab', { name: 'Артефакты', exact: true }).click();
    assert.equal(await draft.inputValue(), 'Сохранить точную редакцию и цитату');
    documents = [...documents, { ...documents[0], id: 'requirements-v2', sourceArtifactId: 'requirements', content: '# Новые требования\n\nОбновлённый сценарий.' }];
    await review.locator('.edition-note').waitFor({ timeout: 20000 });
    assert.equal(await draft.inputValue(), 'Сохранить точную редакцию и цитату');
    await review.getByRole('button', { name: 'Отмена', exact: true }).click();
    await review.getByRole('button', { name: 'Комментарий к документу', exact: true }).click();
    await draft.fill('Сохранённый комментарий');
    const save = page.waitForResponse(r => r.url().endsWith('/comments') && r.request().method() === 'POST');
    await review.getByRole('button', { name: 'Добавить комментарий', exact: true }).click();
    assert.equal((await save).status(), 200);
    await review.getByText('Сохранённый комментарий', { exact: true }).waitFor();
    await review.locator('app-artifact-role select').selectOption('Reference');
    await page.waitForFunction(() => document.querySelector('app-artifact-review app-artifact-role select')?.value === 'Reference');
    await checkLayout(); await screenshot('fixture-wide');
    assert.equal(await nav.locator('.artifact-entry strong').first().evaluate(el => getComputedStyle(el).fontSize), '14px');
    assert.equal(await review.locator('.markdown-content p').first().evaluate(el => getComputedStyle(el).fontSize), '16px');
    await narrow(); await checkLayout(); await screenshot('fixture-narrow-document');
    const back = workspace.getByRole('button', { name: 'К списку артефактов', exact: true });
    await back.click(); assert(await nav.locator('.artifact-entry.active').evaluate(el => el === document.activeElement));
    await checkLayout(); await screenshot('fixture-narrow-list');
    await chooseImage(); await workspace.locator('.image-preview').waitFor();
    assert(await back.evaluate(el => el === document.activeElement));
    await checkLayout(); await screenshot('fixture-narrow-image');
    assert.equal(await workspace.locator('.image-preview select').evaluate(el => getComputedStyle(el).fontSize), '16px');
    await page.evaluate(() => document.documentElement.style.fontSize = '125%'); await checkLayout();
    await back.click(); await checkLayout();
    mode = 'unstarted'; await open(); await nav.locator('.image-entry').waitFor();
    assert.equal(await nav.locator('.artifact-entry').count(), 1);
    await chooseImage(); await workspace.locator('.image-preview').waitFor();
    await checkLayout();
    mode = 'empty'; await open();
    await page.getByRole('heading', { name: 'Артефакты пока не опубликованы', exact: true }).waitFor();
    assert.deepEqual(unknown, []);
    assert.equal(writes.length, 3, 'Only expected role edits and comment save');
    console.log('PASS fixture: left list/detail, all documents and role groups, clipboard, image originals/gallery, roles and comment requests, draft/file/quote persistence across documents/images/tabs/revision, typography, narrow keyboard focus, enlarged font, unstarted/empty.');
  }
  assert.deepEqual(errors, []);
  console.log('Evidence: ' + evidence);
} catch (error) {
  await screenshot(live ? 'live-failure' : 'fixture-failure');
  throw error;
} finally { await browser.close(); if (server) await new Promise(resolve => server.close(resolve)); }
