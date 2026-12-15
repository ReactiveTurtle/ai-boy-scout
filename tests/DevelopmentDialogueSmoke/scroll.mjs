import assert from 'node:assert/strict';

// Runs only against the isolated HTTP fixture, never the installed read-only application.
export async function verifyScroll(page, chat, { base, projectId, directory }) {
  const endpoint = `${base}/api/plugins/development-chat/projects/${projectId}/dialog`;
  const bottom = () => page.waitForFunction(() => {
    const stream = document.querySelector('tg-development-chat')?.shadowRoot.querySelector('.transcript');
    return stream && stream.scrollHeight > stream.clientHeight && Math.abs(stream.scrollHeight - stream.scrollTop - stream.clientHeight) <= 2;
  });
  const frame = () => chat.evaluate(host => {
    const root = host.shadowRoot, box = node => { const r = node.getBoundingClientRect(); return { top: r.top, bottom: r.bottom, height: r.height }; };
    return { dialog: box(root.querySelector('.dialog')), header: box(root.querySelector('.chat-header')), composer: box(root.querySelector('.composer')) };
  });
  async function append(text) {
    const response = await page.request.post(endpoint, { data: { requestId: crypto.randomUUID(), directory, expectedRunId: null, model: 'fixture/model', text } });
    assert(response.ok(), await response.text()); const receipt = await response.json();
    await page.waitForFunction(id => document.querySelector('tg-development-chat')?.state?.messages.some(item => item.id === id), receipt.messageId);
  }
  await bottom(); const original = await frame();
  assert(original.composer.bottom <= await page.evaluate(() => innerHeight), 'Composer is inside viewport');
  await append('Проверка автопрокрутки: новый результат внизу.\n' + 'Строка длинного ответа.\n'.repeat(30));
  await bottom(); assert.deepEqual(await frame(), original, 'Messages do not grow or shift the chat frame');
  const stream = chat.locator('.transcript');
  await stream.evaluate(node => { node.scrollTop = 0; });
  await page.waitForFunction(() => document.querySelector('tg-development-chat')?.following === false);
  const top = await stream.evaluate(node => node.scrollTop);
  await append('Пока читаем историю, новый ответ не должен сбрасывать прокрутку.');
  assert(Math.abs(await stream.evaluate(node => node.scrollTop) - top) <= 2);
  const latest = chat.getByRole('button', { name: 'К последним сообщениям', exact: true });
  assert(await latest.evaluate(node => {
    const button = node.getBoundingClientRect(), content = node.parentElement.querySelector('.messages').getBoundingClientRect();
    return getComputedStyle(node).position === 'absolute' && button.left >= content.right;
  }), 'Floating return button is in the gutter, not over message text');
  await latest.click(); await bottom();
  let release, arrived;
  const held = new Promise(resolve => release = resolve), intercepted = new Promise(resolve => arrived = resolve);
  await page.route('**/api/plugins/development-chat/**/dialog?*', async route => { arrived(); await held; await route.continue(); }, { times: 1 });
  const beforeRefresh = await frame();
  await chat.evaluate(host => { void host.load(); }); await intercepted;
  await chat.getByRole('status', { name: 'Обновление чата', exact: true }).waitFor();
  assert.deepEqual(await frame(), beforeRefresh, 'Background loading indicator does not move header/composer');
  release();
  await page.waitForFunction(() => document.querySelector('tg-development-chat')?.loading === false);
  await bottom(); assert.deepEqual(await frame(), beforeRefresh);
  return { initialBottom: true, newMessageBottom: true, preservesHistoryPosition: true, stableRefreshFrame: true };
}
