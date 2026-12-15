const assert = require('node:assert/strict');
const { chromium } = require(process.argv[2]);

(async () => {
  const [baseUrl, projectId, taskId] = process.argv.slice(3);
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  let releaseHeld = () => {};
  try {
    const page = await browser.newPage();
    const errors = [];
    page.on('pageerror', error => errors.push(error.message));
    await page.goto(`${baseUrl}/projects/${projectId}/tasks/${taskId}`);
    const activity = page.getByRole('region', { name: 'Последние активности агента' });
    await activity.waitFor();
    const disclosure = activity.locator('.activity-disclosure');
    assert.equal(await disclosure.evaluate(element => element.open), false);
    assert.ok((await activity.boundingBox()).height <= 48, 'Collapsed activity must remain a miniature row');
    await activity.locator('.activity-summary').focus();
    await page.keyboard.press('Enter');
    assert.equal(await disclosure.evaluate(element => element.open), true);
    const waitText = async text => {
      if (!await disclosure.evaluate(element => element.open)) await activity.locator('.activity-summary').click();
      const target = activity.locator('.activity-content').getByText(text, { exact: true });
      await target.waitFor({ state: 'attached' });
      await target.waitFor();
    };
    const mode = value => page.request.post(`${baseUrl}/smoke/mode/${value}`);
    const texts = () => activity.locator('pre').allTextContents();
    await waitText('2 files found');
    assert.equal(await activity.locator('details').count(), 1, 'Activity must have no category disclosures');
    assert.deepEqual(await texts(), ['Inspecting current requirements', 'Reading source files', '2 files found']);
    assert.equal(await activity.getByText('Private context and requirements', { exact: true }).count(), 0);
    await mode('updated');
    await waitText('Tests are now running');
    assert.deepEqual(await texts(), ['Reading source files', '2 files found', 'Tests are now running']);
    assert.equal(await activity.locator('.activity-preview').innerText(), 'Tests are now running');
    await mode('reasoning');
    await waitText('Checking the final result');
    await mode('pending');
    await waitText('Run checks');
    await mode('offline');
    await waitText('Не удалось получить активность OpenCode. Повторим при следующем обновлении.');
    assert.equal(await page.getByRole('button', { name: 'Остановить процесс', exact: true }).isEnabled(), true);
    await mode('empty');
    await waitText('Пока нет активности.');
    assert.equal(await activity.getByText('Tests are now running', { exact: true }).count(), 0);
    for (const count of [1, 2]) {
      await mode(`count-${count}`);
      await waitText(`Activity ${count}`);
      assert.deepEqual(await texts(), Array.from({ length: count }, (_, index) => `Activity ${index + 1}`));
    }
    await mode('long');
    await waitText('Показан конец вывода (до 8 000 символов).');
    assert.equal((await activity.locator('pre').last().innerText()).length, 8000);
    await page.setViewportSize({ width: 390, height: 844 });
    assert.equal(await activity.evaluate(element => element.scrollWidth <= element.clientWidth), true);
    await page.setViewportSize({ width: 1280, height: 900 });

    // Hold a response from the old execution while a retry creates a different chat.
    await mode('initial');
    await waitText('2 files found');
    let held = false;
    let notifyHeld;
    const ready = new Promise(resolve => { notifyHeld = resolve; });
    const released = new Promise(resolve => { releaseHeld = resolve; });
    const endpoint = `**/api/projects/${projectId}/tasks/${taskId}/process-run/agent-activity`;
    await page.route(endpoint, async route => {
      if (held) return route.continue();
      held = true;
      const old = await route.fetch();
      notifyHeld();
      await released;
      await route.fulfill({ response: old });
    });
    await Promise.race([ready, new Promise((_, reject) => { const timer = setTimeout(() => reject(new Error('No activity poll')), 10000); timer.unref(); })]);
    await mode('updated');
    await page.request.post(`${baseUrl}/smoke/retry`);
    await waitText('Tests are now running');
    const oldFinished = page.waitForResponse(response => response.url().endsWith('/agent-activity'));
    releaseHeld();
    await oldFinished;
    await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
    assert.deepEqual(await texts(), ['Reading source files', '2 files found', 'Tests are now running']);
    await waitText('Tests are now running');
    await page.reload();
    await waitText('Tests are now running');
    await page.request.post(`${baseUrl}/smoke/complete`);
    await page.getByText('Процесс завершён', { exact: true }).waitFor();
    await waitText('Tests are now running');
    assert.equal(await activity.getByRole('link', { name: 'Открыть полный чат OpenCode' }).count(), 1);
    assert.deepEqual(errors, []);
    console.log('PASS: last three events in chronological order without categories, eviction of oldest event, one/two/zero-event states, latest collapsed preview, live updates, keyboard disclosure, bounded output, mobile layout, stale responses, reload and completed-run activity.');
  } finally { releaseHeld(); await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
