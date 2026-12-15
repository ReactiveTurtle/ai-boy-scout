import type { parsePatch } from 'diff';
import { TaskDiffFileModel } from './task-diff.model';

export interface DiffRowViewModel {
  id: number;
  kind: 'hunk' | 'added' | 'deleted' | 'context' | 'note';
  oldLine: number | null;
  newLine: number | null;
  marker: string;
  text: string;
  tokens?: readonly { text: string; classes: string }[];
}
export interface TaskDiffDocumentViewModel {
  rows: DiffRowViewModel[];
  added: number;
  deleted: number;
  error: string | null;
  mode: string | null;
}

export function taskDiffDocument(file: TaskDiffFileModel, parse: typeof parsePatch | null): TaskDiffDocumentViewModel {
  const rows: DiffRowViewModel[] = [];
  let added = 0, deleted = 0;
  if (!file.patch || !parse) return { rows, added, deleted, error: null, mode: null };
  try {
    const documents = parse(file.patch);
    if (documents.length !== 1 && !(file.status === 'TypeChanged' && documents.length === 2)) throw new Error('Unexpected Git file envelope count.');
    for (const document of documents) for (const hunk of document.hunks) {
      rows.push({ id: rows.length, kind: 'hunk', oldLine: null, newLine: null, marker: '', text: `@@ -${hunk.oldStart},${hunk.oldLines} +${hunk.newStart},${hunk.newLines} @@` });
      let oldLine = hunk.oldStart, newLine = hunk.newStart;
      for (const line of hunk.lines) {
        const marker = line[0] ?? ' ';
        if (marker === '+') { rows.push({ id: rows.length, kind: 'added', oldLine: null, newLine: newLine++, marker, text: line.slice(1) }); added++; }
        else if (marker === '-') { rows.push({ id: rows.length, kind: 'deleted', oldLine: oldLine++, newLine: null, marker, text: line.slice(1) }); deleted++; }
        else if (marker === ' ') rows.push({ id: rows.length, kind: 'context', oldLine: oldLine++, newLine: newLine++, marker, text: line.slice(1) });
        else rows.push({ id: rows.length, kind: 'note', oldLine: null, newLine: null, marker: '', text: line });
      }
    }
    const oldMode = documents.find(document => document.oldMode)?.oldMode;
    const newMode = documents.find(document => document.newMode)?.newMode;
    return { rows, added, deleted, error: null, mode: oldMode && newMode && oldMode !== newMode ? `${oldMode} → ${newMode}` : null };
  } catch { return { rows: [], added: 0, deleted: 0, error: 'Не удалось разобрать формат Diff. Исходный текст доступен без HTML-обработки.', mode: null }; }
}
