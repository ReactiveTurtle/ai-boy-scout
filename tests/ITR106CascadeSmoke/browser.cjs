const assert = require('node:assert/strict');
const { chromium } = require(process.argv[2]);
(async () => {
  const [baseUrl, projectId, taskId, ownUrl, phase] = process.argv.slice(3);
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  try {
    const page = await browser.newPage();
    const errors = [];
    page.on('pageerror', error => errors.push(error.message));
    page.on('response', response => { if (response.status() >= 500) errors.push(`HTTP ${response.status()} ${response.url()}`); });
    const endpoint = `${baseUrl}/api/projects/${projectId}/tasks/${taskId}/process-run`;
    const read = async () => (await page.request.get(endpoint)).json();
    await page.goto(`${baseUrl}/projects/${projectId}/tasks/${taskId}`);
    if (phase === 'capture') {
      await page.getByRole('textbox', { name: 'Ваш ответ', exact: true }).waitFor();
      const ownLink = page.getByRole('link', { name: /Открыть GitLab merge request/ });
      assert.equal(await ownLink.count(), 0);
      await page.getByRole('textbox', { name: 'Ваш ответ', exact: true }).fill(ownUrl);
      await page.getByRole('button', { name: 'Продолжить этап', exact: true }).click();
      await ownLink.waitFor();
      assert.equal(await ownLink.getAttribute('href'), ownUrl);
      assert.equal((await read()).gitLabMergeRequestUrl, ownUrl);
      assert.equal(await page.getByText('Ожидаем первый фоновый снимок.', { exact: true }).count(), 0);
      await page.reload();
      await ownLink.waitFor();
      assert.equal(await ownLink.getAttribute('href'), ownUrl);
      assert.deepEqual(errors, []);
      console.log('PASS: parent URL does not appear as own MR; explicit verified own-MR result appears in the task header by polling without reload and remains after reload.');
      return;
    }
    const form = page.locator('app-stage-interaction');
    const recheck = form.getByRole('button', { name: 'Перепроверить интеграцию', exact: true });
    await recheck.waitFor();
    assert.equal(await page.getByRole('link', { name: /Открыть GitLab merge request/ }).getAttribute('href'), ownUrl);
    const before = await read();
    await recheck.click();
    await page.waitForFunction(async ({ endpoint, token }) => {
      const run = await fetch(endpoint).then(response => response.json());
      return run.status === 'WaitingForUser' && run.pendingInteractionId !== token;
    }, { endpoint, token: before.pendingInteractionId });
    await recheck.waitFor();
    assert.equal((await read()).status, 'WaitingForUser');
    await page.reload();
    await recheck.waitFor();
    assert.equal((await read()).id, before.id);
    assert.equal((await page.request.post(baseUrl + '/smoke/parents-integrated')).ok(), true);
    await recheck.click();
    await page.getByText('Процесс завершён', { exact: true }).waitFor();
    await page.reload();
    await page.getByText('Процесс завершён', { exact: true }).waitFor();
    const after = await read();
    assert.equal(after.id, before.id);
    assert.equal(after.gitLabMergeRequestUrl, ownUrl);
    assert.equal(after.artifacts.filter(item => item.name === 'Integration.md').length, 3);
    assert.equal(await form.count(), 0);
    assert.deepEqual(errors, []);
    console.log('PASS: actual integration-wait UI remains waiting while the parent is open, rechecks without granting approval, survives reload and finishes only after controlled root-integration evidence.');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
