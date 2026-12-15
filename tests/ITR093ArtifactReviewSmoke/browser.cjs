const assert = require('node:assert/strict');
const { chromium } = require(process.argv[2]);

(async () => {
  const [baseUrl, projectId, taskId, runId, artifactId, mode] = process.argv.slice(3);
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  try {
    const page = await browser.newPage();
    const errors = [];
    page.on('pageerror', error => errors.push(error.message));
    const taskUrl = `${baseUrl}/projects/${projectId}/tasks/${taskId}`;
    const root = `/api/projects/${projectId}/tasks/${taskId}`;
    await page.goto(taskUrl);
    if (mode === 'history') {
      const previous = page.locator('.previous-run').filter({ has: page.locator('summary', { hasText: runId }) });
      await previous.locator(':scope > summary').click();
      const review = previous.locator('app-artifact-review');
      await review.getByRole('heading', { name: 'План проверки — исправлено', exact: true }).waitFor();
      const original = review.locator(`[data-artifact-id="${artifactId}"]`);
      await original.locator('summary').click();
      await original.getByText('Add boundary cases to the plan', { exact: true }).waitFor();
      assert.equal(await review.locator('input[type="checkbox"]').count(), 0);
      assert.equal(await review.getByRole('button', { name: 'Добавить комментарий', exact: true }).count(), 0);
      assert.deepEqual(errors, []);
      console.log('PASS: historical Markdown versions and comments remain visible and read-only after Process refresh.');
      return;
    }

    const review = page.locator('app-artifact-review').first();
    const original = review.locator(`[data-artifact-id="${artifactId}"]`);
    await original.getByRole('heading', { name: 'План проверки', exact: true }).waitFor();
    assert.equal(await original.locator('table th').count(), 2);
    assert.match(await original.locator('pre code').innerText(), /Console.WriteLine/);
    assert.equal(await original.locator('script, [onerror]').count(), 0);
    assert.equal(await page.evaluate(() => window.__artifactInjected), undefined);
    assert.equal(await original.locator('a[href^="javascript:"]').count(), 0);
    await original.getByRole('textbox').fill('Add boundary cases to the plan');
    const added = page.waitForResponse(response => response.url().endsWith('/comments') && response.request().method() === 'POST');
    await original.getByRole('button', { name: 'Добавить комментарий', exact: true }).click();
    assert.equal((await added).status(), 200);
    await original.getByText('Add boundary cases to the plan', { exact: true }).waitFor();
    assert.equal((await page.request.get(`${baseUrl}${root}/process-run`).then(response => response.json())).status, 'WaitingForUser');
    await page.reload();
    await original.getByText('Add boundary cases to the plan', { exact: true }).waitFor();
    await original.getByRole('checkbox').check();
    const submitted = page.waitForResponse(response => response.url().endsWith('/artifact-review') && response.request().method() === 'POST');
    await review.getByRole('button', { name: 'Передать замечания в этап (1)', exact: true }).click();
    assert.equal((await submitted).status(), 200);
    await page.waitForFunction(async () => (await fetch('/__fixture/state').then(response => response.json())).revisionStarted);
    // Append another comment while the model result is deliberately in flight.
    await original.getByRole('textbox').fill('A note while the model is working');
    const concurrent = page.waitForResponse(response => response.url().endsWith('/comments') && response.request().method() === 'POST');
    await original.getByRole('button', { name: 'Добавить комментарий', exact: true }).click();
    assert.equal((await concurrent).status(), 200);
    await page.request.post(`${baseUrl}/__fixture/release-revision`);
    await review.getByRole('heading', { name: 'План проверки — исправлено', exact: true }).waitFor();
    assert.equal(await review.locator('.work-artifact').count(), 2);
    const oldDetails = original.locator('details');
    if (!(await oldDetails.evaluate(element => element.open))) await original.locator('summary').click();
    await original.getByText('A note while the model is working', { exact: true }).waitFor();
    assert.equal(await original.locator('.artifact-comment').count(), 2);
    await page.locator('textarea[name="response"]').fill('The internal review is complete; continue to GitLab');
    await page.getByRole('button', { name: /Продолжить этап/ }).click();
    await page.waitForFunction(async (root) => (await fetch(`${root}/process-run`).then(response => response.json())).status === 'Completed', root);
    assert.deepEqual(errors, []);
    console.log('PASS: real Angular renders/sanitizes MD, saves/reloads comments, submits review, preserves a concurrent comment, shows immutable revisions and continues to the later Stage after the human response.');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
