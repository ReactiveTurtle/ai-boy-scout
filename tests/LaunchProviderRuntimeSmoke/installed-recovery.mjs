import assert from 'node:assert/strict';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.BOY_SCOUT_UPDATE_SESSION) throw new Error('Use lifecycle then verification locks.');
const [mode, evidence, originalEvidence] = process.argv.slice(2); assert(['--preview', '--publish', '--read'].includes(mode) && evidence);
const base = 'http://127.0.0.1:5207', projectId = '37db93da-0111-4b8f-ba22-db7b003d91bb';
const directory = 'C:\\projects\\service-management\\.worktrees\\feature-TRAVELLINE-34757-edit-weekday-schedule-prices';
const output = resolve(evidence); await mkdir(output);
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/sidebar-concept-browser-82d47/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const errors = [], writes = [];
let layout = null;
try {
  const context = await browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  if (mode === '--read') {
    assert(originalEvidence, 'Read the existing addressed request; pass its original evidence directory.');
    const original = JSON.parse(await readFile(join(originalEvidence, 'result.json'), 'utf8'));
    assert(original.delivery?.id > 0 && original.plan?.attemptId, 'Original request is missing. Never publish another request to work around it.');
    await context.addInitScript(({ projectId, plan, delivery }) => {
      const key = `todograph:launch-question:v1:${projectId}:${plan.attemptId}:result:recovery`;
      if (!localStorage.getItem(key)) localStorage.setItem(key, JSON.stringify({ plan, value: delivery, updatedAt: plan.checkedAt }));
    }, { projectId, plan: original.plan, delivery: original.delivery });
  }
  await context.route('**/*', route => {
    const request = route.request(), url = new URL(request.url());
    if (url.origin !== base) return route.abort();
    if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) {
      writes.push(url.pathname);
      const allowed = url.pathname.endsWith('/decision/request') || mode !== '--preview' && url.pathname.endsWith('/recovery/read') || mode === '--publish' && url.pathname.endsWith('/recovery/request');
      if (!allowed) return route.abort();
    }
    return route.continue();
  });
  const page = await context.newPage(); page.setDefaultTimeout(45000); page.on('pageerror', error => errors.push(error.message));
  await page.goto(`${base}/projects/${projectId}/worktree?${new URLSearchParams({ directory, tab: 'plugin:application-launch:tg-application-launch' })}`, { waitUntil: 'domcontentloaded' });
  const widget = page.locator('tg-application-launch'), section = widget.getByRole('region', { name: 'Восстановление потерянной попытки', exact: true });
  await section.getByRole('button', { name: 'Проверить восстановление', exact: true }).click();
  const element = await widget.elementHandle();
  await page.waitForFunction(node => { const recovery = node.decision?.recovery; return recovery && !recovery.busy && (recovery.plan || recovery.error); }, element);
  let value = await widget.evaluate(node => ({ plan: node.decision.recovery.plan, delivery: node.decision.recovery.value, error: node.decision.recovery.error }));
  await writeFile(join(output, 'preview.json'), JSON.stringify(value, null, 2), { flag: 'wx' });
  if (mode === '--publish' && value.plan?.canClose) {
    await section.getByRole('button', { name: 'Отправить запрос восстановления', exact: true }).click();
    await page.waitForFunction(node => !node.decision.recovery.busy, element);
    value = await widget.evaluate(node => ({ plan: node.decision.recovery.plan, delivery: node.decision.recovery.value, error: node.decision.recovery.error }));
  }
  if (mode === '--read') {
    assert(value.plan?.canClose && value.delivery?.id > 0, 'Original evidence changed or is unavailable. Preserve the original request for an addressed decision.');
    await section.getByRole('button', { name: 'Перечитать решение', exact: true }).click();
    await page.waitForFunction(node => !node.decision.recovery.busy, element);
    value = await widget.evaluate(node => ({ plan: node.decision.recovery.plan, delivery: node.decision.recovery.value, error: node.decision.recovery.error }));
    assert(!value.error, value.error);
    assert.equal(await section.locator('.recovery-facts dt').count(), 4);
    assert.equal(await section.locator('.recovery-agreement p').innerText(), value.plan.agreement);
    const target = section.getByRole('button', { name: 'Перечитать решение', exact: true });
    await target.focus(); await page.keyboard.press('Tab'); await page.keyboard.press('Shift+Tab');
    layout = await target.evaluate(node => ({ focusVisible: node.matches(':focus-visible'), outline: getComputedStyle(node).outlineStyle }));
    assert(layout.focusVisible && layout.outline !== 'none', 'Keyboard focus must be visible.');
    layout.sizes = await section.evaluate(node => ({ root: parseFloat(getComputedStyle(document.documentElement).fontSize),
      body: parseFloat(getComputedStyle(node.querySelector('.recovery-evidence p')).fontSize),
      value: parseFloat(getComputedStyle(node.querySelector('dd')).fontSize), label: parseFloat(getComputedStyle(node.querySelector('dt')).fontSize) }));
    assert.equal(layout.sizes.body, layout.sizes.root); assert.equal(layout.sizes.value, layout.sizes.root); assert.equal(layout.sizes.label, layout.sizes.root * .875);
  }
  await section.evaluate(node => node.scrollIntoView({ block: 'start' })); await page.screenshot({ path: join(output, 'recovery-wide.png'), fullPage: true });
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } }); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 950 } });
  await page.waitForFunction(() => innerWidth < 700); await section.evaluate(node => node.scrollIntoView({ block: 'start' }));
  await page.screenshot({ path: join(output, 'recovery-narrow.png'), fullPage: true });
  if (value.plan?.canClose) {
    await section.getByRole('button', { name: 'Завершить эту попытку', exact: true }).scrollIntoViewIfNeeded();
    await page.screenshot({ path: join(output, 'recovery-narrow-actions.png'), fullPage: true });
  }
  assert.equal(await widget.evaluate(node => node.scrollWidth > node.clientWidth + 1), false);
  assert.deepEqual(errors, []); assert(!writes.some(path => /\/(start|stop|answer|complete)$/.test(path)));
  await writeFile(join(output, 'result.json'), JSON.stringify({ ...value, passed: true, publishedRecoveryRequest: mode === '--publish' && !!value.delivery?.id, humanReplySent: false, attemptCompleted: false, profileApplied: false, layout, errors, writes }, null, 2), { flag: 'wx' });
  console.log(JSON.stringify({ evidence: output, canClose: value.plan?.canClose, requestId: value.delivery?.id, state: value.delivery?.state, error: value.error }));
} finally { await browser.close(); }
