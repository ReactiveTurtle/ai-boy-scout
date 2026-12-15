const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const playwrightModule = process.env.RULE_REVIEW_PLAYWRIGHT;
if (!playwrightModule) throw new Error('Set RULE_REVIEW_PLAYWRIGHT to the existing local playwright package directory.');
const { chromium } = require(playwrightModule);
const { expect } = require(path.join(playwrightModule, 'test'));
// Overflow outside a line box is not clipping when it remains visible. Check the
// actual clipping axes, including ancestors; vertically scrollable content is reachable.
function layoutMetrics(el) {
  const clips = value => value === 'hidden' || value === 'clip';
  const clipped = [];
  for (const x of el.querySelectorAll('button, label, legend, h1, h2, h3, p, li, summary, pre')) {
    if (!x.getClientRects().length || !x.clientWidth || !x.clientHeight) continue;
    const style = getComputedStyle(x);
    if (clips(style.overflowX) && x.scrollWidth > x.clientWidth + 1 || clips(style.overflowY) && x.scrollHeight > x.clientHeight + 1)
      clipped.push(`${x.tagName}: own overflow`);
    const walker = document.createTreeWalker(x, NodeFilter.SHOW_TEXT); let text;
    while ((text = walker.nextNode())) {
      if (!text.textContent.trim() || !text.parentElement.getClientRects().length) continue;
      const range = document.createRange(); range.selectNodeContents(text);
      for (const rect of range.getClientRects()) {
        let scrollY = false;
        for (let parent = text.parentElement; parent; parent = parent.parentElement) {
          const s = getComputedStyle(parent), r = parent.getBoundingClientRect();
          const left = r.left + parent.clientLeft, top = r.top + parent.clientTop;
          if (clips(s.overflowX) && (rect.left < left - 1 || rect.right > left + parent.clientWidth + 1))
            clipped.push(`${x.tagName}: horizontal ancestor ${parent.tagName}.${parent.className}`);
          if (!scrollY && clips(s.overflowY) && (rect.top < top - 1 || rect.bottom > top + parent.clientHeight + 1))
            clipped.push(`${x.tagName}: vertical ancestor ${parent.tagName}.${parent.className}`);
          if (s.overflowY === 'auto' || s.overflowY === 'scroll') scrollY = true;
        }
      }
    }
  }
  return { label: '', width: innerWidth, overflow: document.documentElement.scrollWidth > innerWidth + 1,
    body: getComputedStyle(el).fontSize, inputs: [...el.querySelectorAll('input, textarea, select')].map(x => getComputedStyle(x).fontSize),
    buttons: [...el.querySelectorAll('button')].map(x => parseFloat(getComputedStyle(x).fontSize)), clipped: [...new Set(clipped)] };
}
(async () => {
  const f = JSON.parse(await fs.readFile(process.argv[2], 'utf8'));
  const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  const errors = [], metrics = [], failures = []; let page; let clippingCalibrated = false;
  try {
    const context = await browser.newContext({ viewport: null }); page = await context.newPage(); page.setDefaultTimeout(20000);
    page.on('pageerror', e => errors.push(e.message)); page.on('response', r => { if (r.status() >= 500) errors.push(`${r.status()} ${r.url()}`); });
    page.on('response', async r => { if (r.status() >= 400) failures.push({ url: r.url(), status: r.status(), request: r.request().postDataJSON(), body: await r.text().catch(() => '') }); });
    const taskUrl = `${f.origin}/projects/${f.projectId}/tasks/${f.taskId}/rule-review`;
    if (f.phase === 'pending') {
      await page.goto(`${f.origin}/projects/${f.projectId}/rules`);
      await page.getByRole('heading', { name: 'Утверждённый реестр проекта' }).waitFor();
      await page.getByRole('button', { name: 'Прочитать редакции источников' }).click();
      await page.locator('summary').filter({ hasText: 'AGENTS.md' }).waitFor();
      await expect(page.getByRole('button', { name: 'Утвердить новую версию правил' })).toBeDisabled();
      await page.getByRole('button', { name: 'Добавить правило', exact: true }).click();
      await expect(page.locator('fieldset')).toHaveCount(3);
      const rule = page.locator('fieldset').last();
      await rule.getByLabel('Постоянный ID').fill('LONG-RU');
      await rule.getByLabel('Что и как проверять').fill('Проверять длинные русские подписи, сохранение результата и отсутствие наложений элементов интерфейса. <script>window.__ruleInjected=1</script>');
      await rule.getByLabel('Точная цитата').fill('Rule A.');
      await page.getByLabel('Я прочитал показанные редакции', { exact: false }).check();
      await page.getByRole('button', { name: 'Утвердить новую версию правил' }).click();
      await page.getByRole('status').filter({ hasText: 'Утверждена версия правил 2' }).waitFor();
      await page.getByLabel('Включать обязательное ревью для новых задач проекта').uncheck();
      await page.getByRole('button', { name: 'Сохранить политику будущих задач' }).click();
      await page.getByRole('status').filter({ hasText: 'Политика сохранена' }).waitFor();
      const state = await (await fetch(`${f.origin}/api/projects/${f.projectId}/tasks/${f.taskId}/rule-review`)).json();
      assert.equal(state.required, true, 'Disabling future policy does not disable active obligation');
      assert.equal(state.generations[0].attempts.length, 2, 'New rule version does not rewrite active plan');
      assert.equal(await page.evaluate(() => window.__ruleInjected), undefined);
      await measure('project-wide');
      const projectCdp = await context.newCDPSession(page); const projectWindow = await projectCdp.send('Browser.getWindowForTarget');
      await projectCdp.send('Browser.setWindowBounds', { windowId: projectWindow.windowId, bounds: { windowState: 'normal' } });
      await projectCdp.send('Browser.setWindowBounds', { windowId: projectWindow.windowId, bounds: { width: 460, height: 900 } });
      await expect.poll(() => page.evaluate(() => innerWidth)).toBeLessThan(600); await measure('project-narrow');
      await projectCdp.send('Browser.setWindowBounds', { windowId: projectWindow.windowId, bounds: { windowState: 'maximized' } });
      await expect.poll(() => page.evaluate(() => innerWidth)).toBeGreaterThan(1000);
      await page.goto(taskUrl); await page.getByRole('heading', { name: 'Продвижение заблокировано', exact: true }).waitFor();
      await expect(page.getByRole('status').filter({ hasText: 'Получено результатов: 0 из 2' })).toBeVisible();
    } else {
      await page.goto(taskUrl); const current = page.getByRole('region', { name: 'Поколение 2', exact: true });
      // Sections with aria-label have the implicit region role; no synthetic selectors or mocked UI.
      await current.getByRole('button', { name: 'Подтвердить неприменимость этого правила' }).first().waitFor();
      await page.getByLabel('Основание решения или согласованная доработка').fill('Пользователь проверил точную редакцию источника и область действия: неприменимость подтверждена отдельно для каждого правила.');
      for (let i = 0; i < 2; i++) {
        const saved = page.waitForResponse(r => r.url().endsWith('/decisions') && r.request().method() === 'POST');
        await current.getByRole('button', { name: 'Подтвердить неприменимость этого правила' }).nth(i).click();
        assert.equal((await saved).status(), 204);
        await expect(current.locator('p.notice')).toHaveCount(i + 1);
      }
      await page.getByRole('heading', { name: 'Обязательные проверки завершены', exact: true }).waitFor();
      await current.getByRole('button', { name: /^after\/code\.cs/ }).first().click();
      await page.getByRole('heading', { name: 'Материал проверенного снимка' }).waitFor();
      await expect(page.getByRole('region', { name: 'Закреплённое свидетельство' }).locator('pre')).toContainText('altered after review');
    }
    async function measure(label) {
      if (!clippingCalibrated) {
        await page.evaluate(() => {
          const fixture = document.createElement('div'); fixture.id = 'clipping-calibration';
          fixture.style.cssText = 'position:fixed;top:10px;left:10px;width:200px;height:200px;z-index:99999;background:white';
          for (const mode of ['visible', 'hidden', 'ancestor']) {
            const root = document.createElement('div'); root.dataset.mode = mode; root.style.cssText = 'width:180px;height:50px';
            const wrapper = document.createElement('div'); wrapper.style.cssText = `height:8px;overflow:${mode === 'ancestor' ? 'hidden' : 'visible'}`;
            const text = document.createElement('p'); text.textContent = 'Проверка текста';
            text.style.cssText = `margin:0;height:8px;line-height:24px;font-size:16px;overflow:${mode === 'hidden' ? 'hidden' : 'visible'}`;
            wrapper.append(text); root.append(wrapper); fixture.append(root);
          }
          document.body.append(fixture);
        });
        try {
          assert.deepEqual((await page.locator('#clipping-calibration [data-mode=visible]').evaluate(layoutMetrics)).clipped, [], 'Visible overflow is not clipped');
          for (const mode of ['hidden', 'ancestor']) assert((await page.locator(`#clipping-calibration [data-mode=${mode}]`).evaluate(layoutMetrics)).clipped.length > 0, `Detect real ${mode} clipping`);
          clippingCalibrated = true;
        } finally { await page.locator('#clipping-calibration').evaluate(el => el.remove()); }
      }
      await page.locator('app-rule-review-page h1').scrollIntoViewIfNeeded();
      const heading = await page.locator('app-rule-review-page h1').evaluate(el => {
        const geometry = x => { const s = getComputedStyle(x), r = x.getBoundingClientRect(); return { tag: x.tagName, class: x.className, overflowX: s.overflowX, overflowY: s.overflowY, lineHeight: s.lineHeight, height: r.height, top: r.top, bottom: r.bottom, clientHeight: x.clientHeight, scrollHeight: x.scrollHeight }; };
        const ancestors = []; for (let x = el; x; x = x.parentElement) ancestors.push(geometry(x));
        return ancestors;
      });
      await fs.writeFile(path.join(f.root, `${f.phase}-${label}-heading.json`), JSON.stringify(heading, null, 2));
      await page.screenshot({ path: path.join(f.root, `${f.phase}-${label}.png`), fullPage: true });
      const m = await page.locator('app-rule-review-page').evaluate(layoutMetrics);
      m.label = label; metrics.push(m); assert.equal(m.overflow, false, `${label}: no horizontal overflow`);
      assert.equal(m.body, '16px'); assert(m.inputs.every(x => x === '16px')); assert(m.buttons.every(x => x >= 14));
      assert.deepEqual(m.clipped, [], `${label}: no clipped text`);
      await page.screenshot({ path: path.join(f.root, `${f.phase}-${label}.png`), fullPage: true });
    }
    await measure('wide');
    const cdp = await context.newCDPSession(page); const { windowId } = await cdp.send('Browser.getWindowForTarget');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 460, height: 900 } });
    await expect.poll(() => page.evaluate(() => innerWidth)).toBeLessThan(600); await measure('narrow');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
    assert.deepEqual(errors, []); await fs.writeFile(path.join(f.root, `${f.phase}-browser-result.json`), JSON.stringify({ status: 'PASS', metrics }, null, 2));
    console.log(`PASS visible Chrome ${f.phase}: production UI/API, wide/narrow native windows, typography, no overflow or script execution.`);
  } catch (error) {
    if (page) {
      await page.screenshot({ path: path.join(f.root, `${f.phase}-failure.png`), fullPage: true }).catch(() => {});
      await fs.writeFile(path.join(f.root, `${f.phase}-failure.json`), JSON.stringify({ failures, errors, alerts: await page.locator('[role=alert]').allTextContents() }, null, 2));
      console.error(JSON.stringify(failures), await page.locator('[role=alert]').allTextContents());
    }
    throw error;
  } finally { await browser.close(); }
})().catch(e => { console.error(e); process.exitCode = 1; });
