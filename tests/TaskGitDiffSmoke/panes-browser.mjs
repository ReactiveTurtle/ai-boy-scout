import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const output = resolve(process.argv[3]); await mkdir(output, { recursive: true });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null }); const page = await context.newPage(); page.setDefaultTimeout(30000);
const errors = [], writes = [], evidence = [];
page.on('pageerror', e => errors.push(e.message));
page.on('request', r => { if (new URL(r.url()).pathname.startsWith('/api/') && r.method() !== 'GET') writes.push(r.url()); });
const workspace = page.locator('#task-diff-panel .workspace');
const feed = workspace.locator('.diff-feed'); const tree = workspace.locator('.tree-pane');
const dimensions = () => workspace.evaluate(el => {
  const left = el.querySelector('.tree-pane'), right = el.querySelector('.code-pane');
  return { left: left.getBoundingClientRect().width, right: right.getBoundingClientRect().width, total: el.clientWidth };
});
try {
  await page.goto(process.argv[2]); await tree.waitFor();
  const views = page.getByRole('navigation', { name: 'Просмотр Diff' });
  const initialCount = await tree.locator('button[data-file-path]').count();
  const initialCards = await feed.locator('article').count(); assert(initialCards > 1, 'Continuous feed remains multi-file, not a single-file viewer');
  await tree.getByRole('button', { name: 'Список', exact: true }).click();
  await tree.locator('.tree-folder').first().waitFor({ state: 'detached' });
  assert.equal(await tree.locator('.tree-folder').count(), 0);
  assert.equal(await tree.locator('button[data-file-path]').count(), initialCount, 'List retains all files');
  assert.match(await tree.locator('.file-name').filter({ hasText: 'pane-fixture/' }).first().innerText(), /pane-fixture\//);
  await tree.getByRole('button', { name: 'Дерево', exact: true }).click();
  await tree.locator('.tree-folder').first().waitFor();
  assert(await tree.locator('.tree-folder').count() > 0);
  await views.getByRole('button', { name: /^Комментарии/ }).click();
  await page.locator('.comment-history').waitFor(); assert.equal(await workspace.isVisible(), false);
  await views.getByRole('button', { name: 'Изменения', exact: true }).click();
  await tree.waitFor(); assert.equal(await feed.locator('article').count(), initialCards, 'Switching views preserves the continuous batch');
  assert.equal(await page.locator('.comment-history').isVisible(), false);
  assert.match(await page.locator('.stat-added').innerText(), /^\+\d+$/);
  assert.match(await page.locator('.stat-deleted').innerText(), /^−\d+$/);
  await page.screenshot({ path: resolve(output, 'reference-overview-wide.png') });
  evidence.push({ name: 'reference-continuous-feed-tree-list-and-comment-views', initialCount, initialCards });
  await page.locator('button[data-file-path="много-строк.txt"]').click();
  await feed.locator('article').first().waitFor();
  await workspace.evaluate(el => { el.closest('.page-host').scrollTop = 0; el.querySelector('.diff-feed').scrollTop = 0; el.querySelector('.tree-pane').scrollTop = 0; });
  const outerBefore = await page.locator('.page-host').evaluate(el => el.scrollTop);
  const bounds = await workspace.boundingBox(); const windowHeight = await page.evaluate(() => innerHeight);
  await page.mouse.move(bounds.x + bounds.width * .75, Math.min(bounds.y + 40, windowHeight - 35));
  await page.mouse.wheel(0, 2000);
  await page.waitForFunction(() => {
    const frame = document.querySelector('#task-diff-panel .workspace'); return Math.abs(frame.getBoundingClientRect().top - frame.closest('.page-host').getBoundingClientRect().top - 12) < 2;
  });
  assert(await page.locator('.page-host').evaluate(el => el.scrollTop) > outerBefore, 'First wheel moves the page to the workspace');
  assert.equal(await feed.evaluate(el => el.scrollTop), 0, 'First wheel does not skip code');
  const outerDocked = await page.locator('.page-host').evaluate(el => el.scrollTop);
  const codeBounds = await feed.boundingBox(); await page.mouse.move(codeBounds.x + codeBounds.width * .7, codeBounds.y + 100);
  await page.mouse.wheel(0, 350); await page.waitForFunction(() => document.querySelector('#task-diff-panel .diff-feed').scrollTop > 0);
  assert.equal(await tree.evaluate(el => el.scrollTop), 0);
  assert.equal(await page.locator('.page-host').evaluate(el => el.scrollTop), outerDocked);
  const codeScroll = await feed.evaluate(el => el.scrollTop);
  const treeBounds = await tree.boundingBox(); await page.mouse.move(treeBounds.x + treeBounds.width / 2, treeBounds.y + 150);
  await page.mouse.wheel(0, 400); await page.waitForFunction(() => document.querySelector('#task-diff-panel .tree-pane').scrollTop > 0);
  assert.equal(await feed.evaluate(el => el.scrollTop), codeScroll);
  evidence.push({ name: 'outer-then-independent-pane-scroll', outerDocked, codeScroll, treeScroll: await tree.evaluate(el => el.scrollTop) });
  const gutter = workspace.getByRole('separator'); await gutter.focus();
  const before = await dimensions(); await gutter.press('ArrowRight');
  await page.waitForFunction(width => document.querySelector('.tree-pane').getBoundingClientRect().width > width + 20, before.left);
  const keyed = await dimensions(); assert(keyed.right < before.right); assert(Math.abs(keyed.left + keyed.right - before.left - before.right) < 2);
  const handle = await gutter.boundingBox(); await page.mouse.move(handle.x + handle.width / 2, handle.y + 60);
  await page.mouse.down(); await page.mouse.move(handle.x + 125, handle.y + 60, { steps: 8 }); await page.mouse.up();
  const dragged = await dimensions(); assert(dragged.left > keyed.left + 60 && dragged.right < keyed.right - 60);
  const ratio = await page.evaluate(() => localStorage.getItem('todograph:diff-layout:v1')); assert(Number(ratio) > 25);
  await page.screenshot({ path: resolve(output, 'panes-resized.png') });
  await page.reload(); await tree.waitFor();
  await page.waitForFunction(width => Math.abs(document.querySelector('.tree-pane').getBoundingClientRect().width - width) < 3, dragged.left);
  const restored = await dimensions(); assert(Math.abs(restored.left - dragged.left) < 3, 'Width preference survives reload');
  assert.equal(await page.getByRole('button', { name: 'Сбросить ширины', exact: true }).count(), 0);
  assert.equal(await page.evaluate(() => localStorage.getItem('todograph:diff-layout:v1')), ratio, 'Width preference remains saved without a reset control');
  await workspace.evaluate(el => { el.querySelector('.diff-feed').scrollTop = 0; });
  await workspace.scrollIntoViewIfNeeded();
  const upBounds = await feed.boundingBox(); await page.mouse.move(upBounds.x + 120, upBounds.y + 50);
  await page.mouse.wheel(0, -1000); await page.waitForFunction(() => document.querySelector('.page-host').scrollTop === 0);
  evidence.push({ name: 'mouse-keyboard-resize-persistence-no-reset-control-return-to-header', before, keyed, dragged, restored });
  const syntax = [];
  for (const name of ['очень-длинное-имя-файла-00.ts', 'sample.cs', 'sample.xml', 'sample.json']) {
    const path = 'pane-fixture/' + name;
    await page.locator('button[data-file-path=' + JSON.stringify(path) + ']').click();
    const card = feed.getByRole('article', { name: 'Diff файла ' + path, exact: true });
    await card.locator('.code span[class*="hljs-"]').first().waitFor();
    const rendered = await card.locator('.code code').first().textContent();
    const expected = name.endsWith('.ts') ? "export const value0 = 'Проверка';" : name.endsWith('.cs') ? 'public class Example { public int Value => 42; }'
      : name.endsWith('.xml') ? '<script onload="globalThis.__syntaxXss=1">&amp;</script>' : '{"name": "<img src=x onerror=alert(1)>", "value": 12}';
    assert.equal(rendered, expected, 'Highlighted DOM must reproduce exact source characters');
    const semanticToken = name.endsWith('.xml') ? '.hljs-name' : name.endsWith('.json') ? '.hljs-attr' : '.hljs-keyword';
    const styling = await card.locator('.code ' + semanticToken).first().evaluate(el => ({ color: getComputedStyle(el).color, base: getComputedStyle(el.parentElement).color,
      fontSize: getComputedStyle(el).fontSize, background: getComputedStyle(el.closest('tr')).backgroundColor }));
    assert.notEqual(styling.color, styling.base); assert.equal(styling.fontSize, '14px'); assert.equal(styling.background, 'rgb(232, 246, 236)');
    syntax.push({ name, styling });
  }
  assert.equal(await page.locator('.code img,.code script,.code a').count(), 0); assert.equal(await page.evaluate(() => globalThis.__syntaxXss), undefined);
  await page.screenshot({ path: resolve(output, 'syntax-escaped-markup.png') });
  evidence.push({ name: 'actual-typescript-csharp-xml-json-syntax-and-safe-markup', syntax });
  const cdp = await context.newCDPSession(page); const { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 500, height: 900 } });
  await page.waitForFunction(() => !document.querySelector('#task-diff-panel .workspace')?.classList.contains('pane-layout'));
  assert.equal(await workspace.getByRole('separator').count(), 0);
  await page.evaluate(() => document.documentElement.style.fontSize = '125%');
  const sizing = await feed.evaluate(el => ({ overflow: document.documentElement.scrollWidth > innerWidth + 1, code: getComputedStyle(el.querySelector('code')).fontSize }));
  assert.equal(sizing.overflow, false); assert.equal(sizing.code, '17.5px');
  await page.screenshot({ path: resolve(output, 'panes-narrow-enlarged.png') });
  const modules = await page.evaluate(() => performance.getEntriesByType('resource').map(entry => entry.name).filter(name => /\.js(?:\?|$)/.test(name)));
  let syntaxModule;
  for (const url of modules.reverse()) {
    const response = await page.request.get(url);
    if (response.ok() && (await response.text()).includes('Syntax changed source text')) { syntaxModule = url; break; }
  }
  assert(syntaxModule, 'The actual lazy syntax module must be identifiable for the failure-path test');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  const fallbackContext = await browser.newContext({ viewport: null });
  try {
    const fallback = await fallbackContext.newPage(); fallback.on('pageerror', error => errors.push(error.message));
    fallback.on('request', request => { if (new URL(request.url()).pathname.startsWith('/api/') && request.method() !== 'GET') writes.push(request.url()); });
    await fallback.route(syntaxModule, route => route.abort('failed'));
    await fallback.goto(process.argv[2]);
    await fallback.getByText('Подсветка синтаксиса не загрузилась. Diff доступен обычным текстом.', { exact: true }).waitFor();
    await fallback.locator('#task-diff-panel .code code').first().waitFor();
    assert.equal(await fallback.locator('#task-diff-panel .syntax-language').count(), 0);
    evidence.push({ name: 'actual-lazy-syntax-load-failure-keeps-readable-diff', module: new URL(syntaxModule).pathname });
  } finally { await fallbackContext.close(); }
  assert.deepEqual(errors, []); assert.deepEqual(writes, []);
  await writeFile(resolve(output, 'panes-browser-result.json'), JSON.stringify({ evidence, sizing, errors, writes, chrome: 'visible start-maximized viewport:null' }, null, 2));
  console.log('PASS resizable Diff panes: outer→independent scroll, pointer+keyboard resize, persistence without reset control, return to header, narrow/125%; no API writes: ' + output);
} catch (error) { await page.screenshot({ path: resolve(output, 'panes-failure.png') }).catch(() => {}); throw error; }
finally { await browser.close(); }
