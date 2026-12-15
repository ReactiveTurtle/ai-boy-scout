import assert from 'node:assert/strict';

export async function checkTreeRows(widget, scale = 1) {
  const result = await widget.evaluate(node => {
    const root = node.shadowRoot;
    return {
      rows: [...root.querySelectorAll('.file-entry')].map(row => {
        const button = row.querySelector('.file-select'), name = row.querySelector('.file-name'), tail = name.querySelector('.name-end'), delta = row.querySelector('.delta');
        const rect = name.getBoundingClientRect(), counters = delta?.getBoundingClientRect();
        return { path: button.title, text: name.textContent, label: button.getAttribute('aria-label'), nameWidth: rect.width, nameHeight: rect.height,
          rowHeight: row.getBoundingClientRect().height, whiteSpace: getComputedStyle(name).whiteSpace, size: getComputedStyle(name).fontSize,
          tail: tail?.textContent, tailVisible: !tail || tail.scrollWidth <= tail.clientWidth + 1,
          partsOnSameLine: !tail || Math.abs(tail.getBoundingClientRect().top - name.querySelector('.name-start').getBoundingClientRect().top) < 1,
          counterAligned: !counters || counters.left >= rect.right - 1 && Math.abs(counters.top + counters.height / 2 - rect.top - rect.height / 2) < 1 };
      }),
      folders: [...root.querySelectorAll('.folder-toggle')].map(button => ({ path: button.title, label: button.getAttribute('aria-label'),
        height: button.getBoundingClientRect().height, whiteSpace: getComputedStyle(button.querySelector('.folder-name')).whiteSpace })),
      pageOverflow: document.documentElement.scrollWidth > innerWidth + 1
    };
  });
  assert.equal(result.pageOverflow, false);
  assert(result.rows.length > 0, 'Tree check must contain real file rows');
  for (const row of result.rows) {
    assert.equal(row.whiteSpace, 'nowrap', row.path); assert.equal(row.size, `${14 * scale}px`, row.path);
    assert(row.nameWidth >= 112 * scale - 1 && row.nameHeight <= 22 * scale && row.rowHeight <= 32 * scale + 1 && row.counterAligned && row.tailVisible && row.partsOnSameLine, JSON.stringify(row));
    assert(row.path.endsWith(row.text), 'Unabridged text remains in DOM/title: ' + row.path);
    assert(row.label.endsWith(row.path), 'Full path remains accessible');
    if (row.text.includes('.') && !row.text.startsWith('.')) assert(row.tail?.includes('.'), 'Extension must stay outside the ellipsis: ' + row.path);
  }
  assert(result.folders.every(folder => folder.height <= 30 * scale + 1 && folder.whiteSpace === 'nowrap' && folder.label === folder.path), 'Folders must not wrap or lose full path');
  return result;
}

export async function checkPluginIcons(page) {
  await page.evaluate(async () => { await document.fonts.load('400 20px "Material Symbols Rounded"'); await document.fonts.ready; });
  const icons = await page.evaluate(() => {
    const found = new Map();
    for (const widget of document.querySelectorAll('tg-git-changes,tg-git-commit')) {
      [...widget.shadowRoot.querySelectorAll('.material-symbols-rounded')].forEach((node, index) => {
        if (node.getClientRects().length && !found.has(node.textContent)) found.set(node.textContent, { widget: widget.localName, index, glyph: node.textContent, family: getComputedStyle(node).fontFamily, hidden: node.getAttribute('aria-hidden') });
      });
    }
    return [...found.values()];
  });
  assert(icons.some(icon => icon.glyph === 'folder_open') && icons.some(icon => icon.glyph === 'commit') && icons.some(icon => icon.glyph === 'search'), 'Exercise both actual plugins');
  const session = await page.context().newCDPSession(page), results = [];
  try {
    await session.send('DOM.enable'); await session.send('CSS.enable'); await session.send('DOM.getDocument', { depth: -1, pierce: true });
    for (const icon of icons) {
      assert.match(icon.family, /Material Symbols Rounded/); assert.equal(icon.hidden, 'true');
      const { result } = await session.send('Runtime.evaluate', { expression: `document.querySelector(${JSON.stringify(icon.widget)}).shadowRoot.querySelectorAll('.material-symbols-rounded')[${icon.index}]` });
      try {
        const { nodeId } = await session.send('DOM.requestNode', { objectId: result.objectId });
        const { fonts } = await session.send('CSS.getPlatformFontsForNode', { nodeId });
        assert(fonts.some(font => font.isCustomFont && /Material Symbols Rounded/.test(font.familyName) && font.glyphCount === 1), icon.glyph + ': ' + JSON.stringify(fonts));
        results.push({ ...icon, fonts });
      } finally { await session.send('Runtime.releaseObject', { objectId: result.objectId }); }
    }
    return results;
  } finally { await session.detach(); }
}

