import assert from 'node:assert/strict';
import { join } from 'node:path';
import { writeFile } from 'node:fs/promises';

async function responsiveEvidence(page, output, prefix, target, inspect) {
  const evidence = [];
  const check = async (name, scale) => {
    await target.scrollIntoViewIfNeeded();
    const result = await inspect(scale); evidence.push({ name, ...result });
    await page.screenshot({ path: join(output, `${prefix}-${name}.png`), fullPage: true });
  };
  await check('wide', 1);
  await page.evaluate(() => document.documentElement.style.fontSize = '125%');
  try { await check('125', 1.25); }
  finally { await page.evaluate(() => document.documentElement.style.fontSize = ''); }
  const cdp = await page.context().newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  try {
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } });
    await page.waitForFunction(() => innerWidth <= 650); await check('narrow', 1);
  } finally {
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
    await page.waitForFunction(() => innerWidth > 1000); await cdp.detach();
  }
  await writeFile(join(output, `${prefix}-geometry.json`), JSON.stringify(evidence, null, 2));
}

export async function checkInlinePresentation(page, widget, commentId, output) {
  const card = widget.locator(`.inline-comment[data-comment-id="${commentId}"]`);
  await responsiveEvidence(page, output, 'saved-comment', card, async scale => {
    const result = await card.evaluate(node => {
      const rect = node.getBoundingClientRect(), view = node.closest('.viewer-body').getBoundingClientRect();
      const header = node.querySelector('header').getBoundingClientRect(), text = node.querySelector('.comment-text').getBoundingClientRect();
      return { width: rect.width, height: rect.height, left: rect.left, right: rect.right, viewLeft: view.left, viewRight: view.right,
        textSize: getComputedStyle(node.querySelector('.comment-text')).fontSize, gap: text.top - header.bottom,
        headerFlex: getComputedStyle(node.querySelector('header')).display, whitespace: getComputedStyle(node).whiteSpace };
    });
    assert.equal(result.textSize, `${16 * scale}px`); assert.equal(result.headerFlex, 'flex'); assert.equal(result.whitespace, 'normal');
    assert(result.gap >= 0 && result.gap <= 18 * scale, JSON.stringify(result));
    assert(result.left >= result.viewLeft && result.right <= result.viewRight + 1, 'Saved card must fit the code viewport: ' + JSON.stringify(result));
    return result;
  });
}

export async function checkViewedPersistence(page, widget, directory, path, writeFile) {
  const check = widget.getByRole('checkbox', { name: 'Файл просмотрен', exact: true });
  await check.click(); assert.equal(await check.getAttribute('aria-checked'), 'true');
  await page.reload();
  await page.waitForFunction(() => !document.querySelector('tg-git-changes')?.loading && !!document.querySelector('tg-git-changes')?.state);
  assert.equal(await check.getAttribute('aria-checked'), 'true', 'Viewed mark survives reload for the exact version');
  await writeFile(join(directory, path), 'public class VisibleFile { /* new version */ }\n');
  await widget.getByRole('button', { name: 'Перечитать группы', exact: true }).click();
  await page.waitForFunction(() => !document.querySelector('tg-git-changes')?.loading && !document.querySelector('tg-git-changes')?.parentLoading);
  assert.equal(await check.getAttribute('aria-checked'), 'false', 'A changed file is not silently considered reviewed');
}

export async function checkInlineAndFilter(page, widget, commentId) {
  const card = widget.locator(`.line-discussion .inline-comment[data-comment-id="${commentId}"]`); await card.waitFor();
  const style = await card.evaluate(node => ({ whiteSpace: getComputedStyle(node).whiteSpace,
    textSize: getComputedStyle(node.querySelector('.comment-text')).fontSize,
    border: getComputedStyle(node).borderLeftWidth, header: getComputedStyle(node.querySelector('header')).display,
    gap: node.querySelector('.comment-text').getBoundingClientRect().top - node.querySelector('header').getBoundingClientRect().bottom }));
  assert.equal(style.whiteSpace, 'normal'); assert.equal(style.textSize, '16px'); assert.equal(style.border, '3px'); assert.equal(style.header, 'flex'); assert(style.gap <= 18, JSON.stringify(style));
  await page.waitForFunction(() => !!document.querySelector('tg-git-changes')?.commentsIndex && !document.querySelector('tg-git-changes')?.commentsLoading);
  assert(await widget.locator('.file-comments-badge').count() > 0, 'A file with a saved comment has an indicator');
  const filter = widget.getByRole('combobox', { name: 'Тип файлов', exact: true });
  await filter.selectOption('comments');
  assert(await widget.locator('.file-select').evaluateAll(nodes => nodes.length > 0 && nodes.every(node => node.title === 'file.txt')), 'The complete file index drives the comments filter');
  await filter.selectOption('all');
}

