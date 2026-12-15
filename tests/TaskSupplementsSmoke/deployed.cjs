const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const { chromium } = require(process.env.TODOGRAPH_PLAYWRIGHT ?? path.join(require('node:os').homedir(), '.config', 'opencode', 'node_modules', 'playwright'));

const origin = 'http://127.0.0.1:5207';
const output = path.resolve('artifacts/task-supplements/deployed-chat-' + Date.now());
const result = { readOnly: true, errors: [], writes: [], metrics: [] };
async function get(url) {
  const response = await fetch(url, { signal: AbortSignal.timeout(15000) });
  if (!response.ok) return null;
  return response.json();
}
(async () => {
  await fs.mkdir(output, { recursive: true });
  assert.equal((await get(origin + '/api/health'))?.status, 'ok');
   const requested = process.argv[2] ? new URL(process.argv[2]) : null;
   assert(!requested || requested.origin === origin, 'Use the local TodoGraph origin');
   const requestedIds = requested?.pathname.match(/^\/projects\/([^/]+)\/tasks\/([^/]+)$/);
   assert(!requested || requestedIds, 'Expected a task URL');
   const projects = requestedIds ? [{ id: requestedIds[1] }] : await get(origin + '/api/projects');
  assert.ok(Array.isArray(projects));
  const candidates = [];
  for (const project of projects) {
     const tasks = requestedIds ? [{ id: requestedIds[2] }] : await get(`${origin}/api/projects/${project.id}/tasks`);
     for (const task of (tasks ?? []).filter(task => requestedIds || !task.isArchived).slice(0, 8)) {
      const run = await get(`${origin}/api/projects/${project.id}/tasks/${task.id}/process-run`);
       if (run && (requestedIds || !['Completed', 'Superseded', 'Stopping'].includes(run.status))) {
        candidates.push({ projectId: project.id, taskId: task.id, runId: run.id, status: run.status });
      }
    }
  }
  candidates.sort((a, b) => Number(b.status === 'WaitingForUser') - Number(a.status === 'WaitingForUser'));
  const selected = candidates[0];
   assert.ok(selected, 'No existing unfinished task; do not create or resume a task just for this check');
   const taskHeader = await get(`${origin}/api/projects/${selected.projectId}/tasks/${selected.taskId}`);
   const readOnlyTask = Boolean(taskHeader?.isArchived) || ['Completed', 'Superseded', 'Stopping'].includes(selected.status);
   selected.isArchived = Boolean(taskHeader?.isArchived);
  const endpoint = `${origin}/api/projects/${selected.projectId}/tasks/${selected.taskId}/supplements`;
   const history = await get(endpoint);
   assert.ok(Array.isArray(history?.items), 'Installed supplements API unavailable');
   assert(history.items.every(item => ['Unknown', 'TaskChat', 'Agent'].includes(item.source)), 'Installed API explicitly returns persisted provenance');
   const observations = await get(endpoint.replace(/\/supplements$/, '/observations'));
   assert.ok(Array.isArray(observations?.items), 'Installed observation history API unavailable');
   assert(observations.items.every(item => ['Pending', 'Reviewing', 'Published', 'Failed'].includes(item.status)), 'Installed observer history returns explicit workflow status');
   if (selected.isArchived) assert(observations.items.every(item => !item.canRetry), 'Archived observation history cannot be retried');
   result.observations = observations;
  result.selected = selected;
   result.url = `${origin}/projects/${selected.projectId}/tasks/${selected.taskId}?panel=progress`;
  const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  try {
    const context = await browser.newContext({ viewport: null });
    const page = await context.newPage();
    page.on('pageerror', error => result.errors.push(error.message));
    await page.route('**/api/**', async route => {
      if (route.request().method() !== 'GET') {
        result.writes.push({ method: route.request().method(), url: route.request().url() });
        return route.abort();
      }
      return route.continue();
    });
    await page.goto(result.url);
    const pane = page.locator('app-task-supplements');
     await pane.getByRole('heading', { name: 'Координатор задачи', exact: true }).waitFor();
     assert.equal(await pane.locator('.observation-mode').innerText(), 'Наблюдения — без действий');
    assert.equal(await pane.evaluate(e => e.closest('[role="tabpanel"]').id), 'task-progress-panel');
     assert.equal(await page.locator('#task-progress-tab').getAttribute('aria-selected'), 'true');
     assert.match(await page.locator('#task-progress-tab').innerText(), /Диалог/);
     const input = pane.getByRole('textbox', { name: 'Сообщение координатору' });
    const submit = pane.locator('#task-supplement-form button[type="submit"]');
    await input.waitFor();
    assert.equal(await submit.isDisabled(), true);
     if (readOnlyTask) {
       assert.equal(await input.isDisabled(), true, 'Archived/terminal chat is history only');
       assert.equal(await pane.locator('.question-link').count(), 0, 'Archive never advertises an active response');
     } else {
       await input.fill('Локальная проверка интерфейса: этот текст не отправляется и не сохраняется.');
       assert.equal(await submit.isEnabled(), true);
     }
    await page.getByRole('tab', { name: 'Артефакты', exact: true }).click();
    await pane.waitFor({ state: 'hidden' });
    assert.equal(await page.locator('#task-artifacts-panel app-task-supplements').count(), 0);
      await page.locator('app-task-situation .attention').click();
     await pane.waitFor({ state: 'visible' });
      if (readOnlyTask) assert.equal(await input.inputValue(), '');
      else assert.match(await input.inputValue(), /не отправляется/);
      if (history.items.length) await page.waitForFunction(count => document.querySelectorAll('app-task-supplements .input-message').length >= count, history.items.length);
     const authors = await pane.locator('.input-message').evaluateAll(messages => messages.map(message => ({
       source: message.getAttribute('data-source'), label: message.querySelector('.message-heading strong').textContent,
       userBubble: message.classList.contains('user-message'),
     })));
     for (const author of authors) {
       assert.equal(author.label, author.source === 'TaskChat' ? 'Вы' : author.source === 'Agent' ? 'Сообщение агента' : 'Обращение · источник не указан');
       assert.equal(author.userBubble, author.source === 'TaskChat', 'Only direct task input uses the user role');
     }
      result.authors = authors;
      assert.equal(await pane.locator('.observation .user-message,.observation .input-message').count(), 0, 'Observer notes never masquerade as human input');
      if (selected.isArchived) assert.equal(await pane.getByRole('button', { name: 'Повторить наблюдение', exact: true }).count(), 0);
     assert.match(await pane.locator('.run-card-heading').innerText(), /Текущий этап/);
     assert(await pane.locator('.run-heading-copy h2').innerText(), 'Pinned stage has a real title');
     assert.equal(await pane.locator('.run-card-heading').evaluate(e => !!e.closest('.transcript')), false);
    const cdp = await context.newCDPSession(page);
    const { windowId } = await cdp.send('Browser.getWindowForTarget');
    for (const size of ['maximized', 500]) {
      if (size === 500) {
        await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
        await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 500, height: 1000 } });
      }
      await pane.scrollIntoViewIfNeeded();
      const metric = await pane.evaluate(e => ({ windowWidth: innerWidth, pageWidth: document.documentElement.scrollWidth,
        frameBottom: e.getBoundingClientRect().bottom, workspaceBottom: e.closest('.page-host').getBoundingClientRect().bottom,
        composerBottom: e.querySelector('.composer').getBoundingClientRect().bottom,
        textareaFont: getComputedStyle(e.querySelector('#coordinator-message')).fontSize,
        buttonFonts: [...e.querySelectorAll('button')].map(e => getComputedStyle(e).fontSize),
        clipped: [...e.querySelectorAll('p,h3,button,label,textarea')].filter(e => !e.classList.contains('sr-only') && e.clientWidth && e.scrollWidth > e.clientWidth + 2).map(e => e.tagName) }));
      assert.ok(metric.pageWidth <= metric.windowWidth);
       assert.equal(metric.textareaFont, '16px');
       assert(metric.frameBottom <= metric.workspaceBottom + 1);
       assert(metric.composerBottom <= metric.workspaceBottom + 1);
      assert.ok(metric.buttonFonts.every(font => parseFloat(font) >= 14));
      assert.deepEqual(metric.clipped, []);
      result.metrics.push(metric);
      const stream = pane.locator('.transcript');
      if (await stream.evaluate(e => e.scrollHeight > e.clientHeight + 2)) {
        const region = await stream.boundingBox();
        await stream.evaluate(e => { e.scrollTop = 0; });
        const outerTop = await page.locator('.page-host').evaluate(e => e.scrollTop);
        await page.mouse.move(region.x + region.width / 2, region.y + Math.min(80, region.height / 2));
        await page.mouse.wheel(0, 300);
        await page.waitForFunction(() => document.querySelector('.transcript').scrollTop > 0);
        assert.equal(await page.locator('.page-host').evaluate(e => e.scrollTop), outerTop, 'Only the installed chat feed scrolls');
      }
      const questionLink = pane.locator('.question-link');
      if (await questionLink.count()) {
        await questionLink.click();
        assert(await pane.locator('[chat-question]').evaluate(e => {
          const stream = e.closest('.transcript');
          if (!stream) return false;
          const question = e.getBoundingClientRect(), feed = stream.getBoundingClientRect();
          return question.top >= feed.top - 1 && question.top < feed.bottom;
        }), 'Required question opens inside the installed chat');
      }
      await pane.screenshot({ path: path.join(output, `supplements-${size}.png`) });
      await page.screenshot({ path: path.join(output, `task-${size}.png`) });
    }
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
     await page.reload();
     await input.waitFor();
     assert.equal(await pane.locator('#task-supplement-form textarea').count(), 1);
     assert.equal(await input.inputValue(), '', 'Reload does not publish a local draft');
     assert.equal(await page.locator('.workspace-tools').evaluate(e => e.open), false);
     assert.equal(await page.locator('.execution-details').evaluate(e => e.open), false);
    assert.deepEqual(result.errors, []);
    assert.deepEqual(result.writes, []);
    result.passed = true;
    await fs.writeFile(path.join(output, 'result.json'), JSON.stringify(result, null, 2));
      console.log(`PASS installed TodoGraph: real history API and source labels, main coordinator chat, ${readOnlyTask ? 'archived/terminal read-only composer' : 'draft retained between tabs'}, maximized/narrow Chrome, technical details collapsed; no POSTs. ${result.url}\nEvidence: ${output}`);
  } finally { await browser.close(); }
})().catch(async error => {
  result.failure = error.stack;
  await fs.mkdir(output, { recursive: true });
  await fs.writeFile(path.join(output, 'result.json'), JSON.stringify(result, null, 2));
  console.error(error);
  process.exitCode = 1;
});
