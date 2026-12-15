// Addressed installed acceptance only, not a host permission or plugin integration.
// CommentLineSources.ReadAsync is display-only native/working-file evidence. Its
// POST transports a structured read request; no AI, storage or Git write occurs.
export function isLineEvidenceRead(url, method, rawBody, base, target) {
  if (method !== 'POST' || url.origin !== base.origin || url.search || url.hash ||
    url.pathname !== `/api/plugins/git-changes/projects/${target.projectId}/line-sources` ||
    typeof rawBody !== 'string' || rawBody.length > 131072) return false;
  try {
    const body = JSON.parse(rawBody);
    const keys = ['directory', 'comparison', 'path', 'oldPath', 'side', 'originalBaseBlob'];
    if (!body || Array.isArray(body) || Object.keys(body).length !== keys.length || keys.some(key => !Object.hasOwn(body, key))) return false;
    const path = value => typeof value === 'string' && value.length > 0 && value.length <= 32768 &&
      !/[\\:\0]/.test(value) && !value.split('/').some(part => ['', '.', '..'].includes(part));
    return body.directory === target.directory && ['Parent', 'Staged', 'Unstaged'].includes(body.comparison) &&
      ['Old', 'New'].includes(body.side) && path(body.path) && (body.oldPath === null || path(body.oldPath)) &&
      (body.originalBaseBlob === null || typeof body.originalBaseBlob === 'string' && /^[a-fA-F0-9]{4,64}$/.test(body.originalBaseBlob));
  } catch { return false; }
}
