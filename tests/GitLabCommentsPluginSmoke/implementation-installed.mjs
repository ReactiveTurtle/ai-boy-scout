import assert from 'node:assert/strict';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
const target = JSON.parse(await readFile('artifacts/gitlab-comments/installed/target.json', 'utf8'));
const output = resolve('artifacts/gitlab-comments/installed-dialogue'); await mkdir(output, { recursive: true });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(45000);
const writes = [], errors = []; page.on('pageerror', error => errors.push(error.message));
await context.route('**/*', route => {
  const request = route.request(), url = new URL(request.url());
  if (url.origin !== new URL(base).origin) return route.abort();
  if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) {
    if (!(request.method() === 'POST' && /^\/api\/plugins\/git-changes\/projects\/[0-9a-f-]+\/line-sources$/i.test(url.pathname))) {
      writes.push({ method: request.method(), path: url.pathname }); return route.abort();
    }
  }
  return route.continue();
});
try {
  const catalog = await (await page.request.get(base + '/api/plugins')).json();
  const plugin = catalog.plugins.find(plugin => plugin.id === 'gitlab-comments'); assert.equal(plugin?.version, '1.8.0');
  await page.goto(base + `/projects/${target.projectId}/worktree?` + new URLSearchParams({ directory: target.directory }));
  await page.getByRole('button', { name: 'GitLab review', exact: true }).click();
  const widget = page.locator('tg-gitlab-comments');
  await page.waitForFunction(() => { const node = document.querySelector('tg-gitlab-comments'); return node?.subscriptions && !node.loading && !node.busy && !node.modelLoading; });
  const thread = widget.locator('.analysis-thread').first(); await thread.waitFor();
  const reply = thread.getByRole('button', { name: 'Ответить ИИ', exact: true });
  const canReply = await reply.count() > 0;
  if (canReply) { await reply.click(); await thread.locator('textarea').waitFor(); }
  await thread.evaluate(node => node.scrollIntoView({ block: 'start' }));
  await page.screenshot({ path: join(output, 'dialogue-wide.png') });
  const result = await thread.evaluate(node => ({ text: node.textContent, inputs: [...node.querySelectorAll('textarea')].map(node => getComputedStyle(node).fontSize) }));
  assert(result.text.includes('Разбор замечания с ИИ')); assert(result.inputs.every(size => parseFloat(size) >= 16));
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 920 } });
  await page.waitForFunction(() => innerWidth < 650); await thread.evaluate(node => node.scrollIntoView({ block: 'start' }));
  assert(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1), 'Narrow page must not overflow');
  await page.screenshot({ path: join(output, 'dialogue-narrow.png') });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  await page.waitForFunction(() => innerWidth > 1000); await thread.evaluate(node => node.scrollIntoView({ block: 'start' }));
  await page.screenshot({ path: join(output, 'dialogue-current.png') });
  assert.deepEqual(writes, []); assert.deepEqual(errors, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, target, version: plugin.version, canReply, writes, errors, nativeRunStarted: false }, null, 2));
  console.log('PASS installed GitLab dialogue read-only Chrome wide/narrow; no native dispatch or GitLab/user writes. ' + output);
} catch (error) { await page.screenshot({ path: join(output, 'failure.png') }); throw error; }
finally { await browser.close(); }
