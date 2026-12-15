const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
if (!process.env.RULE_REVIEW_PLAYWRIGHT) throw new Error('Select the existing local Playwright package using RULE_REVIEW_PLAYWRIGHT.');
const { chromium } = require(process.env.RULE_REVIEW_PLAYWRIGHT);
const { expect } = require(path.join(process.env.RULE_REVIEW_PLAYWRIGHT, 'test'));
function metrics(el) {
  const clips = v => v === 'hidden' || v === 'clip', clipped = [];
  for (const node of el.querySelectorAll('button,label,legend,h2,h3,h4,p,summary,pre,blockquote')) {
    if (!node.getClientRects().length || !node.clientWidth || !node.clientHeight) continue;
    const s = getComputedStyle(node);
    if (clips(s.overflowX) && node.scrollWidth > node.clientWidth + 1 || clips(s.overflowY) && node.scrollHeight > node.clientHeight + 1) clipped.push(node.tagName + ':own');
    const walk = document.createTreeWalker(node, NodeFilter.SHOW_TEXT); let text;
    while ((text = walk.nextNode())) {
      if (!text.textContent.trim() || !text.parentElement.getClientRects().length) continue;
      const range = document.createRange(); range.selectNodeContents(text);
      for (const rect of range.getClientRects()) {
        let scrollY = false;
        for (let parent = text.parentElement; parent; parent = parent.parentElement) {
          const style = getComputedStyle(parent), box = parent.getBoundingClientRect();
          const left = box.left + parent.clientLeft, top = box.top + parent.clientTop;
          if (clips(style.overflowX) && (rect.left < left - 1 || rect.right > left + parent.clientWidth + 1)) clipped.push(node.tagName + ':horizontal');
          if (!scrollY && clips(style.overflowY) && (rect.top < top - 1 || rect.bottom > top + parent.clientHeight + 1)) clipped.push(node.tagName + ':vertical');
          if (style.overflowY === 'auto' || style.overflowY === 'scroll') scrollY = true;
        }
      }
    }
  }
  return { width: innerWidth, body: getComputedStyle(el).fontSize, overflow: document.documentElement.scrollWidth > innerWidth + 1,
    inputs: [...el.querySelectorAll('input,textarea,select')].map(x => getComputedStyle(x).fontSize),
    buttons: [...el.querySelectorAll('button')].map(x => parseFloat(getComputedStyle(x).fontSize)), clipped: [...new Set(clipped)] };
}
(async () => {
  const fixture = JSON.parse(await fs.readFile(process.argv[2], 'utf8'));
  const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  let page; const errors = [], measurements = [];
  try {
    const context = await browser.newContext({ viewport: null }); page = await context.newPage(); page.setDefaultTimeout(30000);
    page.on('pageerror', error => errors.push(error.message));
    page.on('response', r => { if (r.status() >= 500) errors.push(`${r.status()} ${r.url()}`); });
    await page.goto(`${fixture.origin}/projects/${fixture.projectId}/rules`);
    const pane = page.locator('app-rule-collection');
    await pane.getByRole('heading', { name: 'Собрать правила проекта агентом', exact: true }).waitFor();
    await pane.getByLabel('Источники для агента-сборщика, по одному пути на строку').fill('AGENTS.md\nsrc/AGENTS.md');
    await expect(pane.getByRole('button', { name: 'Собрать черновик агентом', exact: true })).toBeDisabled();
    await pane.getByRole('button', { name: 'Прочитать источники для сборщика', exact: true }).click();
    await expect(pane.locator('details').first().locator('pre')).toContainText('Never publish');
    await pane.getByLabel('Модель агента-сборщика', { exact: true }).fill('fixture/collector');
    const selected = await pane.getByLabel('Процесс для сборщика', { exact: true }).inputValue();
    const before = await (await fetch(`${fixture.origin}/api/processes/${selected}`)).json();
    const response = page.waitForResponse(r => r.url().endsWith('/rule-collections') && r.request().method() === 'POST');
    await pane.getByRole('button', { name: 'Собрать черновик агентом', exact: true }).click();
    const queued = await response; assert.equal(queued.status(), 200); const submitted = await queued.json();
    const detail = pane.getByRole('article', { name: 'Черновик правил проекта' });
    await detail.getByRole('heading', { name: 'Черновик собран', exact: true }).waitFor();
    await expect(detail.getByRole('status').filter({ hasText: 'Предложено правил: 3' })).toBeVisible();
    await expect(detail.getByRole('region', { name: 'Кандидат NESTED', exact: true })).toContainText('Область: src');
    await expect(detail.getByRole('region', { name: 'Кандидат UNASSIGNED', exact: true })).toContainText('Не привязано к этапу');
    await expect(detail).toContainText('Возможное совпадение');
    assert.equal(await page.evaluate(() => window.__collectorInjected), undefined, 'Source text is data, never executable HTML');
    const after = await (await fetch(`${fixture.origin}/api/processes/${selected}`)).json(); assert.equal(after.sourceText, before.sourceText);
    const registry = await (await fetch(`${fixture.origin}/api/projects/${fixture.projectId}/rule-review`)).json(); assert.equal(registry.ruleSet, null); assert.equal(registry.policy, null);
    const saved = await (await fetch(`${fixture.origin}/api/projects/${fixture.projectId}/rule-collections/${submitted.id}`)).json(); assert.equal(saved.freshness, 'Current');
    const publishButton = detail.getByRole('button', { name: 'Подтвердить и опубликовать проектные привязки', exact: true });
    await expect(publishButton).toBeDisabled();
    const reason = 'Явно рассмотрел правило и его область действия; подтверждаю применимость только к выбранным этапам проекта.';
    for (const id of ['ROOT', 'NESTED', 'UNASSIGNED']) {
      await detail.getByLabel(`Решение по ${id}`, { exact: true }).selectOption(id === 'UNASSIGNED' ? 'reject' : 'accept');
      await detail.getByLabel(`Основание решения по ${id}`, { exact: true }).fill(reason);
    }
    await expect(publishButton).toBeDisabled(); // The issue still needs its own human decision.
    await detail.getByLabel('Решение по замечанию 1', { exact: true }).selectOption('ResolvedBySelection');
    await detail.getByLabel('Основание по замечанию 1', { exact: true }).fill('Отклонён пересекающийся кандидат UNASSIGNED; это не молчаливое удаление.');
    const rootCandidate = detail.getByRole('region', { name: 'Кандидат ROOT', exact: true });
    await rootCandidate.getByRole('checkbox', { name: saved.stages[0].title, exact: true }).uncheck();
    await rootCandidate.getByRole('checkbox', { name: saved.stages[1].title, exact: true }).check();
    await expect(publishButton).toBeDisabled();
    await rootCandidate.getByLabel(`Основание этапа «${saved.stages[1].title}» для ROOT`, { exact: true }).fill('Человек уточнил этап: проверять перед приёмкой результата.');
    await expect(publishButton).toBeEnabled();

    // An independent approver changes the pointer while this browser holds edited decisions.
    const apiRoot = `${fixture.origin}/api/projects/${fixture.projectId}/rule-collections`;
    const bindingBefore = await (await fetch(`${apiRoot}/bindings/${selected}`)).json();
    const competing = { requestId: crypto.randomUUID(), expectedCollectionRevision: saved.collection.revision, expectedBindingRevision: bindingBefore.revision,
      rules: saved.draft.rules.map(r => ({ ruleId: r.id, accepted: r.id !== 'UNASSIGNED', reason: 'Другая сессия рассмотрела кандидата', stages: r.id === 'UNASSIGNED' ? [] : r.stages })),
      issues: [{ issueIndex: 0, resolution: 'ResolvedBySelection', reason: 'Другая сессия исключила пересечение' }], emptySetApproved: false };
    const competingResponse = await fetch(`${apiRoot}/${submitted.id}/approve`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(competing) });
    assert.equal(competingResponse.status, 200); const competingVersion = await competingResponse.json();
    await expect(detail.getByRole('status').filter({ hasText: 'Другая сессия опубликовала новую версию' })).toBeVisible();
    await expect(publishButton).toBeDisabled();
    await expect(detail.getByLabel('Основание решения по ROOT', { exact: true })).toHaveValue(reason);
    await expect(rootCandidate.getByRole('checkbox', { name: saved.stages[0].title, exact: true })).not.toBeChecked();
    await expect(rootCandidate.getByRole('checkbox', { name: saved.stages[1].title, exact: true })).toBeChecked();
    await detail.getByRole('button', { name: 'Рассмотрел текущую версию, сохранить мои решения для её замены', exact: true }).click();
    const approvalResponse = page.waitForResponse(r => r.url().endsWith(`/${submitted.id}/approve`) && r.request().method() === 'POST');
    await publishButton.click(); const approval = await approvalResponse; assert.equal(approval.status(), 200); const published = await approval.json();
    assert.equal(published.version.number, competingVersion.version.number + 1);
    assert.equal(published.rules.find(r => r.id === 'ROOT').stages[0].stageId, saved.stages[1].id);
    assert.equal(published.approval.rules.find(r => r.ruleId === 'UNASSIGNED').accepted, false);
    const versions = pane.getByRole('region', { name: 'Опубликованные проектные привязки', exact: true });
    await expect(versions).toContainText(`Текущая версия: ${published.version.number}`);
    await expect(detail.getByRole('status').filter({ hasText: `Опубликована версия ${published.version.number}` })).toBeVisible();
    await expect(publishButton).toBeDisabled();
    await versions.getByText('Все сохранённые решения человека', { exact: true }).click();
    await expect(versions).toContainText('UNASSIGNED — Отклонено');
    await versions.getByText('Собственные правила этапов в закреплённой редакции процесса (отдельно от проектных)', { exact: true }).click();
    await expect(versions).toContainText('OWN: Preserve this existing stage obligation.');
    const processAfterApproval = await (await fetch(`${fixture.origin}/api/processes/${selected}`)).json(); assert.equal(processAfterApproval.sourceText, before.sourceText);
    async function measure(label) {
      await pane.getByRole('heading', { name: 'Собрать правила проекта агентом', exact: true }).scrollIntoViewIfNeeded();
      const measured = await pane.evaluate(metrics); measurements.push({ label, ...measured });
      assert.equal(measured.body, '16px'); assert(measured.inputs.every(x => x === '16px')); assert(measured.buttons.every(x => x >= 14));
      assert.equal(measured.overflow, false); assert.deepEqual(measured.clipped, []);
      await page.screenshot({ path: path.join(fixture.root, `collector-${label}.png`), fullPage: true });
      await detail.getByRole('region', { name: 'Кандидат NESTED', exact: true }).scrollIntoViewIfNeeded();
      await page.screenshot({ path: path.join(fixture.root, `collector-result-${label}.png`), fullPage: true });
    }
    await measure('wide');
    const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 460, height: 900 } });
    await expect.poll(() => page.evaluate(() => innerWidth)).toBeLessThan(600); await measure('narrow');
    // Empty accepted set is separate, explicit, and does not erase own stage obligations.
    for (const id of ['ROOT', 'NESTED']) await detail.getByLabel(`Решение по ${id}`, { exact: true }).selectOption('reject');
    await expect(publishButton).toBeDisabled();
    await detail.getByRole('checkbox', { name: 'Явно подтверждаю пустой проектный набор. Собственные правила этапов сохраняются.', exact: true }).check();
    const emptyResponse = page.waitForResponse(r => r.url().endsWith(`/${submitted.id}/approve`) && r.request().method() === 'POST');
    await publishButton.click(); const emptyHttp = await emptyResponse; assert.equal(emptyHttp.status(), 200); const emptyPublished = await emptyHttp.json(); assert.equal(emptyPublished.rules.length, 0);
    await expect(versions).toContainText('Явно подтверждён пустой проектный набор.');
    await versions.getByRole('button', { name: `Просмотреть версию ${published.version.number}`, exact: true }).click();
    await expect(versions.getByRole('heading', { name: `Просмотр версии ${published.version.number}`, exact: true })).toBeVisible();
    assert.equal((await (await fetch(`${apiRoot}/bindings/${selected}`)).json()).current.version.id, emptyPublished.version.id, 'History view must not repoint current');
    await measure('narrow-history');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
    await page.reload(); await page.locator('app-rule-collection').getByRole('heading', { name: 'Черновик собран', exact: true }).waitFor();
    await expect(page.locator('app-rule-collection').getByRole('region', { name: 'Опубликованные проектные привязки', exact: true })).toContainText(`Текущая версия: ${emptyPublished.version.number}`);
    assert.deepEqual(errors, []);
    await fs.writeFile(path.join(fixture.root, 'browser-result.json'), JSON.stringify({ status: 'PASS', collectionId: submitted.id, measurements }, null, 2));
    console.log('PASS visible Google Chrome: collector + explicit candidate/issue decisions; stage edit; polling preserves form and concurrent revision; publication/rejections/empty confirmation/history/reload; own rules and shared process unchanged; escaped source; wide/narrow typography/clipping.');
  } catch (error) {
    if (page) { await page.screenshot({ path: path.join(fixture.root, 'browser-failure.png'), fullPage: true }).catch(() => {});
      await fs.writeFile(path.join(fixture.root, 'browser-failure.json'), JSON.stringify({ errors, alerts: await page.locator('[role=alert]').allTextContents() }, null, 2)); }
    throw error;
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
