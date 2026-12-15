import assert from 'node:assert/strict';
import { writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [base, projectId, folder] = process.argv.slice(2), output = resolve(folder);
assert(output.includes(join('artifacts', 'gitlab-comments')));
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(60000);
const errors = [], mutations = []; page.on('pageerror', error => errors.push(error.message));
await context.route('**/*', route => {
  const request = route.request(), url = new URL(request.url());
  if (url.origin !== new URL(base).origin) return route.abort();
  if (request.method() !== 'GET' && /\/(replies|resolutions|implementations)(\/|$)/.test(url.pathname)) { mutations.push(url.pathname); return route.abort(); }
  return route.continue();
});
const widget = page.locator('tg-gitlab-comments'), thread = id => widget.getByRole('article', { name: `Обсуждение d-${id}`, exact: true });
const settled = () => page.waitForFunction(() => { const node = document.querySelector('tg-gitlab-comments'); return node?.worktree && !node.busy && !node.loading && !!node.model; });
async function analyze(id, mode) {
  assert((await page.request.post(base + '/fixture/recommendation/' + mode)).ok());
  await thread(id).getByRole('button', { name: 'Разобрать с ИИ', exact: true }).click(); await settled();
  await thread(id).locator('.analysis-recommendation').waitFor();
  assert.equal(await thread(id).getByRole('button', { name: 'Принять и исправить', exact: true }).count(), 0, 'Non-fix analysis still offers code mutation');
}
try {
  await page.goto(base); await settled();
  await analyze(19, 'Respond');
  await thread(19).getByRole('button', { name: 'Ответить', exact: true }).click();
  const input = thread(19).getByRole('textbox', { name: 'Текст ответа d-19', exact: true });
  await input.fill('Мой прежний черновик');
  page.once('dialog', dialog => dialog.dismiss()); await thread(19).getByRole('button', { name: 'Подготовить ответ в GitLab', exact: true }).click(); assert.equal(await input.inputValue(), 'Мой прежний черновик');
  page.once('dialog', dialog => dialog.accept()); await thread(19).getByRole('button', { name: 'Подготовить ответ в GitLab', exact: true }).click();
  assert((await input.inputValue()).includes('Проверки сценария пока не выполнялись'));
  assert.equal(await thread(19).getByRole('button', { name: 'Отправить ответ', exact: true }).count(), 0, 'Read-only connection allowed publishing');
  await thread(19).screenshot({ path: join(output, 'recommendation-response-wide.png') });
  await analyze(20, 'Resolve');
  await thread(20).getByRole('button', { name: 'Закрыть обсуждение в GitLab…', exact: true }).waitFor();
  await thread(20).screenshot({ path: join(output, 'recommendation-resolve-wide.png') });
  await page.reload(); await settled(); assert((await input.inputValue()).includes('Проверки сценария пока не выполнялись'));
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } }); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 920 } });
  await page.waitForFunction(() => innerWidth < 650); await thread(20).scrollIntoViewIfNeeded();
  assert.equal(await page.evaluate(() => document.documentElement.scrollWidth > innerWidth + 1), false);
  await thread(20).screenshot({ path: join(output, 'recommendation-resolve-narrow.png') });
  assert.deepEqual(mutations, []); assert.deepEqual(errors, []);
  await writeFile(join(output, 'recommendation-browser-result.json'), JSON.stringify({ passed: true, mutations, errors, noUniversalFixButton: true, draftOnly: true, preserveExistingDraft: true, reload: true, explicitCloseAction: true }, null, 2));
  console.log('PASS typed recommendations in visible Chrome: Respond/Resolve actions, no universal fix, draft replace cancel/accept/reload, no GitLab mutations. ' + output);
} catch (error) { await page.screenshot({ path: join(output, 'recommendation-browser-failure.png') }); throw error; }
finally { await browser.close(); }
