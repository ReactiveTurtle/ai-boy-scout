import assert from 'node:assert/strict';
import { join } from 'node:path';

// Observe native write completion, not the user's existing clipboard contents.
// Denial and a delayed completion are explicitly controlled browser fixtures.
export async function checkPushCopy(page, context, push, output) {
  await context.grantPermissions(['clipboard-write'], { origin: new URL(page.url()).origin });
  await page.bringToFront();
  const branch = await push.evaluate(node => node.branchName);
  assert(branch, 'An observed branch is required');
  await page.evaluate(() => {
    const clipboard = navigator.clipboard, descriptor = Object.getOwnPropertyDescriptor(clipboard, 'writeText');
    const nativeWrite = clipboard.writeText.bind(clipboard);
    window.pushCopyProbe = { mode: 'native', calls: [], completed: [], restore() { if (descriptor) Object.defineProperty(clipboard, 'writeText', descriptor); else delete clipboard.writeText; } };
    Object.defineProperty(clipboard, 'writeText', { configurable: true, value: async text => {
      const probe = window.pushCopyProbe; probe.calls.push(text);
      if (probe.mode === 'denied') throw new DOMException('Fixture: clipboard permission denied', 'NotAllowedError');
      if (probe.mode === 'delayed') { await new Promise(resolve => probe.release = resolve); return; }
      await nativeWrite(text); probe.completed.push(text);
    } });
  });
  try {
    const copy = push.getByRole('button', { name: 'Скопировать имя ветки', exact: true });
    await copy.focus(); await page.keyboard.press('Enter');
    await push.getByRole('status').filter({ hasText: 'Имя ветки скопировано.' }).waitFor();
    assert.deepEqual(await page.evaluate(() => window.pushCopyProbe.completed), [branch], 'Native write resolved with the full branch, without refs/heads');
    await page.screenshot({ path: join(output, 'push-copy-success.png'), fullPage: true });
    const before = await push.evaluate(node => ({ remote: node.remote, token: node.preview?.token ?? null }));
    await page.evaluate(() => window.pushCopyProbe.mode = 'denied');
    await copy.click();
    await push.getByRole('alert').filter({ hasText: 'Не удалось скопировать имя ветки.' }).waitFor();
    assert.equal(await push.getByRole('status').filter({ hasText: 'Имя ветки скопировано.' }).count(), 0, 'Denial is not a copied state');
    assert.deepEqual(await push.evaluate(node => ({ remote: node.remote, token: node.preview?.token ?? null })), before, 'Copy error preserves push context');
    assert(await push.locator('.push-footer .primary').isEnabled(), 'Clipboard denial does not block Git preparation');
    await page.screenshot({ path: join(output, 'push-copy-denied.png'), fullPage: true });
    await page.evaluate(() => window.pushCopyProbe.mode = 'native');
    await copy.click(); await push.getByRole('status').filter({ hasText: 'Имя ветки скопировано.' }).waitFor();
    assert.deepEqual(await page.evaluate(() => window.pushCopyProbe.completed), [branch, branch], 'Retry performs another native write');
    await page.evaluate(() => window.pushCopyProbe.mode = 'delayed');
    await copy.click();
    assert(await copy.isDisabled(), 'Duplicate copy is disabled until completion');
    await push.evaluate(node => node.load());
    await page.evaluate(() => window.pushCopyProbe.release());
    await page.waitForFunction(() => {
      const node = document.querySelector('tg-git-commit')?.shadowRoot.querySelector('tg-git-push');
      return node?.options && !node.loading && node.copyState === '';
    });
    assert.equal(await push.locator('.branch-copy-status').count(), 0, 'Late clipboard response does not mark a new context as copied');
    return { branch, nativeWrites: await page.evaluate(() => window.pushCopyProbe.completed), denied: true, retry: true, lateResponseDiscarded: true, clipboardRead: false };
  } finally {
    await page.evaluate(() => { window.pushCopyProbe.restore(); delete window.pushCopyProbe; });
  }
}
