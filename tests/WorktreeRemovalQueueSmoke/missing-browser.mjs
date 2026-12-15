import assert from 'node:assert/strict';
import { writeFile } from 'node:fs/promises';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [base, projectId, output, missing, locked, unavailable] = process.argv.slice(2);
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(30000);
const errors = [], posts = [], geometry = [], confirmations = [];
page.on('pageerror', error => errors.push(error.message));
page.on('request', request => { if (request.method() === 'POST') posts.push({ path: new URL(request.url()).pathname, body: request.postDataJSON() }); });
let accept = false;
page.on('dialog', async dialog => { confirmations.push(dialog.message()); if (accept) await dialog.accept(); else await dialog.dismiss(); });
const exactPath = path => new RegExp('^' + path.replace(/[.*+?^${}()|[\]\\]/g, '\\$&') + '$');
const row = path => page.locator('.worktree-card').filter({ has: page.locator('.worktree-path').filter({ hasText: exactPath(path) }) }).first();
async function snapshot(name) {
  const card = row(missing);
  if (!await card.locator('.row-menu').evaluate(node => node.matches(':popover-open'))) await card.locator('.row-menu-trigger').click();
  await card.locator('tg-worktree-remove').getByRole('button', { name: 'Убрать регистрацию', exact: true }).waitFor();
  await page.waitForFunction(path => [...document.querySelectorAll('.worktree-card')].some(card => {
    if (card.querySelector('.worktree-path')?.textContent !== path) return false;
    const panel = card.querySelector('.row-menu'); if (!panel?.matches(':popover-open')) return false;
    const rect = panel.getBoundingClientRect(); return rect.left >= 0 && rect.top >= 0 && rect.right <= innerWidth + 1 && rect.bottom <= innerHeight + 1;
  }), missing);
  const result = await row(missing).locator('tg-worktree-remove').evaluate(element => {
    const rect = element.closest('.row-menu').getBoundingClientRect(), action = element.shadowRoot.querySelector('button.danger');
    return { inside: rect.left >= 0 && rect.top >= 0 && rect.right <= innerWidth + 1 && rect.bottom <= innerHeight + 1,
      overflow: document.documentElement.scrollWidth > innerWidth + 1, font: parseFloat(getComputedStyle(action).fontSize), clipped: action.scrollWidth > action.clientWidth + 2 };
  });
  geometry.push({ name, ...result }); assert(result.inside && !result.overflow && !result.clipped && result.font >= 14, JSON.stringify({ name, ...result }));
  await page.screenshot({ path: resolve(output, name + '.png'), fullPage: true });
}
try {
  await page.goto(`${base}/projects/${projectId}`);
  await row(locked).locator('.row-menu-trigger').click();
  assert(await row(locked).locator('tg-worktree-remove').getByRole('button', { name: 'Убрать регистрацию', exact: true }).isDisabled()); await page.keyboard.press('Escape');
  await row(unavailable).locator('.row-menu-trigger').click();
  const unavailableWidget = row(unavailable).locator('tg-worktree-remove');
  await unavailableWidget.getByRole('note').filter({ hasText: 'Сначала архив, затем удаление' }).waitFor();
  await page.waitForFunction(path => [...document.querySelectorAll('tg-worktree-remove')].some(node => node.context.tree?.path === path && node.queueItems !== null), unavailable);
  assert(await unavailableWidget.getByRole('button', { name: 'Архивировать и удалить', exact: true }).isEnabled());
  assert.equal(await unavailableWidget.getByRole('button', { name: 'Убрать регистрацию', exact: true }).count(), 0);
  await page.screenshot({ path: resolve(output, 'existing-unavailable-protected.png'), fullPage: true }); await page.keyboard.press('Escape');
  await row(missing).locator('.row-menu-trigger').click();
  const widget = row(missing).locator('tg-worktree-remove'), button = widget.getByRole('button', { name: 'Убрать регистрацию', exact: true });
  await button.waitFor(); await page.waitForFunction(() => [...document.querySelectorAll('tg-worktree-remove')].some(node => node.cleanupMissing && node.queueItems !== null));
  assert.equal(await widget.getByRole('checkbox').count(), 0); await snapshot('missing-registration-wide');
  const before = posts.length; await button.click(); assert.equal(posts.length, before, 'Dismissed confirmation sent mutation');
  assert(confirmations.at(-1).includes('git worktree repair') && confirmations.at(-1).includes(missing));
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } });
  await page.waitForFunction(() => innerWidth <= 650); await snapshot('missing-registration-narrow');
  await page.evaluate(() => document.documentElement.style.fontSize = '125%'); await snapshot('missing-registration-narrow-125');
  await page.evaluate(() => document.documentElement.style.fontSize = ''); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } }); await page.waitForFunction(() => innerWidth > 1000);
  await snapshot('missing-registration-restored-wide');
  // Resize/full-page capture can close the host's native popover. Open a fresh
  // user menu immediately before the action, with no capture between them.
  await page.keyboard.press('Escape');
  await row(missing).locator('.row-menu-trigger').click();
  await button.waitFor();
  accept = true; await button.click(); accept = false;
  const panel = page.locator('tg-worktree-removal-queue'); await page.keyboard.press('Escape'); await panel.getByRole('button', { name: /^Очередь удаления/ }).click();
  const dialog = panel.getByRole('dialog'), job = dialog.locator('.queue-item').filter({ hasText: missing });
  await job.getByText('Регистрация убрана', { exact: true }).waitFor();
  await job.getByText('Архив метаданных Git', { exact: true }).click(); await job.locator('code').filter({ hasText: '.zip' }).waitFor();
  await page.screenshot({ path: resolve(output, 'missing-registration-completed.png'), fullPage: true });
  const admission = posts.filter(post => post.path.endsWith('/removal-queue')); assert.equal(admission.length, 1); assert.equal(admission[0].body.cleanupMissing, true); assert.equal(admission[0].body.includeIgnored, undefined);
  await dialog.getByRole('button', { name: 'Закрыть', exact: true }).click(); await row(missing).waitFor({ state: 'detached' }); await row(locked).waitFor();
  assert.deepEqual(errors, []); await writeFile(resolve(output, 'missing-browser-result.json'), JSON.stringify({ passed: true, posts, confirmations, geometry, errors }, null, 2));
  console.log('PASS visible Chrome missing registration: confirmation/cancel/locked guard, wide/narrow/125%, native cleanup and metadata archive. ' + output);
} catch (error) { const state = await page.locator('.worktree-card').evaluateAll(cards => cards.map(card => ({ path: card.querySelector('.worktree-path')?.textContent, menuOpen: card.querySelector('.row-menu')?.matches(':popover-open'), widget: card.querySelector('tg-worktree-remove')?.shadowRoot?.innerHTML }))); await page.screenshot({ path: resolve(output, 'missing-browser-failure.png'), fullPage: true }); await writeFile(resolve(output, 'missing-browser-failure.json'), JSON.stringify({ error: error.message, geometry, errors, posts, confirmations, state }, null, 2)); throw error; }
finally { await browser.close(); }
