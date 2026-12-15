const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const { chromium } = require(process.env.TODOGRAPH_PLAYWRIGHT ?? path.join(require('node:os').homedir(), '.config', 'opencode', 'node_modules', 'playwright'));

(async () => {
  const config = JSON.parse(await fs.readFile(process.argv[2], 'utf8'));
  const url = new URL(config.url), api = url.origin + '/api' + url.pathname;
  const get = async suffix => { const response = await fetch(api + suffix); assert.equal(response.status, 200); return response.json(); };
  const initial = await get('/supplements');
  assert.equal(initial.items.length, 0);
  assert.equal((await get('/observations')).items.length, 0, 'Running baseline has no fabricated conversation');
  const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  let page;
  const errors = [], writes = [], metrics = [];
  try {
    const context = await browser.newContext({ viewport: null }); page = await context.newPage();
    page.on('pageerror', error => errors.push(error.message));
    page.on('request', request => { if (request.url().includes('/api/') && request.method() !== 'GET') writes.push(request.url()); });
    await page.goto(config.url);
    const pane = page.locator('app-task-supplements');
    const input = pane.locator('#coordinator-message'); await input.waitFor();
    await input.fill('Несохранённая мысль во время фонового события');
    assert.equal((await fetch(config.eventUrl, { method: 'POST' })).status, 200);
    const note = pane.locator('.observation').filter({ hasText: 'Требуется ваше решение. Предлагаю проверить результат' });
    await note.waitFor({ timeout: 30000 });
    assert.equal(await note.locator('.input-message,.user-message').count(), 0, 'Observation is not visually attributed to a human');
    assert.equal(await note.locator('.message-heading strong').innerText(), 'Наблюдение координатора');
    assert.match(await note.locator('.delivery').innerText(), /Только предложение/);
    assert.equal(await input.inputValue(), 'Несохранённая мысль во время фонового события');
    assert.equal((await get('/supplements')).items.length, 0, 'Host event creates no fake task message');
    assert.equal(writes.length, 0, 'Rendering an automatic proposal never writes a task action');
    const saved = (await get('/observations')).items;
    assert.equal(saved.length, 1);
    const before = await get('/process-run');
    assert.equal(before.status, 'WaitingForUser');
    assert.equal(before.currentUserPrompt, 'Выберите настоящее решение в адресной форме');
    await page.reload(); await note.waitFor();
    assert.equal(await pane.locator('.observation').count(), 1, 'Reload keeps one persisted proposal');
    const text = 'Обсудим предложенную проверку, но не продолжай этап и не отвечай на вопрос за меня.';
    await input.fill(text); await pane.locator('#task-supplement-form button[type=submit]').click();
    await pane.locator('.exchange').filter({ hasText: text }).filter({ hasText: 'Предложение понял.' }).waitFor({ timeout: 20000 });
    assert.equal(writes.length, 1); assert.ok(writes[0].endsWith('/supplements'));
    const messages = (await get('/supplements')).items;
    assert.equal(messages.length, 1); assert.equal(messages[0].text, text); assert.equal(messages[0].source, 'TaskChat');
    const after = await get('/process-run');
    assert.equal(after.status, before.status); assert.equal(after.pendingInteractionId, before.pendingInteractionId); assert.equal(after.currentUserPrompt, before.currentUserPrompt);
    // Browser-only paging/freshness contract fixtures, separate from the real worker chain above.
    const baseTime = Date.now() + 60000;
    let mocked = Array.from({ length: 41 }, (_, index) => ({ ...saved[0], id: 1000 + index,
      observedAt: new Date(baseTime + index * 1000).toISOString(), reply: `Проверка страницы наблюдений ${index}`, canRetry: false }));
    await page.route('**/observations**', async route => {
      assert.equal(route.request().method(), 'GET', 'Reading history must never issue an automatic retry');
      const before = new URL(route.request().url()).searchParams.get('before');
      const rows = mocked.filter(item => before === null || item.id < Number(before)).sort((a, b) => b.id - a.id);
      return route.fulfill({ contentType: 'application/json', body: JSON.stringify({ items: rows.slice(0, 20), nextCursor: rows.length > 20 ? rows[19].id : null }) });
    });
    await page.reload(); await pane.locator('.observation').filter({ hasText: 'Проверка страницы наблюдений 40' }).waitFor();
    assert.equal(await pane.locator('.observation').count(), 20);
    assert.equal(await pane.locator('.input-message').count(), 0, 'Older input is not displayed across an unloaded observation gap');
    const earlier = pane.getByRole('button', { name: 'Предыдущие сообщения', exact: true });
    await earlier.click(); await pane.locator('[data-observation-id="1001"]').waitFor();
    assert.equal(await pane.locator('.observation').count(), 40);
    await earlier.click(); await pane.locator('[data-observation-id="1000"]').waitFor();
    assert.equal(await pane.locator('.observation').count(), 41);
    assert.equal(await pane.locator('.input-message').count(), 1);
    const orderedIds = await pane.locator('.observation').evaluateAll(rows => rows.map(row => Number(row.dataset.observationId)));
    assert.deepEqual(orderedIds, Array.from({ length: 41 }, (_, i) => 1000 + i));
    mocked.push({ ...saved[0], id: 2000, status: 'Reviewing', reply: null, observedAt: new Date(baseTime + 60000).toISOString() });
    await pane.locator('[data-observation-id="2000"]').waitFor({ timeout: 10000 });
    mocked = mocked.filter(item => item.id !== 2000);
    await pane.locator('[data-observation-id="2000"]').waitFor({ state: 'detached', timeout: 10000 });
    assert.equal(writes.length, 1, 'Pagination and superseding do not fabricate task actions');
    await page.unroute('**/observations**'); await page.reload(); await note.waitFor();
    const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
    for (const size of ['maximized', 500]) {
      if (size === 500) { await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } }); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 500, height: 1000 } }); }
      await pane.scrollIntoViewIfNeeded(); await note.scrollIntoViewIfNeeded();
      const metric = await note.evaluate(e => ({ width: innerWidth, pageWidth: document.documentElement.scrollWidth,
        textSizes: [...e.querySelectorAll('app-markdown p')].map(x => getComputedStyle(x).fontSize),
        latestOverlapsFeed: (() => { const host = e.closest('app-task-supplements'), latest = host.querySelector('.latest');
          return !!latest && latest.getBoundingClientRect().top < host.querySelector('.transcript').getBoundingClientRect().bottom - 1; })(),
        clipped: [...e.querySelectorAll('p,strong,button,time,summary')].filter(x => x.clientWidth && x.scrollWidth > x.clientWidth + 2).map(x => x.tagName) }));
      assert.ok(metric.pageWidth <= metric.width); assert.deepEqual(metric.clipped, []); assert.equal(metric.latestOverlapsFeed, false); assert.ok(metric.textSizes.length && metric.textSizes.every(size => parseFloat(size) >= 16));
      metrics.push(metric); await pane.screenshot({ path: path.join(config.output, `observations-${size}.png`) });
    }
    await page.route('**/observations**', route => route.fulfill({ status: 503, contentType: 'application/json', body: JSON.stringify({ error: 'Наблюдения временно недоступны: проверка отказа API' }) }));
    await pane.locator('.history-error').filter({ hasText: 'Наблюдения временно недоступны' }).waitFor({ timeout: 10000 });
    const outageText = 'Новая мысль при недоступном чтении наблюдений: сохранить реальный вопрос.';
    await input.fill(outageText); await pane.locator('#task-supplement-form button[type=submit]').click();
    await pane.locator('.exchange').filter({ hasText: outageText }).filter({ hasText: 'Предложение понял.' }).waitFor({ timeout: 20000 });
    assert.equal(writes.length, 2); assert.ok(writes.every(url => url.endsWith('/supplements')));
    assert.equal((await get('/supplements')).items.length, 2, 'An observation read outage does not block real task input');
    await page.unroute('**/observations**');
    assert.deepEqual(errors, []);
    await fs.writeFile(path.join(config.output, 'observer-browser-result.json'), JSON.stringify({ passed: true, errors, writes, metrics, observedId: saved[0].id }, null, 2));
    console.log('PASS visible Chrome: real host event -> background observation -> neutral proposal -> reload -> real follow-up with saved proposal context; pending question unchanged, no fabricated input/action, wide/narrow typography.');
  } catch (error) { if (page) await page.screenshot({ path: path.join(config.output, 'observation-failure.png'), fullPage: true }).catch(() => {}); throw error; }
  finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
