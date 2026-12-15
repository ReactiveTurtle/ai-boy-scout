// Presentation only: never reorder or modify the persisted snapshot.
export const positionText = position => `${position.new_path ?? position.old_path ?? 'Файл не указан'} · было ${position.old_line ?? '—'} / стало ${position.new_line ?? '—'}${position.line_range ? ' · диапазон строк' : ''}`;
export const samePosition = (left, right) => !!left && !!right && JSON.stringify(left) === JSON.stringify(right);

// Original anchor only: neither current published nor working code is a fallback.
export function originalCommentCode(item, discussion, note, { fullRange = false } = {}) {
  const position = note.position;
  if (!position) return null;
  const old = position.new_line == null, side = old ? 'Old' : 'New';
  const path = old ? position.old_path : position.new_path;
  const revision = old ? position.base_sha : position.head_sha;
  const lineKey = old ? 'old_line' : 'new_line';
  const start = position.line_range ? position.line_range.start?.[lineKey] : position[lineKey];
  const end = position.line_range ? position.line_range.end?.[lineKey] : start;
  const snapshot = item.codeContexts?.[discussion.id]?.snapshot;
  const anchor = snapshot?.anchors?.find(anchor => anchor.side === side && anchor.noteIds?.includes(note.id) && anchor.commented?.path === path && anchor.commented.revision === revision);
  const file = anchor?.commented;
  if (!file || file.state !== 'Ready' || typeof file.excerpt !== 'string' || !Number.isInteger(file.firstLine) || file.firstLine < 1 ||
    !Number.isInteger(start) || start < 1 || !Number.isInteger(end) || end < start) return { path, revision, start, end, side, warning: file?.warning ?? snapshot?.warning ?? 'Исходный фрагмент недоступен. Проверьте файл этой версии по ссылке; текущий код не подставляем.' };
  const lines = file.excerpt.split('\n'), last = file.firstLine + lines.length - 1;
  if (start < file.firstLine || end > last) return { path, revision, start, end, side, warning: 'Точный исходный диапазон не подтверждён. Другую версию кода не подставляем.' };
  const from = fullRange ? start : Math.max(file.firstLine, start - 2), to = fullRange ? end : Math.min(last, Math.max(end, start) + 2, from + 11);
  return { path, revision, start, end, side, limited: to < end,
    lines: lines.slice(from - file.firstLine, to - file.firstLine + 1).map((text, index) => ({ number: from + index, text, selected: from + index >= start && from + index <= end })) };
}
