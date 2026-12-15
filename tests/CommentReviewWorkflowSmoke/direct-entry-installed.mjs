import assert from 'node:assert/strict';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const target = JSON.parse(await readFile('artifacts/gitlab-comments/installed/target.json', 'utf8'));
const output = resolve('artifacts/remarks-ui/direct-entry'); await mkdir(output, { recursive: true });
const { chromium } = await import(pathToFileURL(process.argv[2] ?? process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(45000);
const blockedWrites = [], errors = [];
const evidence = { target, errors, blockedWrites, screenshotErrors: [] };
const save = () => writeFile(join(output, 'result.json'), JSON.stringify(evidence, null, 2));
async function capture(name) {
  try { await page.screenshot({ path: join(output, name + '.png'), timeout: 15000 }); }
  catch (error) { evidence.screenshotErrors.push({ name, error: error.message }); await save(); }
}
page.on('pageerror', error => errors.push(error.message));
await context.route('**/*', route => {
  const request = route.request(), url = new URL(request.url());
  if (!['127.0.0.1', 'localhost', '[::1]'].includes(url.hostname)) return route.abort();
  if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method()) && !url.pathname.endsWith('/line-sources')) {
    blockedWrites.push(url.pathname); return route.abort();
  }
  return route.continue();
});
const nav = page.getByRole('navigation', { name: 'Разделы рабочей копии', exact: true });
const state = () => page.evaluate(() => {
  const visible = node => !!node?.getClientRects().length;
  return { url: location.href, commentsSelected: [...document.querySelectorAll('.workspace-tabs button')].find(node => node.textContent.startsWith('Замечания'))?.getAttribute('aria-pressed'),
    remarksVisible: visible(document.querySelector('.remarks')), legacyDiffVisible: visible(document.querySelector('app-worktree-review app-git-diff')),
    legacyAnswerButtonVisible: [...document.querySelectorAll('app-worktree-review button')].some(node => visible(node) && node.textContent.trim() === 'К ответам') };
});
try {
  await page.goto(`${process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207'}/projects/${target.projectId}/worktree?${new URLSearchParams({ directory: target.directory, tab: 'comments' })}`, { waitUntil: 'commit' });
  await nav.getByRole('button', { name: /^Замечания/ }).waitFor();
  await page.locator('.remarks .review-info time').waitFor({ state: 'attached' });
  await page.evaluate(async () => { await document.fonts.ready; });
  const direct = await state();
  evidence.direct = direct; await save(); await capture('direct-entry');
  await nav.getByRole('button', { name: /^Замечания/ }).click();
  await page.locator('.remarks:visible').waitFor();
  const afterClick = await state();
  evidence.afterClick = afterClick; await save(); await capture('after-click');
  await page.reload({ waitUntil: 'commit' });
  await page.locator('.remarks .review-info time').waitFor({ state: 'attached' });
  const afterReload = await state();
  evidence.afterReload = afterReload; await save(); await capture('after-reload');
  assert.deepEqual(errors, []); assert.deepEqual(blockedWrites, []);
  assert.equal(direct.commentsSelected, 'true'); assert.equal(afterReload.commentsSelected, 'true');
  assert.equal(direct.remarksVisible, true, 'Direct comments URL must show remarks without clicking the already selected tab');
  assert.equal(direct.legacyDiffVisible, false); assert.equal(afterReload.remarksVisible, true); assert.equal(afterReload.legacyDiffVisible, false);
  console.log('PASS direct remarks entry and reload without a corrective tab click.');
} finally { await browser.close(); }
