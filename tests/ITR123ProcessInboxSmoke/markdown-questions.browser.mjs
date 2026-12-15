import { spawn } from 'node:child_process';
import { once } from 'node:events';
import { pathToFileURL } from 'node:url';
import { resolve } from 'node:path';
import assert from 'node:assert/strict';
import { writeFile } from 'node:fs/promises';

// Run only inside scripts/invoke-verify.ps1: the fixture builds and serves shared UI output.
const { chromium } = await import(pathToFileURL(resolve(process.argv[2], 'index.mjs')));
const fixture = spawn('dotnet', ['run', '--project', 'tests/ITR123ProcessInboxSmoke', '--', resolve(process.argv[3]), '--serve'], {
  stdio: ['ignore', 'pipe', 'pipe'],
});
const markdown = '**Контекст:** нужно выбрать родительскую ветку для проверки изменения.\n\n**Предлагаю:**\n\n- Проверить `feature/родительская-ветка`.\n- Сохранить текущий чат и выполненные проверки.\n\n**Вне изменения:** публикация и перезапуск приложения.\n\n**Какой вариант выбираете?**\n\n<img src="x" onerror="window.markdownAttack=true"><script>window.markdownAttack=true</script>';
let browser;
let page;
let output = '';
fixture.stderr.on('data', data => process.stderr.write(data));
try {
  const base = await new Promise((resolveBase, reject) => {
    const timeout = setTimeout(() => reject(new Error('Fixture startup timeout: ' + output)), 90000);
    fixture.on('exit', code => { clearTimeout(timeout); reject(new Error(`Fixture exited: ${code}\n${output}`)); });
    fixture.stdout.on('data', data => {
      output += data;
      const match = output.match(/FIXTURE (http:\/\/127\.0\.0\.1:\d+)/);
      if (match) { clearTimeout(timeout); resolveBase(match[1]); }
    });
  });
  const get = async path => {
    const response = await fetch(base + path);
    assert(response.ok, `${path}: ${response.status}`);
    return response.json();
  };
  const post = async path => {
    const response = await fetch(base + path, { method: 'POST' });
    assert(response.ok, `${path}: ${response.status}`);
    return response;
  };
  const meta = await get('/fixture');
  const taskPath = `/projects/${meta.projectId}/tasks/${meta.taskId}`;
  const runPath = `/api${taskPath}/process-run`;
  browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  page = await browser.newPage({ viewport: null });
  const errors = [];
  page.on('pageerror', error => errors.push(error.message));
  let nativeMode = false;
  let plainMode = false;
  const nativeReplies = [];
  // Controlled display payloads; process replies/approvals still hit the real HTTP/SQLite fixture.
  await page.route('**/api/**', async route => {
    const request = route.request();
    const path = new URL(request.url()).pathname;
    if (request.method() === 'POST' && path === '/api/inbox/questions/que_native/reply') {
      nativeReplies.push(request.postDataJSON());
      return route.fulfill({ status: 204 });
    }
    if (request.method() !== 'GET') return route.continue();
    const response = await route.fetch();
    if (!(response.headers()['content-type'] ?? '').includes('application/json')) return route.fulfill({ response });
    const body = await response.json();
    const rewrite = value => {
      if (!value || typeof value !== 'object') return;
      for (const [key, child] of Object.entries(value)) {
        if ((key === 'currentUserPrompt' || key === 'userPrompt') && typeof child === 'string') value[key] = markdown;
        else rewrite(child);
      }
    };
    rewrite(body);
    if (path === '/api/inbox') {
      const native = body.find(item => item.id === 'que_native');
      native.question.questions = [{ header: 'Выбор ветки', question: plainMode ? 'Обычный вопрос без разметки?' : markdown,
        options: [{ label: 'Сохранить ветку', description: 'Продолжить в текущем чате без публикации изменений и без повторения выполненных проверок.' }],
        multiple: false, custom: true }];
      if (nativeMode) Object.assign(native, { projectId: meta.projectId, projectTaskId: meta.taskId, processRunId: meta.runId, sessionId: 'ses_original' });
    }
    return route.fulfill({ response, json: body });
  });
  const checkMarkdown = async locator => {
    await locator.locator('li').first().waitFor();
    assert.equal(await locator.locator('li').count(), 2);
    assert.match(await locator.locator('strong').first().innerText(), /Контекст/);
    assert.equal(await locator.locator('code').innerText(), 'feature/родительская-ветка');
    assert.equal(await locator.locator('script, [onerror]').count(), 0, 'Unsafe Markdown reached the DOM');
    assert.equal(await page.evaluate(() => window.markdownAttack), undefined);
    assert.equal(await locator.locator('p').first().evaluate(element => getComputedStyle(element).fontSize), '16px');
    assert.equal(await locator.locator('code').evaluate(element => getComputedStyle(element).fontSize), '14px');
  };
  await page.goto(base + '/inbox');
  const native = page.locator('app-opencode-question-form');
  const plain = page.locator('.inbox-card').filter({ hasText: 'Process awaiting a reply' });
  await checkMarkdown(native.locator('app-markdown'));
  await checkMarkdown(plain.locator('app-markdown'));
  const desktopWidth = await page.evaluate(() => window.innerWidth);
  assert(desktopWidth > 700, `Chrome did not start maximized: ${desktopWidth}`);
  await page.screenshot({ path: resolve(process.argv[3], 'markdown-questions-desktop.png'), fullPage: true });
  // Change the real Chrome window, never impose a Playwright viewport.
  const cdp = await page.context().newCDPSession(page);
  const { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 500, height: 900 } });
  await page.waitForFunction(() => window.innerWidth <= 600);
  await checkMarkdown(native.locator('app-markdown'));
  await checkMarkdown(plain.locator('app-markdown'));
  assert(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), 'Narrow question overflows');
  const overlaps = await native.locator('.answer-option').first().evaluate(element => {
    const input = element.querySelector('input').getBoundingClientRect();
    const copy = element.querySelector('.answer-copy').getBoundingClientRect();
    return input.right > copy.left;
  });
  assert.equal(overlaps, false, 'Long Russian option text overlaps the input');
  await page.screenshot({ path: resolve(process.argv[3], 'markdown-questions-narrow.png'), fullPage: true });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  await native.getByRole('radio', { name: /Сохранить ветку/ }).check();
  await Promise.all([page.waitForResponse(response => response.url().endsWith('/que_native/reply')),
    native.getByRole('button', { name: 'Отправить ответы' }).click()]);
  assert.deepEqual(nativeReplies.at(-1), { answers: [['Сохранить ветку']] });
  await native.getByRole('radio', { name: /Введите свой ответ/ }).check();
  await native.getByRole('textbox', { name: 'Ваш ответ' }).fill('feature/свой-вариант');
  await Promise.all([page.waitForResponse(response => response.url().endsWith('/que_native/reply')),
    native.getByRole('button', { name: 'Отправить ответы' }).click()]);
  assert.deepEqual(nativeReplies.at(-1), { answers: [['feature/свой-вариант']] });
  await plain.getByRole('textbox', { name: 'Ваш ответ' }).fill('feature/confirmed');
  await plain.getByRole('button', { name: 'Продолжить этап' }).click();
  await plain.waitFor({ state: 'hidden' });
  assert.equal((await get(runPath)).pendingUserResponse, 'feature/confirmed');

  await post('/fixture/wait');
  await page.goto(base + taskPath);
  await checkMarkdown(page.locator('.waiting-copy app-markdown'));
  const action = await (await post('/fixture/action')).json();
  await page.goto(base + '/inbox');
  const actionCard = page.locator('.inbox-card').filter({ hasText: 'Inbox approval form' });
  await checkMarkdown(actionCard.locator('app-stage-interaction > section > app-markdown'));
  await page.goto(`${base}/projects/${action.projectId}/tasks/${action.taskId}`);
  await checkMarkdown(page.locator('app-stage-interaction > section > app-markdown'));
  await page.getByRole('textbox', { name: /Ваше имя/ }).fill('Денис');
  await page.getByRole('checkbox', { name: /Документ прочитан/ }).check();
  await page.getByRole('button', { name: 'Принять результат', exact: true }).click();
  await page.locator('app-stage-interaction').waitFor({ state: 'hidden' });
  const accepted = await get(`/api/projects/${action.projectId}/tasks/${action.taskId}/process-run`);
  assert.equal(accepted.status, 'Running');
  assert.match(accepted.pendingUserResponse, /Принять результат/);
  nativeMode = true;
  await page.goto(base + taskPath);
  await checkMarkdown(page.locator('app-opencode-question-form app-markdown'));
  plainMode = true;
  await page.goto(base + '/inbox');
  await native.getByText('Обычный вопрос без разметки?', { exact: true }).waitFor();
  assert.deepEqual(errors, []);
  console.log('PASS: Markdown native/process questions in Inbox/task progress; Chrome wide/narrow typography, sanitization, original option/custom answer payloads, real process reply and explicit approval.');
} catch (error) {
  if (page) {
    await page.screenshot({ path: resolve(process.argv[3], 'markdown-questions-failure.png'), fullPage: true });
    await writeFile(resolve(process.argv[3], 'markdown-questions-failure.html'), await page.content());
  }
  throw error;
} finally {
  await browser?.close();
  fixture.kill();
  if (fixture.exitCode === null) await once(fixture, 'exit');
}
