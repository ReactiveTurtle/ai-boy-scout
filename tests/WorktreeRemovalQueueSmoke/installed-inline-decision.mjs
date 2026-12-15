import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { inlinePresentation } from './inline-presentation.mjs';
import { directoryUsersPresentation } from './directory-users-presentation.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const base = (process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207').replace(/\/$/, '');
const processStopsCheck = process.argv.includes('--process-stops');
const directoryUsersCheck = process.argv.includes('--directory-users') || processStopsCheck;
const targetDirectory = process.argv.find(value => value.startsWith('--directory='))?.slice('--directory='.length);
const normalizeDirectory = value => value.replaceAll('\\', '/').toLowerCase();
const output = resolve(process.argv.slice(2).find(value => !value.startsWith('--')) ?? 'artifacts/worktree-removal-queue/installed-inline-decision'); await mkdir(output, { recursive: true });
async function get(path) { const response = await fetch(base + path); assert(response.ok, `${path}: ${response.status}`); return response.json(); }
let selected;
for (const project of await get('/api/projects')) {
  const availability = await get(`/api/plugins/projects/${project.id}`);
  if (!availability.plugins.some(plugin => plugin.id === 'git-worktrees' && plugin.enabled)) continue;
  const queue = await get(`/api/plugins/git-worktrees/projects/${project.id}/removal-queue`);
  const catalog = await get(`/api/projects/${project.id}/git/worktrees?details=true`);
  const job = queue.items.find(job => (!targetDirectory || normalizeDirectory(job.directory) === normalizeDirectory(targetDirectory)) && job.state === 'AwaitingDecision' && job.archive?.decisionKind === 'partial' && catalog.worktrees.some(tree => normalizeDirectory(tree.path) === normalizeDirectory(job.directory)));
  if (job) { selected = { project, job }; break; }
}
assert(selected, 'No existing partial removal decision. Never fabricate or resume a user deletion for verification.');
const { project, job } = selected;
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(30000);
const errors = [], writes = [], geometry = [];
page.on('pageerror', error => errors.push(error.message));
await context.route('**/*', route => {
  const request = route.request(), url = new URL(request.url());
  if (url.origin !== new URL(base).origin) return route.abort();
  if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) { writes.push({ path: url.pathname, method: request.method() }); return route.abort(); }
  return route.continue();
});
const exact = value => new RegExp('^' + value.replace(/[.*+?^${}()|[\]\\]/g, '\\$&') + '$');
const row = page.locator('.worktree-card').filter({ has: page.locator('.worktree-path').filter({ hasText: exact(job.directory) }) }).first();
const widget = row.locator('tg-worktree-remove');
async function source(name) {
  const trigger = row.locator('.row-menu-trigger'); await trigger.scrollIntoViewIfNeeded();
  await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
  if (!await row.locator('.row-menu').evaluate(menu => menu.matches(':popover-open'))) await trigger.click();
  const question = widget.getByRole('region', { name: 'Решение об удалении worktree' });
  await question.getByText('Продолжить удаление копии?', { exact: true }).waitFor();
  await question.getByText(/Ответить можно здесь или в AInbox/).waitFor();
  assert.equal(await question.getByRole('button', { name: 'Удалить без полного архива', exact: true }).count(), 0);
  for (const name of ['Повторить после исправления', 'Отложить', 'Отменить удаление']) assert(await question.getByRole('button', { name, exact: true }).isEnabled());
  assert.equal(await question.locator('.decision-error p').textContent(), job.message.split('\n')[1]);
  let directoryUsers = null;
  if (directoryUsersCheck) {
    const users = widget.locator('tg-worktree-directory-users'); await users.locator('time').waitFor();
    directoryUsers = await users.evaluate(element => element.result);
    assert(['Ready', 'Partial'].includes(directoryUsers.state));
    for (const process of directoryUsers.processes) await users.getByText(`PID ${process.pid}`, { exact: true }).waitFor();
    const sizes = await users.evaluate(element => [...element.shadowRoot.querySelectorAll('p,strong,button')].map(node => ({ size: parseFloat(getComputedStyle(node).fontSize), clipped: node.scrollWidth > node.clientWidth + 2 })));
    assert(sizes.every(node => node.size >= 14 && !node.clipped), JSON.stringify(sizes));
    directoryUsers.presentation = await directoryUsersPresentation(users);
    assert.equal(await question.locator('.decision-guidance').count(), 1);
    if (processStopsCheck) {
      for (const process of directoryUsers.processes) {
        const controls = users.locator(`li[data-pid="${process.pid}"] tg-worktree-process-stop`);
        assert.equal(await controls.count(), process.diagnosticProcess ? 0 : 1, 'Only external owners may get stop controls');
        if (!process.diagnosticProcess && process.startedAt) assert(await controls.getByRole('button', { name: 'Остановить', exact: true }).isEnabled());
      }
    }
  }
  const result = await widget.evaluate(element => {
    const menu = element.closest('.row-menu'), rect = menu.getBoundingClientRect(), rootSize = parseFloat(getComputedStyle(document.documentElement).fontSize);
    const controls = [...element.shadowRoot.querySelectorAll('.removal-decision button')].map(button => ({ text: button.textContent, size: parseFloat(getComputedStyle(button).fontSize), clipped: button.scrollWidth > button.clientWidth + 2 }));
    const reason = element.shadowRoot.querySelector('.decision-reason');
    return { width: innerWidth, inside: rect.left >= -1 && rect.right <= innerWidth + 1 && rect.top >= -1 && rect.bottom <= innerHeight + 1,
      overflow: document.documentElement.scrollWidth > innerWidth + 1 || menu.scrollWidth > menu.clientWidth + 2,
      rootSize, controls, reasonSize: parseFloat(getComputedStyle(reason.querySelector('p')).fontSize) };
  });
  assert(result.inside && !result.overflow && result.reasonSize >= result.rootSize, JSON.stringify(result));
  assert(result.controls.every(button => button.size >= result.rootSize * .875 && !button.clipped), JSON.stringify(result));
  const inline = await inlinePresentation(question); assert(inline.error, 'Partial decision must keep the concrete failure visible');
  await question.getByRole('button', { name: 'Повторить после исправления', exact: true }).focus();
  await page.keyboard.press('Tab');
  assert(await question.getByRole('button', { name: 'Отложить', exact: true }).evaluate(button => button.getRootNode().activeElement === button));
  await page.keyboard.press('Tab');
  const keyboard = await question.getByRole('button', { name: 'Отменить удаление', exact: true }).evaluate(button => {
    const rect = button.getBoundingClientRect(), menu = button.getRootNode().host.closest('.row-menu').getBoundingClientRect();
    return { focused: button.getRootNode().activeElement === button, outline: getComputedStyle(button).outlineStyle,
      reachable: rect.top >= menu.top && rect.bottom <= menu.bottom && rect.bottom <= innerHeight };
  });
  assert(keyboard.focused && keyboard.outline === 'solid' && keyboard.reachable, JSON.stringify(keyboard));
  if (directoryUsersCheck) await widget.locator('tg-worktree-directory-users').evaluate(element => element.scrollIntoView({ block: 'center' }));
  geometry.push({ name, ...result, inline, keyboard, directoryUsers }); await page.screenshot({ path: join(output, name + '.png'), fullPage: true });
}
try {
  await page.goto(`${base}/projects/${project.id}`); await source('installed-inline-wide');
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } }); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 940 } });
  await page.waitForFunction(() => innerWidth < 650); await source('installed-inline-narrow');
  await page.evaluate(() => document.documentElement.style.fontSize = '125%'); await source('installed-inline-narrow-125');
  await page.evaluate(() => document.documentElement.style.fontSize = ''); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  await page.reload(); await source('installed-inline-final');
  const current = (await get(`/api/plugins/git-worktrees/projects/${project.id}/removal-queue`)).items.find(item => item.requestId === job.requestId);
  assert.deepEqual(current, job, 'Read-only UI inspection changed the existing decision'); assert.deepEqual(errors, []); assert.deepEqual(writes, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, projectId: project.id, directory: job.directory, requestId: job.requestId, readOnly: true, writes, errors, geometry }, null, 2));
  console.log('PASS installed inline partial decision: concrete cause/choices/AInbox, wide/narrow/125%/reload; no API writes or user decisions. ' + output);
} catch (error) {
  await page.screenshot({ path: join(output, 'failure.png'), fullPage: true }); throw error;
} finally { await browser.close(); }
