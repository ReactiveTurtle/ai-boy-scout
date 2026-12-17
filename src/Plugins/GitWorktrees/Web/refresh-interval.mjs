// The catalog envelope owns this interval; size measurement has a separate schedule.
export function refreshInterval(seconds) {
  if (!Number.isFinite(seconds) || seconds <= 0) return null;
  const [value, unit] = seconds % 3600 === 0 ? [seconds / 3600, 'ч']
    : seconds % 60 === 0 ? [seconds / 60, 'мин'] : [seconds, 'с'];
  return `${value.toLocaleString('ru-RU')} ${unit}`;
}
