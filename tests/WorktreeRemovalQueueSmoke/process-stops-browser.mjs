import assert from 'node:assert/strict';
import { writeFile } from 'node:fs/promises';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [base, projectId, output, directory, jobId, pid] = process.argv.slice(2);
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(45000);
const errors = [], writes = [], geometry = [];
page.on('pageerror', error => errors.push(error.message));
await context.route('**/*', route => {
  const request = route.request(), url = new URL(request.url());
  if (url.origin !== new URL(base).origin) return route.abort();
  if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) writes.push({ path: url.pathname, body: request.postDataJSON() });
  return route.continue();
});
const exact = value => new RegExp('^' + value.replace(/[.*+?^${}()|[\]\\]/g, '\\$&') + '$');
const row = page.locator('.worktree-card').filter({ has: page.locator('.worktree-path').filter({ hasText: exact(directory) }) }).first();
const widget = row.locator('tg-worktree-remove'), users = widget.locator('tg-worktree-directory-users');
const control = users.locator(`li[data-pid="${pid}"] tg-worktree-process-stop`);
async function open() { if (!await row.locator('.row-menu').evaluate(menu => menu.matches(':popover-open'))) await row.locator('.row-menu-trigger').click(); }
async function fixture(path) { const response = await fetch(base + '/fixture/inbox/' + path, { method: 'POST' }); assert(response.ok); }
async function snapshot(name) {
  await open(); await control.scrollIntoViewIfNeeded();
  const result = await control.evaluate(element => {
    const root = element.shadowRoot, menu = element.getRootNode().host.getRootNode().host.closest('.row-menu'), rect = menu.getBoundingClientRect();
    return { width: innerWidth, inside: rect.left >= -1 && rect.right <= innerWidth + 1 && rect.top >= -1 && rect.bottom <= innerHeight + 1,
      overflow: root.querySelector('section')?.scrollWidth > root.querySelector('section')?.clientWidth + 2,
      body: [...root.querySelectorAll('.process-stop > p:not(.hint):not(.path)')].map(node => parseFloat(getComputedStyle(node).fontSize) / parseFloat(getComputedStyle(document.documentElement).fontSize)),
      buttons: [...root.querySelectorAll('button')].map(button => ({ text: button.textContent, size: parseFloat(getComputedStyle(button).fontSize), clipped: button.scrollWidth > button.clientWidth + 2 })) };
  });
  assert(result.inside && !result.overflow && result.body.every(ratio => ratio >= 1) && result.buttons.every(button => button.size >= 14 && !button.clipped), JSON.stringify(result));
  geometry.push({ name, ...result }); await page.screenshot({ path: resolve(output, name + '.png'), fullPage: true });
}
try {
  await page.goto(`${base}/projects/${projectId}`); await open();
  await control.getByRole('button', { name: 'Остановить', exact: true }).waitFor();
  assert.equal(await users.locator('.directory-diagnostic tg-worktree-process-stop').count(), 0, 'Diagnostic host must not get stop controls');
  await fixture('hold/true'); await control.getByRole('button', { name: 'Остановить', exact: true }).click();
  await control.getByText('Разрешить штатное закрытие?', { exact: true }).waitFor();
  assert(await control.getByRole('button', { name: 'Разрешить штатное закрытие', exact: true }).isDisabled());
  assert(await control.getByRole('button', { name: 'Отменить остановку', exact: true }).isEnabled());
  await control.getByText(/других worktree, проектах и AI-сессиях/).waitFor();
  assert(await widget.getByRole('button', { name: 'Повторить после исправления', exact: true }).isDisabled());
  await snapshot('process-stop-publishing');
  await fixture('available/false'); await fixture('hold/false');
  await control.getByRole('alert').filter({ hasText: 'AInbox unavailable' }).waitFor();
  await snapshot('process-stop-undelivered');
  await fixture('available/true'); await control.getByRole('button', { name: 'Разрешить штатное закрытие', exact: true }).waitFor({ state: 'visible' });
  await page.waitForFunction(() => [...document.querySelectorAll('tg-worktree-remove')].some(widget => widget.queueItems?.some(job => job.processStops?.some(stop => stop.state === 'AwaitingDecision'))));
  await control.getByRole('button', { name: 'Оставить работать', exact: true }).click();
  await control.getByText('Оставлен работать', { exact: true }).waitFor();
  await control.getByRole('button', { name: 'Запросить остановку снова', exact: true }).click();
  await control.getByRole('button', { name: 'Отложить', exact: true }).click(); await control.getByText('Остановка отложена', { exact: true }).waitFor();
  await page.reload(); await open(); await control.getByText('Остановка отложена', { exact: true }).waitFor();
  await control.getByRole('button', { name: 'Возобновить запрос остановки', exact: true }).click();
  await control.getByRole('button', { name: 'Отменить остановку', exact: true }).click();
  await control.getByText('Дальнейшая остановка отменена', { exact: true }).waitFor();
  await control.getByRole('button', { name: 'Запросить остановку снова', exact: true }).click();
  await control.getByRole('button', { name: 'Разрешить штатное закрытие', exact: true }).click();
  await control.getByText('Разрешить принудительную остановку?', { exact: true }).waitFor();
  await page.waitForFunction(jobId => [...document.querySelectorAll('tg-worktree-remove')].some(widget => widget.queueItems?.some(job => job.requestId === jobId && job.processStops?.at(-1)?.stage === 'force' && job.processStops.at(-1).state === 'AwaitingDecision')), jobId);
  await snapshot('process-stop-force-wide');
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } }); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 940 } });
  await page.waitForFunction(() => innerWidth < 650); await snapshot('process-stop-force-narrow');
  await page.evaluate(() => document.documentElement.style.fontSize = '125%'); await snapshot('process-stop-force-narrow-125');
  await page.evaluate(() => document.documentElement.style.fontSize = ''); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  await open(); await control.getByRole('button', { name: 'Принудительно остановить', exact: true }).click();
  await control.getByText('Процесс завершён', { exact: true }).waitFor(); await snapshot('process-stop-completed');
  const creations = writes.filter(write => write.path.endsWith('/process-stops'));
  assert.equal(creations.length, 3); assert(creations.every(write => write.body.pid === Number(pid) && write.path.includes(jobId)));
  assert.deepEqual(errors, []);
  await writeFile(resolve(output, 'process-stops-browser-result.json'), JSON.stringify({ passed: true, errors, writes, geometry, ownedPid: pid, directory }, null, 2));
  console.log('PASS visible Chrome process stop: publishing/error/restore, deny/defer/reload/resume/cancel, normal permission then separate force, narrow125%, exact own helper, no auto deletion.');
} catch (error) { await page.screenshot({ path: resolve(output, 'process-stop-failure.png'), fullPage: true }); throw error; }
finally { await fixture('hold/false').catch(() => {}); await browser.close(); }
