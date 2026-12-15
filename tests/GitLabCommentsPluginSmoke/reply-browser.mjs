import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [base, projectId, folder] = process.argv.slice(2), output = resolve(folder);
assert(output.includes(join('artifacts', 'gitlab-comments')), 'Fixture only'); await mkdir(output, { recursive: true });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(45000);
const widget = page.locator('tg-gitlab-comments'), thread = widget.getByRole('article', { name: 'Обсуждение d-1', exact: true });
const composer = thread.getByRole('region', { name: 'Ответ в обсуждение d-1', exact: true }), input = composer.getByRole('textbox', { name: 'Текст ответа d-1', exact: true });
const toggle = thread.getByRole('button', { name: 'Ответить', exact: true });
const errors = [], checks = [], posts = []; page.on('pageerror', error => errors.push(error.message));
await page.addInitScript(() => document.addEventListener('plugintabstatus', event => globalThis.lastGitLabTabStatus = event.detail));
page.on('request', request => { if (request.method() === 'POST') posts.push(new URL(request.url()).pathname); });
await context.route('**/*', route => new URL(route.request().url()).origin === new URL(base).origin ? route.continue() : route.abort());
const settled = () => page.waitForFunction(() => { const node = document.querySelector('tg-gitlab-comments'); return node?.worktree && !node.loading && !node.busy; });
const mode = async value => { assert((await page.request.post(base + '/fixture/reply-mode/' + value)).ok()); };
async function geometry(name) {
  await thread.scrollIntoViewIfNeeded();
  const result = await widget.evaluate(node => {
    const elements = [...node.shadowRoot.querySelectorAll('*')].filter(el => el.getClientRects().length);
    return { overflow: document.documentElement.scrollWidth > innerWidth + 1,
      inputs: elements.filter(el => el.matches('textarea,input,select')).map(el => getComputedStyle(el).fontSize),
      buttons: elements.filter(el => el.matches('button')).map(el => getComputedStyle(el).fontSize),
      clipped: elements.filter(el => el.matches('button,label') && el.scrollWidth > el.clientWidth + 3).map(el => el.textContent.trim()) };
  });
  assert.equal(result.overflow, false); assert(result.inputs.every(size => parseFloat(size) >= 16)); assert(result.buttons.every(size => parseFloat(size) >= 14)); assert.deepEqual(result.clipped, []);
  checks.push({ name, ...result }); await page.screenshot({ path: join(output, name + '.png') });
  if (await composer.boundingBox().then(bounds => bounds?.height > 0)) await composer.screenshot({ path: join(output, name + '-composer.png') });
  await thread.screenshot({ path: join(output, name + '-thread.png') });
}
let release; const delayed = new Promise(resolve => release = resolve);
try {
  await page.goto(base); await settled();
  assert.equal(await input.count(), 0, 'Empty composer must start collapsed');
  assert.equal(await toggle.getAttribute('aria-expanded'), 'false');
  await geometry('reply-collapsed-wide');
  await toggle.press('Enter'); await input.waitFor();
  assert(await input.evaluate(node => node === node.getRootNode().activeElement), 'Reply did not focus textarea');
  assert.equal(await input.getAttribute('placeholder'), 'Напишите ответ…');
  await toggle.press('Enter'); assert.equal(await input.count(), 0, 'Empty composer did not collapse');
  await toggle.press('Enter'); await input.waitFor();
  assert.equal(await widget.locator('.discussions-heading').textContent().then(text => text.includes('Сначала новые')), true);
  assert.equal(await widget.locator('article.discussion').first().getAttribute('aria-label'), 'Обсуждение d-1');
  const chronological = await thread.locator('.note-meta time').evaluateAll(nodes => nodes.map(node => Date.parse(node.dateTime)));
  assert.deepEqual(chronological, [...chronological].sort((a, b) => a - b), 'Thread notes are not oldest first');
  assert.equal(await thread.locator('.thread-notes .note').count() >= 2, true, 'Replies hidden instead of a thread');
  assert((await thread.locator('.discussion-context').textContent()).includes('ОченьДлинноеИмяФайла'));
  assert.equal(await thread.locator('.note .path').count(), 0, 'Shared file context repeated inside notes');
  assert.equal(await thread.locator('.markdown strong').count() > 0, true, 'Markdown not rendered');
  assert.equal(await widget.evaluate(node => !!globalThis.injected || node.shadowRoot.querySelector('.markdown img,.markdown script') !== null), false, 'Raw HTML executed');
  assert.equal(await composer.getByRole('button', { name: 'Отправить ответ', exact: true }).isDisabled(), true);
  await input.fill('Черновик с **Markdown**, который не потеряется после перезагрузки.');
  await toggle.click(); assert.equal(await input.count(), 1, 'Nonempty draft was hidden');
  await page.reload(); await settled(); assert((await input.inputValue()).includes('не потеряется'));
  const restored = await input.inputValue(); await input.fill('');
  assert.equal(await input.count(), 1, 'Clearing restored draft removed the focused editor');
  await input.fill(restored);
  await geometry('reply-thread-wide');
  // Delay only the first UI response after the real backend completed. The UI
  // must stay visibly busy, with no second remote POST.
  let held = false;
  await context.route('**/subscriptions/*/replies', async route => {
    if (!held && route.request().method() === 'POST') { held = true; const response = await route.fetch(); await delayed; return route.fulfill({ response }); }
    return route.continue();
  });
  const before = posts.filter(path => path.endsWith('/replies')).length;
  await composer.getByRole('button', { name: 'Отправить ответ', exact: true }).click();
  await page.waitForFunction(() => document.querySelector('tg-gitlab-comments')?.busy);
  await composer.getByRole('status', { name: 'Отправка ответа', exact: true }).waitFor();
  await composer.locator('[role=status]').filter({ hasText: 'Ожидается подтверждение' }).waitFor();
  assert.equal(await input.isDisabled(), true); await geometry('reply-sending-wide'); release(); await settled();
  await composer.getByText('Ответ опубликован', { exact: false }).waitFor(); assert.equal(await input.count(), 0, 'Published composer did not collapse');
  assert(await toggle.evaluate(node => node === node.getRootNode().activeElement), 'Publication lost keyboard focus');
  assert.equal(posts.filter(path => path.endsWith('/replies')).length, before + 1);
  await thread.getByText('Черновик с Markdown, который не потеряется после перезагрузки.', { exact: false }).waitFor();
  await geometry('reply-published-wide');
  await toggle.click(); await input.waitFor(); assert.equal(await input.inputValue(), '');
  await mode('Forbidden'); await input.fill('Мой ответ, который GitLab не разрешил отправить.');
  await composer.getByRole('button', { name: 'Отправить ответ', exact: true }).click(); await settled();
  await widget.getByRole('alert').filter({ hasText: 'HTTP 403' }).waitFor(); assert((await input.inputValue()).includes('не разрешил'));
  await geometry('reply-permission-error-wide');
  await toggle.click(); assert.equal(await input.count(), 1, 'Error/draft was hidden');
  await mode('Unknown'); await composer.getByRole('button', { name: 'Отправить ответ', exact: true }).click(); await settled();
  await composer.getByText('Исход отправки не подтверждён.', { exact: false }).waitFor();
  await page.waitForFunction(() => globalThis.lastGitLabTabStatus?.attention === true);
  const count = posts.filter(path => path.endsWith('/replies')).length;
  // A new tab/session has no local pending intent. Durable receipt text and
  // the original-request check must still be available, without automatic POST.
  await widget.evaluate(node => sessionStorage.removeItem(node.replyStorageKey));
  await page.reload(); await settled(); assert.equal(await input.isDisabled(), true); assert.equal(posts.filter(path => path.endsWith('/replies')).length, count, 'Reload replayed a reply');
  assert.equal(await widget.evaluate(node => node.replyPending), null, 'Test did not remove the local intent');
  assert((await input.inputValue()).includes('не разрешил'), 'Server receipt did not restore the original text');
  await composer.getByRole('button', { name: 'Проверить исходный запрос', exact: true }).click(); await settled();
  await composer.getByText('Исход отправки не подтверждён.', { exact: false }).waitFor();
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 920 } });
  await page.waitForFunction(() => innerWidth < 650); await geometry('reply-unknown-narrow');
  page.once('dialog', dialog => dialog.accept());
  await composer.getByRole('button', { name: 'Проверено в GitLab — закрыть ожидание', exact: true }).click(); await settled();
  assert.equal(await input.isDisabled(), false); assert((await input.inputValue()).includes('не разрешил'));
  await mode('Normal');
  await widget.getByRole('button', { name: 'Настроить подключение', exact: true }).click();
  await widget.getByRole('checkbox', { name: 'Разрешить ручные ответы в GitLab', exact: true }).uncheck();
  await widget.getByRole('button', { name: 'Сохранить и проверить', exact: true }).click(); await settled();
  await page.reload(); await settled();
  await composer.getByRole('button', { name: 'Настроить отправку ответов', exact: true }).waitFor(); assert.equal(await input.count(), 1); assert.equal(await composer.getByRole('button', { name: 'Отправить ответ', exact: true }).count(), 0);
  await geometry('reply-read-only-narrow');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  await widget.getByRole('button', { name: 'Настроить подключение', exact: true }).click();
  await widget.getByRole('checkbox', { name: 'Разрешить ручные ответы в GitLab', exact: true }).check();
  await widget.getByRole('button', { name: 'Сохранить и проверить', exact: true }).click(); await settled(); await page.reload(); await settled();
  // Markdown safety and long links remain visible as data, never script/HTML.
  await input.fill('Финальный черновик ответа с длинной русской подписью.');
  await geometry('reply-final-wide');
  assert.deepEqual(errors, []);
  await writeFile(join(output, 'reply-browser-result.json'), JSON.stringify({ passed: true, checks, errors, posts, draftReload: true, published: true, permissions: true, unknownNoReplay: true, serverReceiptWithoutLocalIntent: true, manualAcknowledgement: true, readOnlyOptIn: true }, null, 2));
  console.log('PASS visible maximized Chrome reply thread/composer, drafts, failure/reload/no-replay, wide/narrow. ' + output);
} catch (error) {
  await writeFile(join(output, 'reply-browser-failure.json'), JSON.stringify({ error: error.message, errors, posts, state: await widget.evaluate(node => ({ error: node.error, replyError: node.replyError, busy: node.busy, loading: node.loading, replyPending: node.replyPending })).catch(() => null) }, null, 2));
  await page.screenshot({ path: join(output, 'reply-browser-failure.png') }); throw error;
} finally { release(); await browser.close(); }
