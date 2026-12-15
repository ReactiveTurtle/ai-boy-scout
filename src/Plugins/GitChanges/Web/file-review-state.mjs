export const viewedKey = (comparison, file) => JSON.stringify([comparison, file.id]);
export const viewedVersion = file => file.version ? `${file.version.kind}:${file.version.id}` : null;
export const lineLabel = line => line ? `${line.side === 'Old' ? 'Было' : 'Стало'} · ${line.endNumber > line.number ? `строки ${line.number}–${line.endNumber}` : `строка ${line.number}`}` : 'Весь файл';
export const sameCommentRequest = (draft, request) => !!draft && !!request && draft.directory === request.directory && draft.fileId === request.fileId &&
  draft.comparison === request.comparison && draft.version?.id === request.expectedVersion?.id && draft.version?.kind === request.expectedVersion?.kind &&
  draft.line?.side === request.line?.side && draft.line?.number === request.line?.number &&
  (draft.line?.endNumber ?? draft.line?.number) === (request.line?.endNumber ?? request.line?.number) &&
  (draft.contextLines ?? null) === (request.contextLines ?? null) && draft.text.trim() === request.text;
export const currentComment = (comment, file, comparison) => comment.target.path === file.path && comment.target.comparison === comparison &&
  comment.target.fileVersion?.kind === file.version?.kind && comment.target.fileVersion?.id === file.version?.id;
