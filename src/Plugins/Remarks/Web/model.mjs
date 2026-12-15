const ordinal = (left, right) => left < right ? -1 : left > right ? 1 : 0;
export const remarkIdentity = (sourceId, key) => JSON.stringify([sourceId, key]);
export function sourcePresentation(source) {
  let hash = 0;
  for (const character of source.id) hash = ((hash * 31) + character.charCodeAt(0)) >>> 0;
  const declared = source.snapshot?.presentation;
  return { label: declared?.label || source.title, kind: declared?.kind ?? 'other', icon: declared?.icon ?? 'chat_bubble_outline',
    tone: declared?.tone ?? ['blue', 'orange', 'green', 'purple'][hash % 4] };
}
export function remarkRows(sources) {
  return sources.flatMap(source => source.snapshot?.loaded ? source.snapshot.items.map(item => ({
    id: remarkIdentity(source.id, item.key), sourceId: source.id, connection: source.connection,
    presentation: sourcePresentation(source), item,
  })) : []).sort((left, right) => Date.parse(right.item.createdAt) - Date.parse(left.item.createdAt) || ordinal(left.sourceId, right.sourceId) || ordinal(left.item.key, right.item.key));
}
export const matchesRemark = (row, filter, showLocal) => (showLocal || row.presentation.kind !== 'local') &&
  (filter === 'all' || row.item.closedLocally === (filter === 'closed'));
export function remarkCounts(records, sources, discovery, showLocal) {
  const selected = sources.filter(source => showLocal || sourcePresentation(source).kind !== 'local');
  const items = selected.flatMap(source => source.snapshot?.items ?? []);
  // Unavailable/error/unknown sources are not invented empty successful results.
  const known = discovery.loaded && !discovery.error && records.every(record => {
    const source = sources.find(source => source.id === record.id);
    if (!showLocal && source && sourcePresentation(source).kind === 'local') return true;
    return record.state === 'ready' && !record.error && !!source?.snapshot?.loaded && !source.snapshot.hasMore && !source.error && !source.snapshot.error;
  });
  return { known, total: items.length, open: items.filter(item => !item.closedLocally).length, closed: items.filter(item => item.closedLocally).length };
}
