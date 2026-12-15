// Archive rows come from the same owner's durable queue, not Directory.Exists or
// a missing Git row. A new copy at the same path never consumes an old archive.
export function archiveRows(items) {
  const settled = job => ['Completed', 'Canceled'].includes(job.state) || job.archiveOnly && job.state === 'Failed' || job.state === 'Continued' && (items ?? []).some(next => next.requestId === job.recovery?.continuedBy && next.recoveryOf === job.requestId && next.state === 'Completed');
  return (items ?? []).filter(job => settled(job) && !job.permanent && !job.cleanupMissing)
    .flatMap(job => (job.archive?.archives ?? []).filter(file => file.path && !['Deleted', 'Missing'].includes(file.retention?.state))
      .map(file => ({ path: job.directory, branch: job.branch, head: job.head, exists: false, isMainWorktree: false,
        archive: { ...file, removalId: job.requestId }, key: 'archive:' + file.id })));
}
export function withArchives(inventory, items) {
  if (!inventory) return null;
  const key = path => { const value = String(path).replaceAll('\\', '/').replace(/\/+$/, ''); return /^[a-z]:\//i.test(value) || value.startsWith('//') ? value.toLowerCase() : value; };
  // A completed owner restore is newer presence evidence than an older catalog.
  // Use it only until the catalog catches up; never turn historical restoredAt
  // into permanent presence, or override a later confirmed worktree deletion.
  const observed = Date.parse(inventory.observedAt), restored = new Map(), removed = new Map();
  for (const job of items ?? []) {
    const address = key(job.directory);
    if (job.state === 'Completed' && !job.archiveOnly && (job.permanent || job.archiveWorktree || job.cleanupMissing)) {
      const time = Date.parse(job.createdAt); if (time > (removed.get(address) ?? -Infinity)) removed.set(address, time);
    }
    for (const file of job.archive?.archives ?? []) for (const command of file.commands ?? []) {
      if (command.action !== 'restore' || command.state !== 'Completed' || !file.restoredAt) continue;
      const time = Date.parse(command.finishedAt);
      if (Number.isFinite(observed) && time > observed && time > (restored.get(address)?.time ?? -Infinity)) restored.set(address, { job, time });
    }
  }
  for (const [address, value] of restored) if ((removed.get(address) ?? -Infinity) > value.time) restored.delete(address);
  const restoredTree = ({ job, time }) => ({ path: job.directory, branch: job.branch, head: job.head, exists: true, isMainWorktree: false,
    locked: false, prunable: false, restorationPending: true, restoredObservedAt: new Date(time).toISOString(),
    summary: { state: 'Pending', accessible: true }, key: job.directory });
  const groups = new Map();
  for (const row of archiveRows(items)) { const address = key(row.path); if (!groups.has(address)) groups.set(address, []); groups.get(address).push(row); }
  const sorted = rows => rows.sort((a, b) => Number(b.archive.complete) - Number(a.archive.complete) || Date.parse(b.archive.createdAt) - Date.parse(a.archive.createdAt));
  for (const rows of groups.values()) sorted(rows);
  const live = inventory.worktrees.map(tree => {
    const address = key(tree.path), archives = groups.get(address) ?? [], evidence = restored.get(address);
    groups.delete(address); restored.delete(address);
    return { ...(!tree.exists && evidence ? restoredTree(evidence) : tree), key: tree.path, savedArchives: archives.map(row => ({...row.archive,branch:row.branch})) };
  });
  const retained = [...groups.entries()].map(([address, rows]) => {
    const evidence = restored.get(address); restored.delete(address);
    return { ...(evidence ? restoredTree(evidence) : rows[0]), savedArchives: rows.map(row => row.archive) };
  });
  for (const evidence of restored.values()) retained.push({ ...restoredTree(evidence), savedArchives: [] });
  return { ...inventory, worktrees: [...live, ...retained] };
}

export function archiveResultsChanged(before, after) {
  if (!before) return false;
  const previous = new Map(before.map(job => [job.requestId, job]));
  const commands = new Map(before.flatMap(job => (job.archive?.archives ?? []).flatMap(file => (file.commands ?? []).map(command => [command.requestId, command.state]))));
  return (after ?? []).some(job => job.state === 'Completed' && previous.has(job.requestId) && previous.get(job.requestId).state !== 'Completed' ||
    (job.archive?.archives ?? []).some(file => (file.commands ?? []).some(command => command.action === 'restore' && command.state === 'Completed' && commands.get(command.requestId) !== 'Completed')));
}
export function archiveHint(file, now = Date.now()) {
  if (['Missing', 'NotCreated'].includes(file.availability?.state)) return file.availability.message;
  const created = Date.parse(file.createdAt), deadline = Date.parse(file.keepUntil);
  if (!Number.isFinite(created) || !Number.isFinite(deadline) || deadline <= created) return 'Срок хранения архива не подтверждён. Перечитайте состояние; автоматическое удаление не обещается.';
  const days = Math.round((deadline - created) / 86400000);
  const date = new Date(deadline).toLocaleString('ru-RU');
  const policy = `Срок хранения архива — ${days} дн. Закреплённая дата: ${date}. `;
  const state = file.retention?.state;
  if (state === 'Protected') return policy + 'Автоудаление приостановлено: сначала нужно подтвердить исход действия с архивом.';
  if (state === 'Kept') return policy + 'Автоудаление отменено пользователем; архив сохраняется.';
  if (state === 'Deferred' || ['AwaitingDelivery', 'AwaitingDecision', 'ApplyingDecision'].includes(state) || file.retention?.cancellationPending)
    return policy + 'Очистка отложена или ожидает решения. Архив пока не удаляется.';
  if (file.availability?.state === 'Unverified') return policy + 'Автоудаление не подтверждено: исходный отпечаток ZIP не сохранён.';
  if (!['Scheduled', 'Ready', 'Deleting'].includes(state)) return policy + 'Состояние автоочистки не подтверждено; перечитайте архив.';
  return policy + (deadline > now ? `Архив будет удалён автоматически после этой даты. Осталось ${Math.ceil((deadline - now) / 86400000)} дн.` : 'Срок хранения истёк. Архив будет удалён при ближайшей успешной автоочистке, когда плагин и проект доступны.');
}
export function archiveStatusHint(file, now = Date.now()) {
  return archiveHint(file, now);
}
export function archivePresentation(file, now = Date.now()) {
  const state = file.availability?.state;
  const problem = ({ Missing: ['Архив отсутствует', 'warning'], NotCreated: ['Архив не создан', 'warning'],
    Unavailable: ['ZIP недоступен', 'warning'], Unverified: ['Архив не проверен', 'warning'] })[state];
  if (state !== 'Present') return { label: problem?.[0] ?? 'Наличие ZIP не проверено', icon: problem?.[1] ?? 'help', tone: 'incomplete',
    hasFile: state === 'Unverified', message: (file.availability?.message ?? 'Наличие файла ZIP ещё не проверено. Перечитайте состояние архива.') +
      (state === 'Unverified' ? '\n\n' + archiveStatusHint(file, now) : '') };
  return { label: 'В архиве', icon: 'inventory_2', tone: 'archived', hasFile: true,
    message: 'Файл ZIP найден. Перед действием проверяется его контрольная сумма SHA-256.\n\n' + archiveStatusHint(file, now) };
}
