import { applyPatch, diffArrays } from 'diff';

interface AnchorLine { side: string; number: number; endNumber?: number | null; text: string; }
interface AnchorComment { id: string; target: { path: string; oldPath?: string | null; comparison: string; line: AnchorLine | null }; }
interface AnchorDetail { comment: AnchorComment; patch: string | null; }
export interface CommentLineSources { state: string; reason: string | null; originalBase: string | null; currentText: string | null; currentPath: string | null; observedAt: string; }
export interface CommentLineSourceRequest { directory: string; comparison: string; path: string; oldPath: string | null; side: string; originalBaseBlob: string | null; }
export interface CommentLineRelevance { state: 'Current' | 'Outdated' | 'Unknown'; label: string; reason: string; currentNumber?: number; currentEndNumber?: number; }
export const unknownLineRelevance = (reason = 'Текущие строки ещё не проверены.'): CommentLineRelevance => ({ state: 'Unknown', label: 'Актуальность не проверена', reason });
const normalized = (text: string) => text.replace(/\r\n/g, '\n');
const lines = (text: string) => { const result = normalized(text).split('\n'); if (result.at(-1) === '') result.pop(); return result; };
const occurrences = (source: string[], fragment: string[]) => {
  const matches: number[] = [];
  for (let start = 0; start <= source.length - fragment.length; start++) {
    if (fragment.every((line, offset) => source[start + offset] === line)) matches.push(start);
    if (matches.length > 1) break;
  }
  return matches;
};
export function commentLineSourceRequest(detail: AnchorDetail, directory: string): CommentLineSourceRequest {
  const { target } = detail.comment;
  const hash = detail.patch?.match(/^index ([a-fA-F0-9]+)\.\.[a-fA-F0-9]+(?: |$)/m)?.[1];
  if (!target.line || !hash || !/^[a-fA-F0-9]{4,64}$/.test(hash)) throw new Error('Исходный blob сохранённого Diff недоступен.');
  return { directory, comparison: target.comparison, path: target.path, oldPath: target.oldPath ?? null, side: target.line.side, originalBaseBlob: /^0+$/.test(hash) ? null : hash };
}
export function commentLineRelevance(detail: AnchorDetail, sources: CommentLineSources): CommentLineRelevance {
  const line = detail.comment.target.line;
  if (!line || !detail.patch || sources.originalBase === null) return unknownLineRelevance(sources.reason ?? 'Исходный текст недоступен.');
  let original: string | false = normalized(sources.originalBase);
  try { if (line.side === 'New') original = applyPatch(original, normalized(detail.patch), { fuzzFactor: 0, autoConvertLineEndings: false }); }
  catch { return unknownLineRelevance('Не удалось восстановить исходную версию без догадок.'); }
  if (original === false) return unknownLineRelevance('Исходный patch не соответствует сохранённому blob.');
  const before = lines(original), start = line.number - 1, end = (line.endNumber ?? line.number) - 1;
  if (start < 0 || end < start || end >= before.length || before.slice(start, end + 1).join('\n') !== normalized(line.text)) return unknownLineRelevance('Сохранённая цитата не подтверждается исходной версией.');
  const outdated = (reason: string): CommentLineRelevance => ({ state: 'Outdated', label: 'Строка неактуальна', reason });
  if (sources.state === 'Missing') return outdated(sources.reason ?? 'Файл удалён.');
  if (sources.state !== 'Ready' || sources.currentText === null) return unknownLineRelevance(sources.reason ?? 'Текущие строки недоступны.');
  const current = lines(sources.currentText), quote = before.slice(start, end + 1);
  const matches = occurrences(current, quote), originals = occurrences(before, quote);
  const currentResult = (number: number): CommentLineRelevance => ({ state: 'Current', label: 'Строка актуальна',
    reason: number === line.number ? 'Отмеченный текст не изменился.' : `Текст не изменился; теперь ${line.side === 'Old' ? 'Было' : 'Стало'} · ${quote.length > 1 ? `строки ${number}–${number + quote.length - 1}` : `строка ${number}`}.`,
    currentNumber: number, currentEndNumber: number + quote.length - 1 });
  if (original === normalized(sources.currentText)) return currentResult(line.number);
  if (originals.length === 1 && matches.length === 1) return currentResult(matches[0]! + 1);
  // LCS from the existing diff package; never infer a fresh location from only the old line number.
  const changes = diffArrays(before, current, { timeout: 100, maxEditLength: 10000 });
  if (!changes) return unknownLineRelevance('Сопоставление превысило лимит; строки не объявлены неактуальными.');
  let oldOffset = 0, newOffset = 0; const mapped: number[] = [];
  for (const change of changes) {
    if (!change.added && !change.removed) {
      for (let index = Math.max(start, oldOffset); index <= Math.min(end, oldOffset + change.count! - 1); index++) mapped.push(newOffset + index - oldOffset);
    }
    if (!change.added) oldOffset += change.count!;
    if (!change.removed) newOffset += change.count!;
  }
  if (originals.length > 1 || matches.length > 1) {
    const contextStart = Math.max(0, start - 3), context = before.slice(contextStart, Math.min(before.length, end + 4));
    const contexts = occurrences(current, context);
    if (occurrences(before, context).length !== 1 || contexts.length !== 1) return unknownLineRelevance('Повторяющиеся строки нельзя однозначно сопоставить с исходным местом.');
    return currentResult(contexts[0]! + start - contextStart + 1);
  }
  if (mapped.length === quote.length && mapped.every((number, index) => number === mapped[0]! + index && current[number] === quote[index])) return currentResult(mapped[0]! + 1);
  return outdated(quote.length > 1 ? 'Хотя бы одна отмеченная строка изменена, удалена или диапазон перестал быть непрерывным.' : 'Отмеченная строка изменена или удалена.');
}

// Two real consumers (Angular list and Lit inline viewer) share the same bounded read/mapping rules.
export async function checkCommentLines(comments: AnchorComment[], directory: string,
  detail: (id: string) => Promise<AnchorDetail>, source: (request: CommentLineSourceRequest) => Promise<CommentLineSources>): Promise<Record<string, CommentLineRelevance>> {
  const pending = comments.filter(comment => comment.target.line), result: Record<string, CommentLineRelevance> = {};
  const sources = new Map<string, Promise<CommentLineSources>>();
  await Promise.all(Array.from({ length: Math.min(4, pending.length) }, async () => {
    while (pending.length) {
      const comment = pending.shift()!;
      try {
        const saved = await detail(comment.id);
        if (saved.comment.id !== comment.id) throw new Error('Адрес исходного замечания не подтверждён.');
        const request = commentLineSourceRequest(saved, directory), key = JSON.stringify(request);
        if (!sources.has(key)) sources.set(key, source(request));
        const evidence = await sources.get(key)!, relevance = commentLineRelevance(saved, evidence);
        const checked = relevance.state !== 'Unknown' && Number.isFinite(Date.parse(evidence.observedAt)) ? ` Проверено: ${new Date(evidence.observedAt).toLocaleString('ru-RU')}.` : '';
        const moved = relevance.state === 'Current' && evidence.currentPath && evidence.currentPath !== comment.target.path ? ` Файл: ${evidence.currentPath}.` : '';
        result[comment.id] = { ...relevance, reason: relevance.reason + moved + checked };
      } catch { result[comment.id] = unknownLineRelevance('Не удалось проверить строки. Обновите замечания для повторной проверки.'); }
    }
  }));
  return result;
}
