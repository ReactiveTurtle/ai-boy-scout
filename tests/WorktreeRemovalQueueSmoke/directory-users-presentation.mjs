import assert from 'node:assert/strict';

export async function directoryUsersPresentation(users) {
  const view = await users.evaluate(element => {
    const root = element.shadowRoot, result = element.result;
    const rows = selector => [...root.querySelectorAll(selector)].map(row => ({ pid: Number(row.dataset.pid), text: row.textContent }));
    return { processes: result.processes, external: rows('.directory-external-users > li'), diagnostic: rows('.directory-diagnostic li'),
      diagnosticNote: root.querySelector('.directory-diagnostic-heading')?.textContent ?? null,
      empty: root.querySelector('.directory-users-empty')?.textContent ?? null,
      oldInstruction: root.textContent.includes('Закройте связанную с копией программу вручную'),
      collapsed: root.querySelectorAll('details,summary').length };
  });
  for (const [flag, rows] of [[false, view.external], [true, view.diagnostic]]) {
    const expected = view.processes.filter(process => !!process.diagnosticProcess === flag);
    assert.deepEqual(rows.map(row => row.pid), expected.map(process => process.pid), 'Owner groups must keep their exact PIDs');
    for (const process of expected) {
      const text = rows.find(row => row.pid === process.pid).text;
      for (const value of [process.name, process.executable, process.error].filter(Boolean)) assert(text.includes(value), `Lost owner detail: ${value}`);
    }
  }
  assert.equal(view.oldInstruction, false, 'Manual guidance must be in one parent block');
  assert.equal(view.collapsed, 0, 'Process groups must remain open');
  if (view.diagnostic.length) assert(view.diagnosticNote.includes('Сама диагностика TodoGraph') && view.diagnosticNote.includes('Не закрывайте'));
  if (!view.external.length) assert(view.empty.includes('Внешние владельцы') && view.empty.includes('не подтверждение'));
  return { external: view.external.length, diagnostic: view.diagnostic.length, empty: view.empty, open: true };
}
