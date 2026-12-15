const assert = require('node:assert/strict');
const path = require('node:path');
const fs = require('node:fs');
const { chromium } = require(process.env.PLAYWRIGHT_MODULE || path.join(require('node:os').homedir(), '.config/opencode/node_modules/playwright'));

(async () => {
  const [apiBase, processId, output, uiBase = apiBase] = process.argv.slice(2);
  const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  try {
    const context = await browser.newContext({ viewport: null });
    const page = await context.newPage();
    page.setDefaultTimeout(30000);
    const errors = [];
    page.on('pageerror', error => errors.push(error.message));
    if (uiBase !== apiBase) await page.route('**/api/**', async route => {
      const url = new URL(route.request().url());
      const response = await route.fetch({ url: apiBase + url.pathname + url.search });
      await route.fulfill({ response });
    });
    const current = async () => {
      const response = await context.request.get(`${apiBase}/api/processes/${processId}`);
      assert.equal(response.status(), 200); return response.json();
    };
    const initial = await current();
    const [first, second] = initial.blocks[0].stages;
    // A long, removable route changes automatic spacing. It is also the sole incoming
    // connection to Finish: deleting a connection must not remove this canvas element.
    const workflow = transitions => ({ transitions, fields: [], actions: [], requiresApproval: false });
    const removableLabel = 'Завершить процесс после подробной проверки результата и всех согласованных требований';
    for (const [stage, transitions] of [
      [first, [{ id: 'next', label: 'К проверке', targetStageId: second.id, requiresCompletion: true },
        { id: 'finish', label: removableLabel, targetStageId: null, requiresCompletion: true }]],
      [second, [{ id: 'retry', label: 'Повторить проверку', targetStageId: first.id, requiresCompletion: true }]],
    ]) {
      const response = await context.request.put(`${apiBase}/api/processes/${processId}/blocks/${initial.blocks[0].id}/stages/${stage.id}/behavior`,
        { data: { completionCriteria: 'Требования проверены.', workflow: workflow(transitions) } });
      assert.equal(response.status(), 200);
    }
    const settle = async () => {
      await page.locator('.graph-panel[data-routing-pending="false"]').waitFor();
      await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
    };
    const snapshot = () => page.evaluate(() => ({
      points: Object.fromEntries([...document.querySelectorAll('.graph-node')].map(node => [node.dataset.nodeId,
        { x: +node.dataset.worldX, y: +node.dataset.worldY }])),
      screen: Object.fromEntries([...document.querySelectorAll('.graph-node')].map(node => {
        const box = node.getBoundingClientRect(); return [node.dataset.nodeId, { x: box.x, y: box.y }];
      })),
      zoom: document.querySelector('.zoom-value').textContent,
    }));
    const assertStable = (actual, expected, message) => {
      assert.deepEqual(actual.points, expected.points, `${message}: exact world coordinates and node set`);
      assert.equal(actual.zoom, expected.zoom, `${message}: zoom`);
      for (const [id, point] of Object.entries(expected.screen)) {
        // CSS transforms use floating-point matrices. A changed SVG bounds origin
        // can introduce a sub-pixel rounding delta without moving the camera.
        assert.ok(Math.abs(actual.screen[id].x - point.x) < .01 && Math.abs(actual.screen[id].y - point.y) < .01,
          `${message}: screen position of ${id}`);
      }
    };
    const edge = () => page.getByRole('button', { name: `Редактировать связь: ${removableLabel}`, exact: true });
    const open = async () => { await edge().locator('text').click(); await settle(); };
    const deleteEdge = async accept => {
      await edge().focus();
      const shown = page.waitForEvent('dialog');
      const press = page.keyboard.press('Delete');
      const dialog = await shown;
      assert.equal(dialog.type(), 'confirm');
      await (accept ? dialog.accept() : dialog.dismiss()); await press;
    };
    await page.goto(`${uiBase}/processes`);
    await page.locator(`.graph-node[data-node-id="${first.id}"]`).waitFor(); await settle();
    await page.getByRole('button', { name: 'Вместить', exact: true }).click(); await settle();
    await open();
    const beforeCancel = await snapshot();
    await deleteEdge(false); await settle();
    assertStable(await snapshot(), beforeCancel, 'cancel preserves world points, screen points and zoom');
    const savedBefore = await current();
    const versionsBefore = await (await context.request.get(`${apiBase}/api/processes/${processId}/versions`)).json();
    const before = await snapshot();
    await deleteEdge(true);
    await settle();
    assertStable(await snapshot(), before, 'local deletion preserves camera and exact coordinates before saving');
    assert.equal((await current()).definitionRevision, savedBefore.definitionRevision, 'local deletion does not save a version');
    const response = page.waitForResponse(response => response.url().endsWith('/source') && response.request().method() === 'PUT');
    await page.getByRole('button', { name: 'Сохранить граф', exact: true }).click();
    assert.equal((await response).status(), 200); await settle();
    const after = await snapshot();
    fs.writeFileSync(path.join(output, 'positions.json'), JSON.stringify({ before, after }, null, 2));
    await page.screenshot({ path: path.join(output, 'positions-after-delete.png') });
    assert.deepEqual(after.points, before.points, 'connection removal preserves every node and its exact world coordinates');
    assertStable(after, before, 'connection removal does not change camera or card screen positions');
    const saved = await current();
    assert.equal(saved.definitionRevision, savedBefore.definitionRevision + 1);
    assert.deepEqual(saved.blocks[0].stages[0].workflow.transitions.map(route => route.id), ['next']);
    const versionsAfter = await (await context.request.get(`${apiBase}/api/processes/${processId}/versions`)).json();
    assert.equal(versionsAfter.length, versionsBefore.length + 1);
    await page.reload(); await settle();
    assert.deepEqual((await snapshot()).points, before.points, 'reload preserves the original automatic layout, including Finish without inbound edges');

    // Reintroduce the route, then move a card across the origin. Local editing
    // and the whole-graph save must preserve the exact manual layout and camera.
    const restore = await context.request.put(`${apiBase}/api/processes/${processId}/source`, { data: {
      expectedRevision: saved.definitionRevision, sourceText: savedBefore.sourceText, summary: 'Restore connection for manual-layout regression',
    } });
    assert.equal(restore.status(), 200);
    await page.reload(); await settle();
    const firstNode = page.locator(`.graph-node[data-node-id="${first.id}"]`);
    await firstNode.focus();
    await firstNode.press('Shift+ArrowLeft'); await firstNode.press('Shift+ArrowLeft'); await settle();
    assert.ok(+await firstNode.getAttribute('data-world-x') < 0, 'fixture includes a negative world coordinate');
    await page.getByRole('button', { name: 'Вместить', exact: true }).click(); await settle();
    await open();
    const manual = await snapshot();
    await deleteEdge(false); await settle();
    assertStable(await snapshot(), manual, 'cancel keeps manual/negative layout and camera');
    await page.reload(); await settle();
    assert.deepEqual((await snapshot()).points, manual.points, 'manual/negative coordinates survive reload');
    await page.getByRole('button', { name: 'Вместить', exact: true }).click(); await settle();
    await open();
    const manualBeforeDelete = await snapshot();
    await deleteEdge(true);
    await settle();
    assertStable(await snapshot(), manualBeforeDelete, 'local deletion keeps manual/negative coordinates');
    const retryResponse = page.waitForResponse(response => response.url().endsWith('/source') && response.request().method() === 'PUT');
    await page.getByRole('button', { name: 'Сохранить граф', exact: true }).click();
    assert.equal((await retryResponse).status(), 200); await settle();
    assertStable(await snapshot(), manualBeforeDelete, 'successful save also retains manual/negative coordinates and camera');
    await page.reload(); await settle();
    assert.deepEqual((await snapshot()).points, manualBeforeDelete.points);

    // Browser storage can be unavailable. Reload is intentionally not guaranteed
    // in this mode; the in-memory layout must still survive same-process saving.
    const withoutRoute = await current();
    const restoreAgain = await context.request.put(`${apiBase}/api/processes/${processId}/source`, { data: {
      expectedRevision: withoutRoute.definitionRevision, sourceText: savedBefore.sourceText, summary: 'Restore connection for unavailable-storage regression',
    } });
    assert.equal(restoreAgain.status(), 200);
    await page.addInitScript(() => {
      const get = Storage.prototype.getItem, set = Storage.prototype.setItem;
      Storage.prototype.getItem = function (key) { if (key.startsWith('todograph.process-layout.')) throw new DOMException('Blocked', 'SecurityError'); return get.call(this, key); };
      Storage.prototype.setItem = function (key, value) { if (key.startsWith('todograph.process-layout.')) throw new DOMException('Blocked', 'SecurityError'); return set.call(this, key, value); };
    });
    await page.reload(); await settle();
    await page.getByRole('button', { name: 'Вместить', exact: true }).click(); await settle();
    await open();
    const inMemory = await snapshot();
    await deleteEdge(true);
    await settle();
    assertStable(await snapshot(), inMemory, 'unavailable storage preserves local deletion layout');
    const memoryResponse = page.waitForResponse(response => response.url().endsWith('/source') && response.request().method() === 'PUT');
    await page.getByRole('button', { name: 'Сохранить граф', exact: true }).click();
    assert.equal((await memoryResponse).status(), 200); await settle();
    assertStable(await snapshot(), inMemory, 'unavailable browser storage does not reset the in-memory layout after saving');
    assert.match(await page.locator('.layout-error').innerText(), /раскладк|Хранилище/);
    assert.deepEqual(errors, []);
    console.log('PASS: visible Chrome + real HTTP/SQLite; cancel, local Delete, whole-graph save and reload preserve exact automatic/manual/negative coordinates; camera/zoom unchanged; one version; unavailable storage retains in-memory layout. Error/conflict regressions are in draft.cjs.');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
