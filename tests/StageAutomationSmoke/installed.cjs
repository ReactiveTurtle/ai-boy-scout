const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const [playwright, projectId, output, base = 'http://127.0.0.1:5207'] = process.argv.slice(2);
const { chromium } = require(playwright);

// Installed-host check: create only an UNBOUND test script. Never start/resume a task or application.
(async () => {
  fs.mkdirSync(output, { recursive: true });
  const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  let ownId = null;
  try {
    const context = await browser.newContext({ viewport: null }); const page = await context.newPage(); page.setDefaultTimeout(20000);
    const errors = []; page.on('pageerror', error => errors.push(error.message));
    const endpoint = `${base}/api/projects/${projectId}/stage-automation`;
    const response = await page.request.get(endpoint); assert.equal(response.status(), 200);
    const before = await response.json();
    const title = `Проверка редактора без запуска · ${crypto.randomUUID()}`;
    const command = "Write-Output 'Unbound editor verification; do not execute.'";
    try {
      await page.goto(`${base}/projects/${projectId}/settings#stage-scripts`);
      const card = page.getByRole('region', { name: 'Скрипты этапов', exact: true });
      await card.getByRole('button', { name: 'Добавить скрипт', exact: true }).click();
      const editor = card.locator('details[open]').filter({ has: page.getByLabel('Название скрипта', { exact: true }) });
      await editor.getByLabel('Название скрипта', { exact: true }).fill(title);
      await editor.getByLabel('Команда PowerShell', { exact: true }).fill(command);
      const saved = page.waitForResponse(item => item.url() === endpoint && item.request().method() === 'PUT');
      await card.getByRole('button', { name: 'Сохранить скрипты и привязки', exact: true }).click();
      assert.equal((await saved).status(), 200);
      const after = await (await page.request.get(endpoint)).json();
      const own = after.definition.scripts.find(script => script.title === title); assert.ok(own); ownId = own.id;
      assert.deepEqual(after.definition.bindings, before.definition.bindings, 'No automatic execution binding is added');
      assert.deepEqual(after.definition.scripts.filter(script => script.id !== ownId), before.definition.scripts, 'Existing project scripts are preserved');
      await page.reload(); await card.locator('summary').filter({ hasText: title }).click();
      const ownEditor = card.locator('details[open]').filter({ has: page.getByLabel('Название скрипта', { exact: true }) });
      assert.equal(await ownEditor.getByLabel('Команда PowerShell', { exact: true }).inputValue(), command);
      const sizes = await ownEditor.evaluate(node => [...node.querySelectorAll('input,textarea')].map(element => getComputedStyle(element).fontSize));
      assert.ok(sizes.every(size => size === '16px'));
      await page.screenshot({ path: path.join(output, 'installed-editor.png'), fullPage: true });
      assert.deepEqual(errors, []);
      fs.writeFileSync(path.join(output, 'installed-result.json'), JSON.stringify({ status: 'PASS', projectId, ownId,
        actions: 'Saved/reloaded an unbound script via installed UI/API. No task/application started or resumed.', errors, sizes }, null, 2));
    } finally {
      // Reconcile only our own exact unbound item, preserving any concurrent unrelated edits.
      const current = await (await page.request.get(endpoint)).json();
      const own = current.definition.scripts.find(script => script.id === ownId || script.title === title);
      if (own) {
        assert.equal(own.command, command, 'Our test script was modified; do not discard somebody else’s edit');
        assert.equal(current.definition.bindings.some(binding => binding.scriptId === own.id), false, 'Our test script was bound externally; do not remove that decision');
        const removed = await page.request.put(endpoint, { data: { expectedRevision: current.revision,
          definition: { ...current.definition, scripts: current.definition.scripts.filter(script => script.id !== own.id) } } });
        assert.equal(removed.status(), 200, 'Cleanup CAS failed; do not overwrite a concurrent editor');
      }
      const restored = await (await page.request.get(endpoint)).json();
      assert.equal(restored.definition.scripts.some(script => script.title === title), false);
      fs.writeFileSync(path.join(output, 'installed-cleanup.json'), JSON.stringify({ status: 'PASS', removedOwnUnboundScript: true, finalRevision: restored.revision }, null, 2));
    }
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
