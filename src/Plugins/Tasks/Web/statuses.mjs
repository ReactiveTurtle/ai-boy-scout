export const defaultStatusColor = '#64748b';
export const validStatusColor = value => /^#[0-9a-f]{6}$/i.test(value ?? '');
const keys = new Intl.Collator('ru', { numeric: true, sensitivity: 'base' });
export function sortByStatus(rows, rules = []) {
  const positions = new Map(rules.map((rule, index) => [rule.id, index]));
  return [...rows].sort((a, b) => {
    const first = positions.get(a.issue.statusId) ?? -1, second = positions.get(b.issue.statusId) ?? -1;
    return first - second || (first === -1 && second === -1 ? keys.compare(a.issue.status, b.issue.status) : 0)
      || keys.compare(a.issue.key, b.issue.key) || keys.compare(a.issue.id, b.issue.id);
  });
}
export function statusBadge(color) {
  const background = validStatusColor(color) ? color.toLowerCase() : defaultStatusColor;
  const linear = [1, 3, 5].map(index => parseInt(background.slice(index, index + 2), 16) / 255).map(value => value <= .04045 ? value / 12.92 : ((value + .055) / 1.055) ** 2.4);
  const luminance = linear[0] * .2126 + linear[1] * .7152 + linear[2] * .0722;
  const foreground = (luminance + .05) / .05 >= 1.05 / (luminance + .05) ? '#000000' : '#ffffff';
  return { backgroundColor: background, color: foreground };
}
export function rebaseStatuses(draft, latest) {
  const old = new Map(draft.map(row => [row.id, row]));
  const known = new Map(latest.map(row => [row.id, row]));
  return [...latest.filter(row => !old.has(row.id)), ...draft.filter(row => known.has(row.id)).map(row => ({ ...known.get(row.id), color: row.color, ...(typeof row.terminal === 'boolean' ? { terminal: row.terminal } : {}) }))];
}
