// GET-only UI check against the installed app. Never start, pause, resume or otherwise alter a real analysis.
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const { chromium } = require(process.env.TODOGRAPH_PLAYWRIGHT ?? path.join(process.env.USERPROFILE, '.config/opencode/node_modules/playwright'));

(async () => {
  if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
  const [taskUrl, output] = process.argv.slice(2);
  if (!taskUrl || !output) throw new Error('conclusions-installed.cjs <task-url> <output-directory>');
  await fs.mkdir(output, { recursive: true });
  const url = new URL(taskUrl), api = url.origin + '/api' + url.pathname;
  const before = await (await fetch(api + '/analyses')).json();
  const selected = before.items.find(row => row.activeTaskId) ?? before.items[0];
  assert.ok(selected?.cumulative, 'An existing cumulative analysis is needed for the read-only installed check.');
  const detail = await (await fetch(api + '/analyses/' + selected.id)).json();
  const expectedGroups = new Set(detail.gaps.map(gap => JSON.stringify([gap.status, gap.reason]))).size;
  const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  const writes = [], errors = [], metrics = [];
  let page;
  try {
    const context = await browser.newContext({ viewport: null });
    page = await context.newPage(); page.setDefaultTimeout(20000);
    await page.route('**/api/**', route => {
      if (!['GET', 'HEAD'].includes(route.request().method())) { writes.push({ method: route.request().method(), url: route.request().url() }); return route.abort(); }
      return route.continue();
    });
    page.on('pageerror', error => errors.push(error.message));
    await page.goto(taskUrl); await page.getByRole('tab', { name: 'Анализ', exact: true }).click();
    const pane = page.locator('app-task-analysis');
    await pane.getByRole('heading', { name: `Анализ #${selected.id}`, exact: true }).waitFor();
    await pane.getByText('До завершения анализа', { exact: true }).waitFor();
    if (detail.canOptimize) await pane.getByRole('button', { name: 'Продолжить новым алгоритмом', exact: true }).waitFor();
    assert.equal(await pane.getByRole('button', { name: 'История и отчёты анализов' }).getAttribute('aria-expanded'), 'false');
    const notesTab = pane.getByRole('tab', { name: /^Выводы/ });
    assert.equal(await notesTab.getAttribute('aria-selected'), 'true');
    await pane.locator('.conclusion').first().waitFor();
    await page.waitForFunction(() => !document.querySelector('app-task-analysis .notes-heading .hint')?.textContent.includes('Загружено'));
    await pane.locator('.conclusion').first().getByRole('button').click();
    const openedId = await pane.locator('.conclusion').first().getByRole('button').getAttribute('aria-controls');
    await pane.getByRole('tab', { name: 'Итоговый отчёт', exact: true }).click();
    assert.equal(await pane.getByRole('heading', { name: 'Черновик накопительного анализа', exact: true }).count(), 0);
    await pane.getByRole('tab', { name: /^Материалы/ }).click();
    await pane.getByRole('heading', { name: 'Материалы и полнота разбора', exact: true }).waitFor();
    if (expectedGroups) await page.waitForFunction(count => document.querySelectorAll('app-task-analysis .gaps > li').length === count, expectedGroups);
    const groups = await pane.locator('.gaps > li').count();
    assert.equal(groups, expectedGroups, 'Repeated source limitations are grouped without dropping their original sources');
    await notesTab.click();
    assert.equal(await pane.locator(`[aria-controls="${openedId}"]`).getAttribute('aria-expanded'), 'true');
    const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
    for (const size of ['maximized', 500]) {
      if (size === 500) {
        await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
        await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 500, height: 1000 } });
      }
      await pane.locator('.detail-heading').scrollIntoViewIfNeeded();
      const measured = await pane.evaluate(e => ({ width: innerWidth, pageWidth: document.documentElement.scrollWidth,
        clipped: [...e.querySelectorAll('h2,h3,h4,p,button,summary')].filter(x => x.clientWidth && x.scrollWidth > x.clientWidth + 2).map(x => x.tagName),
        buttons: [...e.querySelectorAll('button')].filter(x => x.clientWidth).map(x => getComputedStyle(x).fontSize),
        body: [...e.querySelectorAll('.reading-progress,app-markdown p,.note-preview')].filter(x => x.clientWidth).map(x => getComputedStyle(x).fontSize) }));
      metrics.push(measured); assert.ok(measured.width >= measured.pageWidth); assert.deepEqual(measured.clipped, []);
      assert.ok(measured.buttons.every(x => parseFloat(x) >= 14)); assert.ok(measured.body.every(x => x === '16px'));
      await page.screenshot({ path: path.join(output, `installed-conclusions-${size}.png`) });
      await notesTab.evaluate(element => element.scrollIntoView({ block: 'start' }));
      await page.screenshot({ path: path.join(output, `installed-notes-${size}.png`) });
    }
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
    const after = await (await fetch(api + '/analyses')).json();
    assert.deepEqual(after.items.map(x => x.id), before.items.map(x => x.id), 'Viewing creates no analyses');
    assert.deepEqual(writes, []); assert.deepEqual(errors, []);
    const result = { status: 'PASS', analysisId: selected.id, groupedSourceLimits: groups, writes, errors, metrics,
      limitation: 'Read-only installed UI; native/model execution is not started or controlled by this check.' };
    await fs.writeFile(path.join(output, 'conclusions-installed-result.json'), JSON.stringify(result, null, 2));
    console.log(JSON.stringify({ status: result.status, analysisId: selected.id, groupedSourceLimits: groups,
      writes: writes.length, errors, widths: metrics.map(metric => metric.width) }, null, 2));
  } catch (error) {
    if (page) { await fs.writeFile(path.join(output, 'failure.txt'), `${error.stack}\n${await page.locator('body').innerText()}`); await page.screenshot({ path: path.join(output, 'failure.png') }); }
    throw error;
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
