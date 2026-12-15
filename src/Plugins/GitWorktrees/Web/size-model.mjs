import { samePath } from './catalog-model.mjs';
const number = new Intl.NumberFormat('ru-RU', { maximumFractionDigits: 1 });
export function formatSize(bytes) {
  if (!Number.isSafeInteger(bytes) || bytes < 0) return null;
  const units = ['Б', 'КиБ', 'МиБ', 'ГиБ', 'ТиБ', 'ПиБ'];
  let value = bytes, unit = 0;
  while (value >= 1024 && unit < units.length - 1) { value /= 1024; unit++; }
  return `${number.format(value)} ${units[unit]}`;
}
export function sizeFor(snapshot, path) { return snapshot?.worktrees?.find(row => samePath(row.path, path)); }