export async function checkLostCommentResponse(page, widget, base, projectId, directory, output, assertNoGitReload) {
  const viewer = widget.locator('.file-viewer');
  await viewer.locator('.line-comment-trigger[data-side="New"][data-number="30"]').click();
  const editor = viewer.getByRole('textbox', { name: 'Текст замечания worktree', exact: true });
  const original = 'Исходный текст: проверить результат отправки без дубликата';
  const edited = 'Новый текст остаётся в черновике после подтверждения предыдущего';
  await editor.fill(original);
  let release, captured, originalRequest;
  const gate = new Promise(resolve => release = resolve), admitted = new Promise(resolve => captured = resolve);
  const pattern = '**/api/projects/*/git/review/comments';
  await page.route(pattern, async route => {
    if (route.request().method() !== 'POST') return route.continue();
    originalRequest = route.request().postDataJSON();
    const response = await route.fetch(); assert(response.ok()); captured(); await gate; await route.abort('failed');
  });
  const body = await viewer.elementHandle();
  await viewer.getByRole('button', { name: 'Сохранить замечание', exact: true }).click(); await admitted;
  assert.equal(await viewer.locator('.composer').getAttribute('aria-busy'), 'true');
  await viewer.getByRole('status', { name: 'Сохраняем замечание', exact: true }).waitFor();
  assert(await viewer.getByRole('button', { name: 'Отмена', exact: true }).isDisabled());
  await page.screenshot({ path: join(output, 'comment-send-busy.png'), fullPage: true });
  release(); await page.waitForFunction(() => !!document.querySelector('tg-git-changes')?.reviewPending && !document.querySelector('tg-git-changes')?.commentBusy);
  const recover = viewer.getByRole('button', { name: 'Проверить отправку комментария', exact: true }); await recover.waitFor();
  await editor.fill(edited); await page.unroute(pattern);
  const retried = page.waitForRequest(request => request.method() === 'POST' && new URL(request.url()).pathname.endsWith('/git/review/comments'));
  await recover.click(); const retry = (await retried).postDataJSON();
  assert.deepEqual(retry, originalRequest, 'Recovery submits only the original request ID and payload');
  await page.waitForFunction(() => !document.querySelector('tg-git-changes')?.reviewPending && !document.querySelector('tg-git-changes')?.commentBusy);
  assert.equal(await editor.inputValue(), edited, 'Recovery cannot discard text edited after unknown admission');
  assert(await body.evaluate(node => node.isConnected), 'Saving must not recreate the viewer');
  assertNoGitReload();
  await page.reload();
  await page.waitForFunction(() => !!document.querySelector('tg-git-changes')?.state && !document.querySelector('tg-git-changes')?.loading);
  assert.equal(await editor.inputValue(), edited, 'The newer draft must also survive page reload after replay');
  const saved = viewer.locator('.inline-comment').filter({ hasText: original }); await saved.waitFor();
  assert.equal(await saved.count(), 1);
  const history = await (await page.request.get(`${base}/api/projects/${projectId}/git/review/comments?${new URLSearchParams({ directory })}`)).json();
  assert.equal(history.items.filter(item => item.text === original).length, 1, 'A lost acknowledgement plus replay creates exactly one server record');
  assert(!history.items.some(item => item.text === edited), 'Edited draft must not be silently sent as recovery');
  await page.screenshot({ path: join(output, 'comment-inline-recovered.png'), fullPage: true });
  const comment = history.items.find(item => item.text === original);
  await viewer.locator('.composer').getByRole('button', { name: 'Отмена', exact: true }).click(); await body.dispose();
  return comment;
}

