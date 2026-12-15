import assert from 'node:assert/strict';
import { join } from 'node:path';
import { writeFile } from 'node:fs/promises';

export async function checkNormalWorkspace(page, output, name = 'normal-workspace', scale = 1) {
  const verifySystemClipboard = process.env.TODOGRAPH_VERIFY_SYSTEM_CLIPBOARD !== '0';
  const widget = page.locator('tg-git-changes');
  const snapshot = () => widget.evaluate(node => ({ draft: JSON.stringify(node.draft), selected: JSON.stringify(node.selected), width: node.navWidth, prefs: localStorage.getItem(node.navigationKey) }));
  const before = await snapshot();
  const evidence = await widget.evaluate(node => {
    const root = node.shadowRoot, box = selector => { const r = root.querySelector(selector).getBoundingClientRect(); return { width: r.width, height: r.height }; };
    return { viewport: { width: innerWidth, height: innerHeight }, rootSize: parseFloat(getComputedStyle(document.documentElement).fontSize),
      workspace: box('.workspace'), viewer: box('.file-viewer'), body: box('.viewer-body'), navigation: box('.file-navigation'),
      textSize: getComputedStyle(root.querySelector('table')).fontSize, expansionControls: root.querySelectorAll('dialog,.expand-workspace,.changes-surface').length,
      filePath: root.querySelector('.file-path').textContent, expectedPath: node.directory + '/' + node.currentFile().file.path,
      basename: node.currentFile().file.path.split('/').at(-1), header: root.querySelector('.file-header').textContent,
      parentLabel: root.querySelector('.parent-summary')?.textContent, parentRef: node.parentState?.baseRef?.replace(/^refs\/(heads|remotes)\//, '') };
  });
  assert.equal(evidence.expansionControls, 0, 'No expansion mode, dialog, placeholder or toggle');
  const expectedHeight = Math.max(36 * evidence.rootSize, evidence.viewport.height - 6 * evidence.rootSize);
  assert(Math.abs(evidence.viewer.height - expectedHeight) < 2, JSON.stringify(evidence));
  if (evidence.viewport.width > 1000) {
    assert(Math.abs(evidence.navigation.height - expectedHeight) < 2, 'Tree and Diff are taller immediately');
    const oldHeight = Math.min(72 * evidence.rootSize, Math.max(28 * evidence.rootSize, evidence.viewport.height - 17 * evidence.rootSize));
    assert(evidence.viewer.height >= oldHeight + 8 * evidence.rootSize, 'Ordinary panes must be materially taller than the rejected layout');
  }
  assert(evidence.body.height >= expectedHeight * .6, 'Actual code pane, not just the wrapper, must grow');
  assert.equal(evidence.textSize, `${14 * scale}px`);
  assert.equal(evidence.filePath, evidence.expectedPath);
  assert(!/Родительская ветка|merge-base|HEAD:|Сведения о сравнении/.test(evidence.header));
  if (evidence.parentRef) { assert(evidence.parentLabel.includes(evidence.parentRef)); assert(!evidence.header.includes(evidence.parentRef)); }
  // Only read the known value just written in this isolated Chrome context, never the previous clipboard.
  await page.context().grantPermissions(['clipboard-read', 'clipboard-write'], { origin: new URL(page.url()).origin });
  await page.bringToFront();
  if (verifySystemClipboard) await page.evaluate(() => navigator.clipboard.writeText('TodoGraph clipboard check pending'));
  await widget.evaluate(async node => { node.notice = ''; await node.updateComplete; });
  await page.evaluate(() => {
    const write = navigator.clipboard.writeText.bind(navigator.clipboard);
    globalThis.clipboardProbe = { calls: 0, done: false, restore: () => navigator.clipboard.writeText = write };
    navigator.clipboard.writeText = async text => {
      globalThis.clipboardProbe.calls++; globalThis.clipboardProbe.value = text; globalThis.clipboardProbe.focused = document.hasFocus();
      try { await write(text); globalThis.clipboardProbe.done = true; } catch (error) { globalThis.clipboardProbe.error = error.message; throw error; }
    };
  });
  await widget.getByRole('button', { name: 'Скопировать имя файла', exact: true }).click();
  await widget.getByText('Имя файла скопировано.', { exact: true }).waitFor();
  const probe = await page.evaluate(() => { const { restore, ...probe } = globalThis.clipboardProbe; restore(); delete globalThis.clipboardProbe; return probe; });
  await writeFile(join(output, name + '-clipboard.json'), JSON.stringify(probe, null, 2));
  assert.equal(probe.calls, 1); assert.equal(probe.value, evidence.basename); assert.equal(probe.done, true);
  // Playwright's waitForFunction tests a returned Promise as truthy; use an awaited async observation instead.
  const copied = verifySystemClipboard ? await page.evaluate(async expected => {
    for (let attempt = 0; attempt < 120; attempt++) {
      const actual = await navigator.clipboard.readText(); if (actual === expected) return actual;
      await new Promise(requestAnimationFrame);
    }
    return null;
  }, evidence.basename) : null;
  if (verifySystemClipboard) assert.equal(copied, evidence.basename, 'Copy basename with extension, not its directory or Diff');
  assert.deepEqual(await snapshot(), before, 'Copying must preserve live draft, selection, width and preferences');
  await widget.locator('.file-header').scrollIntoViewIfNeeded();
  await page.screenshot({ path: join(output, name + '.png'), fullPage: true });
  return { ...evidence, clipboardWrite: probe, systemClipboardRead: verifySystemClipboard ? { verified: true, value: copied } : { verified: false, reason: 'Explicitly excluded by the user after the standalone Chrome clipboard control returned empty for known direct writes.' }, draftAndPreferencesPreserved: true };
}
