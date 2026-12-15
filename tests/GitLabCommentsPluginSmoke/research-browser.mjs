import assert from 'node:assert/strict';
import { saveAiProfile } from '../Fixtures/ai-profile-browser.mjs';
import { writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [base, projectId, folder] = process.argv.slice(2), output = resolve(folder);
assert(output.includes(join('artifacts', 'gitlab-comments')));
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(60000);
const errors = []; page.on('pageerror', error => errors.push(error.message));
await context.route('**/*', route => new URL(route.request().url()).origin === new URL(base).origin ? route.continue() : route.abort());
const widget = page.locator('tg-gitlab-comments'), thread = id => widget.getByRole('article', { name: `Обсуждение d-${id}`, exact: true });
const latest = id => thread(id).locator('.analysis-thread > .analysis-turn').last();
const settled = () => page.waitForFunction(() => { const node = document.querySelector('tg-gitlab-comments'); return node?.worktree && !node.loading && !node.busy; });
async function control(path) { const response = await page.request.post(base + '/fixture/' + path); assert(response.ok(), path); }
try {
  await page.goto(base); await settled();
  if (!(await widget.evaluate(node => !!node.model))) {
    await thread(1).getByRole('button', { name: 'Разобрать с ИИ', exact: true }).click();
    await thread(1).getByRole('combobox', { name: 'Модель разбора', exact: true }).selectOption('fixture/reviewer');
    await thread(1).getByRole('combobox', { name: 'Режим разбора', exact: true }).selectOption('exact'); await saveAiProfile(thread(1));
  }
  await page.waitForFunction(() => !!document.querySelector('tg-gitlab-comments').model);
  await latest(1).locator('.review-reply').waitFor({ state: 'visible' });
  assert.equal(await widget.locator('.analysis-summary, .analysis-full').count(), 0);
  await control('research-tools/false');
  await thread(2).getByRole('button', { name: 'Разобрать с ИИ', exact: true }).click();
  await thread(2).getByText('Исследование ожидает решения в AInbox.', { exact: false }).waitFor();
  assert.equal(await thread(2).getByRole('button', { name: 'Продолжить исходное исследование', exact: true }).count(), 0);
  await latest(2).scrollIntoViewIfNeeded(); await page.screenshot({ path: join(output, 'research-waiting-wide.png') });
  await page.reload(); await settled(); await thread(2).getByText('Исследование ожидает решения в AInbox.', { exact: false }).waitFor();
  await control('research-tools/true'); await control('research-decision/retry');
  await latest(2).locator('.review-reply').waitFor({ state: 'visible' });
  await control('research-tools/false'); await control('research-inbox/false');
  await thread(3).getByRole('button', { name: 'Разобрать с ИИ', exact: true }).click();
  await thread(3).getByText('Нужно восстановить инструменты исследования. Обращение AInbox не подтверждено.', { exact: true }).waitFor();
  const resume = thread(3).getByRole('button', { name: 'Продолжить исходное исследование', exact: true }); await resume.waitFor();
  await latest(3).scrollIntoViewIfNeeded(); await page.screenshot({ path: join(output, 'research-undelivered-wide.png') });
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } }); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 920 } });
  await page.waitForFunction(() => innerWidth < 650); await latest(3).scrollIntoViewIfNeeded();
  assert.equal(await page.evaluate(() => document.documentElement.scrollWidth > innerWidth + 1), false);
  await page.screenshot({ path: join(output, 'research-undelivered-narrow.png') });
  await control('research-tools/true'); await resume.click(); await latest(3).locator('.review-reply').waitFor({ state: 'visible' });
  await control('research-inbox/true');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } }); await page.waitForFunction(() => innerWidth > 1000);
  await latest(3).scrollIntoViewIfNeeded(); await page.screenshot({ path: join(output, 'research-recovered-wide.png') });
  assert.deepEqual(errors, []);
  await writeFile(join(output, 'research-browser-result.json'), JSON.stringify({ passed: true, errors, waitReload: true, addressedInboxRetry: true, undeliveredNotWaiting: true, explicitContinuation: true, wideNarrow: true }, null, 2));
  console.log('PASS visible Chrome direct answer and durable research/AInbox wait, reload/retry, honest undelivered state and explicit continuation. ' + output);
} catch (error) { await page.screenshot({ path: join(output, 'research-browser-failure.png') }); throw error; }
finally { await browser.close(); }
