const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const { chromium } = require(process.argv[2] || 'C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/node_modules/playwright');

(async () => {
  assert.ok(process.env.BOY_SCOUT_VERIFY_SESSION, 'Run through scripts/invoke-verify.ps1');
  const base = 'http://127.0.0.1:5207';
  const directory = path.resolve(__dirname, 'artifacts/agent-layer-routing');
  const fixture = JSON.parse(await fs.readFile(path.join(directory, 'approval-fixture.json'), 'utf8'));
  const processes = await fetch(base + '/api/processes').then(response => response.json());
  assert.ok(processes[0].blocks.flatMap(block => block.stages).some(stage => stage.title === 'Согласование результата и следующего шага: API'));
  const taskPath = `/projects/${fixture.project.id}/tasks/${fixture.task.id}`;
  const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  try {
    const context = await browser.newContext({ viewport: null });
    const page = await context.newPage();
    const errors = []; const writes = [];
    page.on('pageerror', error => errors.push(error.message));
    await page.route('**/api/**', async route => {
      const request = route.request(); const pathname = new URL(request.url()).pathname;
      if (request.method() !== 'GET') {
        writes.push({ pathname, body: request.postDataJSON() });
        assert.equal(pathname, '/api' + taskPath + '/process-run/continue', 'Only the mocked approval may be posted');
        return route.fulfill({ json: { ...fixture.run, status: 'Running', pendingInteractionId: null, currentUserPrompt: null } });
      }
      const body = pathname === '/api/projects' ? [fixture.project]
        : pathname === '/api' + taskPath ? fixture.task
        : pathname === '/api' + taskPath + '/process-run' ? fixture.run
        : pathname === '/api/processes' ? processes : [];
      await route.fulfill({ json: body });
    });
    await page.goto(base + taskPath);
    const form = page.locator('app-stage-interaction');
    await form.getByRole('heading', { name: 'Нужно ваше решение', exact: true }).waitFor();
    const actions = fixture.run.currentStageWorkflow.actions;
    assert.deepEqual(actions.map(action => action.id), ['approve', 'revise']);
    assert.equal(await form.getByRole('button').count(), 2);
    for (const action of actions) await form.getByRole('button', { name: action.label, exact: true }).waitFor();
    const input = form.getByLabel('Замечания к результату', { exact: true });
    await input.fill('Результат принят, замечаний нет.');
    const checkLayout = async name => {
      await form.evaluate(element => element.scrollIntoView({ block: 'start' }));
      assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1), 'Page overflows');
      const checks = await form.getByRole('button').evaluateAll(buttons => buttons.map(button => ({
        text: button.textContent, clipped: button.scrollWidth > button.clientWidth + 1,
        font: getComputedStyle(button).fontSize, left: button.getBoundingClientRect().left, right: button.getBoundingClientRect().right,
      })));
      const width = await page.evaluate(() => innerWidth);
      assert.ok(checks.every(button => !button.clipped && button.left >= 0 && button.right <= width + 1), JSON.stringify(checks));
      assert.ok(checks.every(button => parseFloat(button.font) >= 14));
      assert.equal(await input.evaluate(element => getComputedStyle(element).fontSize), '16px');
      await page.screenshot({ path: path.join(directory, `approval-${name}.png`), fullPage: true });
    };
    await checkLayout('wide');
    const cdp = await context.newCDPSession(page); const { windowId } = await cdp.send('Browser.getWindowForTarget');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 900 } });
    await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
    await checkLayout('narrow');
    await form.getByRole('button', { name: 'Согласовать и продолжить', exact: true }).click();
    await form.waitFor({ state: 'detached' });
    assert.equal(writes.length, 1);
    const request = writes[0].body;
    assert.equal(request.actionId, 'approve');
    assert.ok(!('transitionId' in request) && !('next' in request), 'Human request must not encode a route');
    assert.equal(request.expectedRunId, fixture.run.id);
    assert.equal(request.executionId, fixture.run.currentStageExecutionId);
    assert.equal(request.interactionId, fixture.run.pendingInteractionId);
    const superseded = new Set(fixture.run.artifacts.filter(artifact => artifact.sourceArtifactId).map(artifact => artifact.sourceArtifactId));
    const latest = fixture.run.artifacts.filter(artifact => artifact.kind === 'Markdown' && !superseded.has(artifact.id)).map(artifact => artifact.id).sort();
    assert.deepEqual([...request.artifactIds].sort(), latest, 'Approval contains exactly the current document editions');
    assert.equal(request.values.comment, 'Результат принят, замечаний нет.');
    assert.deepEqual(errors, []);
    console.log('PASS: installed UI renders exactly two neutral actions in visible maximized/narrow Chrome, normal text sizes and no clipping; approval posts no destination and exact run/execution/interaction/current-document IDs. All API writes mocked.');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