export async function checkReplyMarkdown(page, widget, comment, output) {
  const reply = '**Разбор замечания**\n\n- Первый пункт\n- Второй пункт\n\n```ts\nconst safe = true;\n```\n\n<script>globalThis.reviewMarkdownAttack = true</script>\n[опасная ссылка](javascript:alert(1))';
  const inject = item => item.id === comment.id ? { ...item, latestReply: { sequence: 1, jobId: '00000000-0000-0000-0000-000000000001', commentId: item.id, status: 'Answered', reply, error: null, chatId: null, completedAt: new Date().toISOString() } } : item;
  const filePattern = '**/api/projects/*/git/review/comments/file?*';
  const historyPattern = '**/api/projects/*/git/review/comments?*';
  const routeReply = async route => { const response = await route.fetch(), data = await response.json(); await route.fulfill({ response, json: { ...data, items: data.items.map(inject) } }); };
  await page.route(filePattern, routeReply); await page.route(historyPattern, routeReply);
  await widget.evaluate(node => node.loadFileComments());
  const inline = widget.locator(`.inline-comment[data-comment-id="${comment.id}"]`);
  assert.equal(await inline.locator('details[open] > summary').filter({ hasText: 'Ответ на замечание' }).count(), 1, 'Unresolved inline replies start expanded');
  assert.equal(await inline.locator('.markdown strong').innerText(), 'Разбор замечания');
  assert.equal(await inline.locator('.markdown li').count(), 2); assert((await inline.locator('.markdown pre code').innerText()).includes('const safe'));
  assert.equal(await inline.locator('.markdown script,.markdown img').count(), 0);
  assert.equal(await inline.locator('.markdown a[href^="javascript:"]').count(), 0);
  await widget.getByRole('button', { name: 'История и обработка замечаний', exact: true }).click();
  const card = page.locator(`.remark[data-comment-id="${comment.id}"]`); await card.waitFor();
  if (await card.getByRole('button', { name: 'Раскрыть замечание', exact: true }).count()) await card.getByRole('button', { name: 'Раскрыть замечание', exact: true }).click();
  await card.locator('app-markdown strong').waitFor();
  assert.equal(await card.locator('app-markdown li').count(), 2); assert.equal(await card.locator('app-markdown script').count(), 0);
  assert.equal(await card.locator('app-markdown a[href^="javascript:"]').count(), 0);
  assert.equal(await page.evaluate(() => !!globalThis.reviewMarkdownAttack), false);
  await responsiveEvidence(page, output, 'review-cards-markdown', card, async scale => {
    const result = await card.evaluate(node => ({ right: node.getBoundingClientRect().right, viewport: innerWidth,
      textSize: getComputedStyle(node.querySelector('.markdown-content')).fontSize,
      clipped: [...document.querySelectorAll('.review-toolbar button,.review-toolbar select,.remark-heading button')].filter(button => button.getClientRects().length && (button.scrollWidth > button.clientWidth + 3 || button.scrollHeight > button.clientHeight + 3)).map(button => button.getAttribute('aria-label') ?? button.textContent) }));
    assert(result.right <= result.viewport + 1, JSON.stringify(result)); assert.equal(result.textSize, `${16 * scale}px`); assert.deepEqual(result.clipped, []); return result;
  });
  const repliesPattern = `**/api/projects/*/git/review/comments/${comment.id}/replies`;
  await page.route(repliesPattern, async route => { const response = await route.fetch(); await route.fulfill({ response, json: { items: [inject(comment).latestReply], nextBefore: null } }); });
  await card.getByRole('button', { name: 'Исходная версия и история ответов', exact: true }).click();
  await card.locator('.historical-reply app-markdown strong').waitFor();
  assert.equal(await card.locator('.historical-reply app-markdown li').count(), 2);
  assert.equal(await card.locator('.historical-reply script,.historical-reply a[href^="javascript:"]').count(), 0);
  assert.equal(await page.evaluate(() => !!globalThis.reviewMarkdownAttack), false);
  await page.unroute(repliesPattern);
  await page.unroute(filePattern); await page.unroute(historyPattern);
  await card.getByRole('button', { name: 'Свернуть замечание', exact: true }).click();
  await card.locator('.remark-body').waitFor({ state: 'detached' });
  await card.getByRole('button', { name: 'Раскрыть замечание', exact: true }).waitFor();
  await page.getByRole('navigation', { name: 'Разделы рабочей копии', exact: true }).getByRole('button', { name: 'Изменения', exact: true }).click();
}
