const states = {
  active: { label: 'Активный', icon: 'play_circle', order: 0 },
  future: { label: 'Будущий', icon: 'schedule', order: 1 },
  closed: { label: 'Завершён', icon: 'check_circle', order: 2 },
};
// null/invalid metadata never means confirmed absence; no inference from dates/status.
export function sprintRows(info) {
  if (!info || info.error || !Array.isArray(info.items) || info.items.length > 64 || info.items.some(row => !row || !Object.hasOwn(states, row.state) || typeof row.name !== 'string' || !row.name.trim() || !Number.isInteger(row.id) || row.id <= 0)
    || new Set(info.items.map(row => row.id)).size !== info.items.length) return null;
  return info.items.map(row => ({ ...row, ...states[row.state] })).sort((a, b) => a.order - b.order || a.id - b.id);
}