export async function checkCompactViewer(widget, scale = 1) {
  const before = await widget.evaluate(node => {
    const root = node.shadowRoot, viewer = root.querySelector('.file-viewer'), body = root.querySelector('.viewer-body');
    return { chromeHeight: body.getBoundingClientRect().top - viewer.getBoundingClientRect().top,
      wide: innerWidth > 1000, disclosureCount: root.querySelectorAll('.comparison-info,.comparison-label,.parent-evidence').length,
      emptyGroups: [...root.querySelectorAll('.empty-group')].map(group => ({ height: group.getBoundingClientRect().height, text: group.textContent.trim(), paragraphs: group.querySelectorAll('p').length })) };
  });
  assert.equal(before.disclosureCount, 0, 'File information has no comparison disclosure or parent metadata');
  assert(before.chromeHeight <= (before.wide ? 160 : 280) * scale, JSON.stringify(before));
  assert(before.emptyGroups.every(group => group.height <= 40 * scale && group.paragraphs === 0 && /0/.test(group.text)), 'Empty groups stay one compact row, without duplicate paragraphs');
  assert(await widget.locator('.file-path').isVisible(), 'Full path is visible without expanding anything');
  return before;
}

export async function checkLineComposer(widget, scale = 1) {
  const result = await widget.evaluate(node => {
    const root = node.shadowRoot, row = root.querySelector('.line-composer'), selected = root.querySelector('.comment-target'), form = row?.querySelector('.composer'), editor = form?.querySelector('textarea');
    if (!form || !selected || !editor) return null;
    const formRect = form.getBoundingClientRect(), editorRect = editor.getBoundingClientRect();
    return { adjacent: row.previousElementSibling === selected, pressed: root.querySelectorAll('.line-comment-trigger[aria-pressed=true]').length,
      selectedBackground: getComputedStyle(selected.querySelector('td')).backgroundColor, heading: form.querySelector('.composer-heading').textContent,
      border: getComputedStyle(form).borderTopWidth, radius: getComputedStyle(form).borderRadius, editorSize: getComputedStyle(editor).fontSize,
      editorInside: editorRect.left >= formRect.left && editorRect.right <= formRect.right,
      focused: root.activeElement === editor, clipped: [...form.querySelectorAll('button')].some(button => button.scrollWidth > button.clientWidth + 3),
      side: node.draft.line.side, number: node.draft.line.number };
  });
  assert(result?.adjacent && result.pressed === 1, JSON.stringify(result));
  assert.equal(result.selectedBackground, 'rgb(234, 242, 255)');
  assert(!result.heading.includes('Parent') && result.heading.includes(`Замечание к строке ${result.number}`));
  assert.equal(result.border, '1px'); assert.equal(result.radius, '8px');
  assert.equal(result.editorSize, `${16 * scale}px`);
  assert(result.editorInside && !result.clipped, JSON.stringify(result));
  return result;
}
