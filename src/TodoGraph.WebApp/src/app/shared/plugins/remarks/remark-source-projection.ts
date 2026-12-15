import type { RemarkCode, RemarkScope, RemarkSourceSnapshot, SourceRemark } from './remark-source.interface';

// GitLab's persisted MR snapshot is bounded at 64 MiB; code files at 256 KiB.
// Oversized/malformed updates fail as a whole: never truncate a human comment.
const maxCharacters = 64 * 1024 * 1024;
const object = (value: unknown): Record<string, unknown> => {
  if (!value || typeof value !== 'object' || Array.isArray(value)) throw new Error('Invalid remarks object');
  return value as Record<string, unknown>;
};
const text = (value: unknown, maximum: number): string => {
  if (typeof value !== 'string' || value.length > maximum || value.includes('\0')) throw new Error('Invalid remarks text');
  return value;
};
const nullableText = (value: unknown, maximum: number): string | null => value === null ? null : text(value, maximum);
const flag = (value: unknown): boolean => { if (typeof value !== 'boolean') throw new Error('Invalid remarks flag'); return value; };
const timestamp = (value: unknown): string => {
  const result = text(value, 64);
  if (!/^\d{4}-\d{2}-\d{2}T/.test(result) || !Number.isFinite(Date.parse(result))) throw new Error('Invalid remarks timestamp');
  return result;
};

export function sameRemarkScope(left: unknown, right: RemarkScope): boolean {
  if (!left || typeof left !== 'object') return false;
  const scope = left as Partial<RemarkScope>;
  return scope.projectId === right.projectId && scope.directory === right.directory && scope.epoch === right.epoch;
}

/** Copy only UI fields; never preserve plugin-supplied HTML, commands or identity. */
export function remarkSourceProjection(value: unknown, expected: RemarkScope): RemarkSourceSnapshot | null {
  const input = object(value);
  if (!sameRemarkScope(input['scope'], expected)) return null; // Late response for another context.
  if (!Array.isArray(input['items']) || input['items'].length > 100_000) throw new Error('Invalid remarks list');
  const keys = new Set<string>(); let characters = 0;
  const items = input['items'].map((raw): SourceRemark => {
    const row = object(raw), key = text(row['key'], 512);
    if (!key || keys.has(key)) throw new Error('Duplicate remarks key'); keys.add(key);
    const body = text(row['text'], maxCharacters), status = object(row['status']);
    const format = row['format'], tone = status['tone'];
    if (format !== 'plain' && format !== 'markdown' || typeof tone !== 'string' || !['neutral', 'pending', 'success', 'error'].includes(tone)) throw new Error('Invalid remarks presentation');
    let code: RemarkCode | null = null;
    if (row['code'] !== null) {
      const source = object(row['code']);
      if (source['state'] === 'ready') {
        if (!Number.isSafeInteger(source['firstLine']) || Number(source['firstLine']) < 1) throw new Error('Invalid remarks line');
        code = { state: 'ready', path: text(source['path'], 4096), text: text(source['text'], 256 * 1024), firstLine: Number(source['firstLine']) };
      } else if (source['state'] === 'loading' || source['state'] === 'unavailable') code = { state: source['state'], message: text(source['message'], 8000) };
      else throw new Error('Invalid remarks code state');
    }
    const item: SourceRemark = { key, createdAt: timestamp(row['createdAt']), text: body, format, author: nullableText(row['author'], 512),
      path: nullableText(row['path'], 4096), lineLabel: nullableText(row['lineLabel'], 512), closedLocally: flag(row['closedLocally']),
      status: { label: text(status['label'], 512), tone: tone as SourceRemark['status']['tone'] },
      externalStatus: nullableText(row['externalStatus'], 512), hasAnalysis: flag(row['hasAnalysis']), code };
    characters += [key, item.createdAt, body, item.author, item.path, item.lineLabel, item.status.label, item.externalStatus,
      code?.state === 'ready' ? code.path + code.text : code?.message].reduce((count, value) => count + (value?.length ?? 0), 0);
    if (characters > maxCharacters) throw new Error('Remarks projection exceeds budget');
    return item;
  });
  const loaded = flag(input['loaded']), loading = flag(input['loading']), hasMore = flag(input['hasMore']);
  const updatedAt = input['updatedAt'] === null ? null : timestamp(input['updatedAt']);
  if (!loaded && (updatedAt !== null || items.length || hasMore) || loaded && updatedAt === null) throw new Error('Unconfirmed remarks state');
  return { scope: { ...expected }, loaded, loading, error: nullableText(input['error'], 8000), updatedAt, items, hasMore };
}
