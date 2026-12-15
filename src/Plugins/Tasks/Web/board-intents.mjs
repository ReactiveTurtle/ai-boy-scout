// Owner-local browser cutover. Keep the old address/history and never POST on import.
// Rebase only exact known Jira settings routes; native worktree routes keep their project.
export function importBoardIntent(key, legacyKey, paths, nativeProject = null) {
  if (!legacyKey || sessionStorage.getItem(key + ':legacy-imported')) return;
  const pendingText = sessionStorage.getItem(legacyKey);
  if (pendingText && !sessionStorage.getItem(key)) {
    const pending = JSON.parse(pendingText), target = paths.get(pending.path);
    if (!target) throw new Error('Неизвестный адрес прежнего действия. Исходная запись сохранена.');
    sessionStorage.setItem(key, JSON.stringify({ ...pending, originalPath: pending.originalPath ?? pending.path, path: target }));
  }
  const draftText = sessionStorage.getItem(legacyKey + ':draft');
  if (draftText && !sessionStorage.getItem(key + ':draft')) {
    const draft = JSON.parse(draftText);
    sessionStorage.setItem(key + ':draft', JSON.stringify(nativeProject ? { ...draft, project: nativeProject } : draft));
  }
  sessionStorage.setItem(key + ':legacy-imported', 'true');
}
