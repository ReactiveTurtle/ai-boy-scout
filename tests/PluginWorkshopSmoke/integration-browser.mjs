import assert from 'node:assert/strict';
import { writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [base, projectId, chatId, writeId, output] = process.argv.slice(2);
const api = `${base}/api/workshop/projects/${projectId}/chats/${chatId}/integrations/${writeId}`;
if (!process.env.PLAYWRIGHT_MODULE) throw new Error('Set PLAYWRIGHT_MODULE to an existing approved Playwright index.mjs. No automatic dependency/browser installation.');
const { chromium } = await import(pathToFileURL(resolve(process.env.PLAYWRIGHT_MODULE)));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const errors = [], writes = [], checks = [];
try {
  const context = await browser.newContext({ viewport: null }); const page = await context.newPage(); page.setDefaultTimeout(30000);
  await context.addInitScript(({ projectId, chatId }) => { sessionStorage.setItem('todograph:workshop:owner', projectId); sessionStorage.setItem(`todograph:plugin-workshop:v1:${projectId}:selected`, chatId); }, { projectId, chatId });
  context.on('pageerror', error => errors.push(error.message));
  context.on('request', request => { if (request.url() === api && request.method() === 'POST') writes.push(request.postDataJSON()); });
  await context.route('**/*', route => new URL(route.request().url()).origin === base ? route.continue() : route.abort());
  const gate = Promise.withResolvers(), started = Promise.withResolvers(), initialContinued = Promise.withResolvers();
  const delay = async route => { if (route.request().method() === 'GET') { started.resolve(); await gate.promise; } await route.continue(); initialContinued.resolve(); };
  await page.route(api, delay);
  await page.goto(base + '/workshop');
  const card = page.getByRole('region', { name: 'Включение source-проекта в сборку', exact: true });
  async function showCard() {
    await card.evaluate(node => {
      node.closest('.chat-panel')?.scrollIntoView({ block: 'start' });
      // Wide uses chat-body, narrow uses transcript. Scroll the actual clipping
      // owner, not an inert child whose scrollTop cannot move the viewport.
      for (let area = node.parentElement; area; area = area.parentElement) {
        if (['auto', 'scroll'].includes(getComputedStyle(area).overflowY) && area.scrollHeight > area.clientHeight + 1) {
          area.scrollTop += node.getBoundingClientRect().top - area.getBoundingClientRect().top - 12;
          break;
        }
      }
    });
  }
  await card.waitFor(); await started.promise;
  await card.getByRole('status', { name: 'Чтение адресного запроса интеграции', exact: true }).waitFor();
  assert((await card.innerText()).includes('Завершить частичную source-интеграцию'), 'Full repair request is visible before its addressed GET finishes');
  assert.equal(await card.locator('details,summary').count(), 0, 'Request/actions are not hidden in disclosures');
  const draft = page.getByRole('textbox', { name: 'Сообщение мастерской', exact: true });
  await draft.fill('Следующий черновик сохраняется при ожидании, ошибке и восстановлении.');
  gate.resolve(); await initialContinued.promise; await page.unroute(api, delay);
  await card.getByRole('button', { name: 'Разрешить восстановление', exact: true }).waitFor();
  const initialPlan = await (await fetch(api)).json();
  async function verifyPresentation() {
    assert.deepEqual(await card.getByRole('list', { name: 'Файлы согласованного плана', exact: true }).locator('code').allTextContents(), initialPlan.report.files);
    const preserved = await card.locator('.integration-intent').evaluate(node => [...node.children].map(child => child.tagName === 'UL' ? [...child.querySelectorAll('code')].map(code => '• ' + code.textContent).join('\n') : child.textContent).join('\n'));
    assert.equal(preserved, initialPlan.report.repairMessage || initialPlan.report.requestMessage, 'Formatting preserves every original request line, consequences and exact fingerprint');
    assert.equal(await card.locator('.integration-heading [role="status"]').evaluate(node => getComputedStyle(node).borderTopStyle), 'solid');
    assert((await card.locator('.integration-meta').innerText()).includes('№' + initialPlan.report.inboxRequestId));
    assert((await card.locator('.integration-meta').innerText()).includes('№' + initialPlan.report.repairRequestId));
  }
  await verifyPresentation();
  await showCard();
  await page.screenshot({ path: join(output, 'integration-repair-wide.png'), fullPage: true });
  const time = card.locator('.updated-at time'); const beforeTime = await time.getAttribute('datetime'); assert(beforeTime);
  const refreshGate = Promise.withResolvers(), refreshStarted = Promise.withResolvers(), refreshContinued = Promise.withResolvers();
  const refreshDelay = async route => { if (route.request().method() === 'GET') { refreshStarted.resolve(); await refreshGate.promise; } await route.continue(); refreshContinued.resolve(); };
  await page.route(api, refreshDelay);
  await card.getByRole('button', { name: 'Сверить состояние обращения', exact: true }).click(); await refreshStarted.promise;
  assert.equal(await card.getByRole('button', { name: 'Разрешить восстановление', exact: true }).isEnabled(), true, 'A read-only background refresh must not disable ready local decisions');
  assert.equal(await card.getByRole('button', { name: 'Сверить состояние обращения', exact: true }).isEnabled(), true, 'Background refresh preserves keyboard focus on the existing control');
  assert.equal(await time.getAttribute('datetime'), beforeTime, 'Starting refresh must not change the successful source timestamp');
  assert.equal(await card.getByRole('status', { name: 'Чтение адресного запроса интеграции', exact: true }).count(), 0, 'Background refresh preserves content without a primary spinner');
  assert.equal(await draft.inputValue(), 'Следующий черновик сохраняется при ожидании, ошибке и восстановлении.');
  refreshGate.resolve(); await refreshContinued.promise; await page.unroute(api, refreshDelay);
  await page.waitForFunction(before => document.querySelector('.integration .updated-at time')?.getAttribute('datetime') !== before, beforeTime);
  let failureStartedTime;
  const fail = async route => {
    if (route.request().method() === 'GET') {
      failureStartedTime = await time.getAttribute('datetime');
      await route.fulfill({ status: 503, json: { error: 'Контрольный сбой AInbox: восстановите подключение.' } });
    } else await route.continue();
  };
  await page.route(api, fail);
  await card.getByRole('button', { name: 'Сверить состояние обращения', exact: true }).click();
  await card.getByRole('alert').filter({ hasText: 'Контрольный сбой AInbox' }).waitFor();
  assert.equal(await time.getAttribute('datetime'), failureStartedTime, 'Failure cannot mark stale source data as fresh');
  assert.equal(await card.getByRole('button', { name: 'Разрешить восстановление', exact: true }).isDisabled(), true);
  assert.equal(await draft.inputValue(), 'Следующий черновик сохраняется при ожидании, ошибке и восстановлении.');
  await page.screenshot({ path: join(output, 'integration-recovery-error-wide.png'), fullPage: true });
  await page.unroute(api, fail);
  await card.getByRole('button', { name: 'Сверить состояние обращения', exact: true }).click();
  await page.waitForFunction(() => !document.querySelector('.integration .error'));
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 1000 } });
  await page.waitForFunction(() => innerWidth < 650);
  await showCard();
  assert(await card.getByRole('button', { name: 'Разрешить восстановление', exact: true }).isVisible());
  await verifyPresentation();
  await page.screenshot({ path: join(output, 'integration-repair-narrow.png'), fullPage: true });
  await card.getByRole('button', { name: 'Разрешить восстановление', exact: true }).scrollIntoViewIfNeeded();
  await page.screenshot({ path: join(output, 'integration-actions-narrow.png'), fullPage: true });
  await card.getByRole('list', { name: 'Файлы согласованного плана', exact: true }).scrollIntoViewIfNeeded();
  await page.screenshot({ path: join(output, 'integration-files-narrow.png'), fullPage: true });
  const sizes = await card.evaluate(node => ({ overflow: node.scrollWidth > node.clientWidth + 1, body: Number.parseFloat(getComputedStyle(node.querySelector('.integration-intent')).fontSize), code: Number.parseFloat(getComputedStyle(node.querySelector('.integration-intent code')).fontSize), button: Number.parseFloat(getComputedStyle(node.querySelector('button')).fontSize), pageOverflow: document.documentElement.scrollWidth > innerWidth + 1 }));
  assert.deepEqual(sizes, { overflow: false, body: 16, code: 14, button: 14, pageOverflow: false });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  let lost = false;
  const loseReply = async route => {
    if (!lost && route.request().method() === 'POST' && route.request().postDataJSON()?.action === 'agree') {
      lost = true; const response = await route.fetch(); assert.equal(response.status(), 200); await route.abort('failed');
    } else await route.continue();
  };
  await page.route(api, loseReply);
  await card.getByRole('button', { name: 'Разрешить восстановление', exact: true }).click();
  await card.getByRole('alert').filter({ hasText: 'Исход не подтверждён' }).waitFor();
  assert.equal(writes.filter(item => item.action === 'agree').length, 1);
  await page.reload();
  await card.getByRole('button', { name: 'Завершить восстановление', exact: true }).waitFor();
  assert.equal(writes.filter(item => item.action === 'agree').length, 1, 'Reload/GET reconciliation must not send another answer');
  assert.equal(await draft.inputValue(), 'Следующий черновик сохраняется при ожидании, ошибке и восстановлении.');
  const lateGate = Promise.withResolvers(), lateStarted = Promise.withResolvers(), lateContinued = Promise.withResolvers();
  const lateRead = async route => {
    if (route.request().method() === 'GET') {
      const response = await route.fetch(); lateStarted.resolve(); await lateGate.promise;
      await route.fulfill({ response }); lateContinued.resolve();
    } else await route.continue();
  };
  await page.route(api, lateRead);
  await card.getByRole('button', { name: 'Сверить состояние обращения', exact: true }).click(); await lateStarted.promise;
  await card.getByRole('button', { name: 'Завершить восстановление', exact: true }).click();
  // The mutation's HTTP acknowledgement reads through the server, not this
  // browser route, so the old GET can remain delayed until completion is shown.
  await card.getByRole('status', { name: 'Проект включён в сборку', exact: true }).waitFor();
  lateGate.resolve(); await lateContinued.promise; await page.unroute(api, lateRead);
  await card.getByRole('status', { name: 'Проект включён в сборку', exact: true }).waitFor();
  assert.equal(writes.filter(item => item.action === 'repair').length, 1);
  const refresh = card.getByRole('button', { name: 'Сверить состояние обращения', exact: true });
  await page.waitForFunction(() => !document.querySelector('.integration button')?.disabled);
  await refresh.focus(); await page.keyboard.press('Tab'); await page.keyboard.press('Shift+Tab');
  assert.equal(await refresh.evaluate(node => document.activeElement === node && node.matches(':focus-visible')), true, 'Real keyboard navigation must return visible focus to the source action');
  assert.equal(await refresh.evaluate(node => getComputedStyle(node).outlineStyle), 'solid', 'Keyboard focus remains visible');
  await showCard();
  await page.screenshot({ path: join(output, 'integration-completed-wide.png'), fullPage: true });
  await card.screenshot({ path: join(output, 'integration-completed-card.png') });
  assert.deepEqual(errors, []);
  checks.push('primary local loader and ready independent composer', 'background/source freshness and error recovery', 'wide/narrow/long Russian data and typography', 'exact old-turn inline reply, lost ack, reload/GET without replay', 'separate repair consent and actual host completion', 'visible focus, no disclosures or external requests');
  checks.push('approved concept polish: status badge, compact addressed metadata, exact request text preserved around semantic code file list');
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, visibleChrome: true, viewport: null, writes, errors, checks, limits: ['Owned HTTP/AInbox fixture and constructor-only runner admission', 'Not live Telegram/native model or installed application'] }, null, 2));
} catch (error) {
  for (const page of browser.contexts().flatMap(context => context.pages())) await page.screenshot({ path: join(output, 'failure.png'), fullPage: true }).catch(() => {});
  throw error;
} finally { await browser.close(); }
