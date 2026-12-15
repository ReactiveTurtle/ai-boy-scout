// Release metadata belongs to the exact package version, never the installation.
// Both catalog ViewModels use one UTC calendar interpretation; old packages stay unknown.
const releaseDateFormat = new Intl.DateTimeFormat('ru-RU', { day: '2-digit', month: '2-digit', year: 'numeric', timeZone: 'UTC' });
export function pluginReleaseDate(value: string | null | undefined): string | null {
  if (!value) return null;
  const date = new Date(value);
  return Number.isFinite(date.getTime()) ? releaseDateFormat.format(date) : null;
}
