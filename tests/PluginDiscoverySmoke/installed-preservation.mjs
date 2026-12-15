import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { mkdir, readFile, stat, writeFile } from 'node:fs/promises';
import { dirname, join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

// Shared with the offline inventory, not a database reader. All projections below
// follow RepositoryReviewContracts and RepositoryReviewService.View/Reply/Receipt.
const object = value => { assert(value && typeof value === 'object' && !Array.isArray(value), 'Expected DTO object'); return value; };
export const sha256 = value => createHash('sha256').update(value).digest('hex');
export function textDigest(value) {
  if (value === null) return { isNull: true, bytes: 0, sha256: null };
  assert.equal(typeof value, 'string', 'Expected text or null');
  return { isNull: false, bytes: Buffer.byteLength(value, 'utf8'), sha256: sha256(Buffer.from(value, 'utf8')) };
}
export function decimal(value) {
  if (typeof value === 'number') assert(Number.isSafeInteger(value), 'Unsafe numeric integer');
  const result = String(value); assert(/^(0|[1-9][0-9]*)$/.test(result), 'Invalid nonnegative integer'); return result;
}
export function guid(value) {
  assert(typeof value === 'string' && /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(value), 'Invalid UUID');
  return value.toLowerCase();
}
export function safeJson(text) {
  return JSON.parse(text, (key, value, context) => {
    if (typeof value !== 'number' || Number.isSafeInteger(value) || !Number.isInteger(value)) return value;
    assert(context?.source && /^-?[0-9]+$/.test(context.source), 'Unsafe JSON integer requires native JSON.parse source context');
    return context.source; // Preserve exact long IDs/revisions; never round to a neighboring row.
  });
}
function ordered(value) {
  if (Array.isArray(value)) return value.map(ordered);
  if (value && typeof value === 'object') return Object.fromEntries(Object.keys(value).sort().map(key => [key, ordered(value[key])]));
  return value;
}
export const semanticDigest = value => sha256(JSON.stringify(ordered(value)));
export function dateTicks(value) {
  assert.equal(typeof value, 'string', 'Expected DateTimeOffset');
  // SQLite TEXT and System.Text.Json differ in separators/fraction formatting.
  // Preserve all seven .NET fractional digits, not Date.parse millisecond rounding.
  const match = /^(\d{4}-\d{2}-\d{2})[T ](\d{2}:\d{2}:\d{2})(?:\.(\d{1,7}))?\s?(Z|[+-]\d{2}:\d{2})$/.exec(value);
  assert(match, 'Invalid DateTimeOffset shape');
  const base = match[1] + 'T' + match[2], milliseconds = Date.parse(base + 'Z');
  assert(Number.isFinite(milliseconds) && new Date(milliseconds).toISOString().slice(0, 19) === base, 'Invalid DateTimeOffset calendar');
  let offsetMinutes = 0;
  if (match[4] !== 'Z') {
    const hours = Number(match[4].slice(1, 3)), minutes = Number(match[4].slice(4));
    assert(hours <= 14 && minutes < 60 && (hours < 14 || minutes === 0), 'Invalid DateTimeOffset offset');
    offsetMinutes = (hours * 60 + minutes) * (match[4][0] === '-' ? -1 : 1);
  }
  return (BigInt(milliseconds) * 10000n + BigInt((match[3] ?? '').padEnd(7, '0')) - BigInt(offsetMinutes) * 600000000n).toString();
}
const nullableString = value => { assert(value === null || typeof value === 'string', 'Invalid nullable text'); return value; };
function members(value, names) {
  object(value); const map = new Map();
  for (const key of Object.keys(value)) { const lower = key.toLowerCase(); assert(!map.has(lower), 'Duplicate case-insensitive member'); map.set(lower, value[key]); }
  assert([...map.keys()].every(key => names.some(name => name.toLowerCase() === key)), 'Unknown saved DTO member');
  return Object.fromEntries(names.map(name => [name, map.has(name.toLowerCase()) ? map.get(name.toLowerCase()) : null]));
}
function version(value) { if (value === null) return null; const result = members(value, ['id', 'kind']); nullableString(result.id); nullableString(result.kind); return result; }
export function targetProjection(value) {
  const result = members(value, ['observedAt', 'comparison', 'baseRef', 'baseCommit', 'snapshotVersion', 'fileId', 'path', 'oldPath', 'status', 'source', 'fileKind', 'limitation', 'fileVersion', 'line']);
  result.observedAt = dateTicks(result.observedAt);
  for (const name of ['comparison', 'baseRef', 'baseCommit', 'fileId', 'path', 'oldPath', 'status', 'source', 'fileKind', 'limitation']) nullableString(result[name]);
  result.snapshotVersion = version(result.snapshotVersion); result.fileVersion = version(result.fileVersion);
  if (result.line !== null) {
    result.line = members(result.line, ['side', 'number', 'text', 'endNumber']);
    assert(['Old', 'New'].includes(result.line.side), 'Invalid saved line side');
    result.line.number = decimal(result.line.number); assert(BigInt(result.line.number) > 0n, 'Invalid line number');
    result.line.endNumber = result.line.endNumber === null ? null : decimal(result.line.endNumber);
    assert.equal(typeof result.line.text, 'string', 'Invalid saved line quote');
  }
  return result;
}
export function commentEvidence(dto) {
  object(dto); assert.equal(typeof dto.resolved, 'boolean', 'Invalid resolved flag'); assert.equal(typeof dto.text, 'string', 'Invalid comment text');
  const target = targetProjection(dto.target);
  const result = { id: guid(dto.id), revision: decimal(dto.revision), resolved: dto.resolved, createdAtTicks: dateTicks(dto.createdAt),
    text: textDigest(dto.text), targetSha256: semanticDigest(target), quote: target.line === null ? null : {
      side: target.line.side, number: target.line.number, endNumber: target.line.endNumber, text: textDigest(target.line.text) } };
  return { ...result, publicSha256: semanticDigest(result) };
}
export function replyEvidence(dto) {
  object(dto); assert.equal(typeof dto.status, 'string', 'Invalid reply status');
  const result = { sequence: decimal(dto.sequence), jobId: guid(dto.jobId), commentId: guid(dto.commentId), status: dto.status,
    reply: textDigest(dto.reply), error: textDigest(dto.error), chatId: dto.chatId === null ? null : guid(dto.chatId),
    completedAtTicks: dto.completedAt === null ? null : dateTicks(dto.completedAt) };
  assert(BigInt(result.sequence) > 0n, 'Invalid reply sequence');
  return { ...result, publicSha256: semanticDigest(result) };
}
export function receiptEvidence(dto) {
  object(dto); assert(Array.isArray(dto.commentIds), 'Invalid receipt comment IDs');
  const result = { jobId: guid(dto.jobId), requestId: guid(dto.requestId), commentIds: dto.commentIds.map(guid), createdAtTicks: dateTicks(dto.createdAt) };
  return { ...result, publicSha256: semanticDigest(result) };
}

class PublicReadFailure extends Error {
  constructor(code, status = null) { super(code); this.code = code; this.status = status; }
}
const knownPhases = new Set(['Pending', 'CreatingChat', 'Awaiting', 'Answered', 'NeedsClarification', 'Blocked', 'Failed', 'Queued', 'Running', 'Completed', 'CompletedWithIssues']);
const phaseSummary = status => knownPhases.has(status) ? status : { sha256: semanticDigest(status), known: false };

async function main() {
  if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
  const args = process.argv.slice(2);
  assert(args.length >= 2 && args.length <= 3, 'Usage: installed-preservation.mjs <before-inventory.json> <new-output-directory> [base-url]');
  const [beforeArg, outputArg, baseArg = 'http://127.0.0.1:5207'] = args;
  const output = resolve(outputArg), beforePath = resolve(beforeArg), base = new URL(baseArg);
  assert(['http:', 'https:'].includes(base.protocol) && ['localhost', '127.0.0.1', '[::1]'].includes(base.hostname) &&
    !base.username && !base.password && !base.search && !base.hash && base.pathname === '/', 'Only an explicit loopback origin is supported');
  await mkdir(dirname(output), { recursive: true }); await mkdir(output); // No overwrite of earlier evidence.
  const startedAt = new Date().toISOString();
  const report = { version: 1, capturedAt: null, startedAt, beforePath, baseUrl: base.origin, readOnly: true, writes: false, aiStarted: false,
    ownerStorageRead: false, assignedSnapshotRead: false, rawCommentTextExported: false, rawReplyTextExported: false,
    isCutoverFence: false, passed: false, outcome: 'incomplete', requests: [], scopes: [], jobs: [], differences: [], failures: [], uiTargets: [],
    coverage: { commentsChecked: 0, replyRowsChecked: 0, jobReceiptsChecked: 0 },
    unverified: [
      'Internal comment Sequence/RequestId/RequestJson and exact total owner SQLite row counts are not exposed by comment GET DTOs.',
      'Decision receipt/history rows have no read-only GET endpoint. Current comment resolved/revision are compared; no POST replay is attempted.',
      'Reply DTOs expose sequence/jobId/commentId/status/reply/error/chatId/completedAt, not internal item Id/CommentRevision/ContextJson.',
      'Registered historical chatId UUIDs are compared exactly. Native provider session IDs/registry mappings are not returned by review DTOs and are not read here.',
      'Job receipt GET verifies every archived job/request ID and ordered comment IDs, not all historical job status/model/variant/scope/lease fields or total owner job row count.',
      'Archive snapshot/marker/import JSON equality is proved by the separate controlled import fixture, not by reading installed private storage here.',
      'A successful historical scope GET does not prove the worktree directory still exists or has the same native lifetime; UI candidates are API-addressable only.'
    ] };
  const differing = (kind, address, field, expected, actual) => report.differences.push({ kind, ...address, field, expected, actual });
  const compare = (kind, address, expected, actual, fields) => {
    for (const field of fields) if (semanticDigest(expected[field]) !== semanticDigest(actual[field])) differing(kind, address, field, expected[field], actual[field]);
  };
  async function get(path, address) {
    const request = { ...address, method: 'GET', statusCode: null, ok: false }; report.requests.push(request);
    try {
      const response = await fetch(new URL(path, base), { method: 'GET', redirect: 'error', cache: 'no-store', signal: AbortSignal.timeout(30000), headers: { Accept: 'application/json' } });
      request.statusCode = response.status;
      if (!response.ok) { await response.body?.cancel(); throw new PublicReadFailure('OwnerPublicHttpFailure', response.status); }
      const chunks = []; let bytes = 0;
      for await (const chunk of response.body) { bytes += chunk.length; if (bytes > 16 * 1024 * 1024) throw new PublicReadFailure('OwnerPublicResponseExceeds16MiB'); chunks.push(chunk); }
      const result = safeJson(new TextDecoder('utf-8', { fatal: true }).decode(Buffer.concat(chunks))); request.ok = true; request.bytes = bytes; return result;
    } catch (error) {
      request.code = error instanceof PublicReadFailure ? error.code : 'OwnerPublicReadOrJsonFailure';
      throw new PublicReadFailure(request.code, request.statusCode); // Never persist response/error text.
    }
  }
  async function pages(path, directory, address, replies = false) {
    const rows = [], seen = new Set(); let before = null, summary = null, previousSequence = null;
    for (let pageNumber = 0; pageNumber < 10000; pageNumber++) {
      const query = new URLSearchParams(); if (directory !== null) query.set('directory', directory); if (before !== null) query.set('before', before);
      const page = await get(path + (query.size ? '?' + query : ''), { ...address, page: pageNumber + 1 });
      if (!page || !Array.isArray(page.items) || page.items.length > 50 || !Object.hasOwn(page, 'nextBefore')) throw new PublicReadFailure('MalformedPublicPage');
      if (!replies) {
        const counts = { totalCount: decimal(page.totalCount), openCount: decimal(page.openCount) };
        if (summary && (summary.totalCount !== counts.totalCount || summary.openCount !== counts.openCount)) throw new PublicReadFailure('ScopeChangedDuringPagination');
        summary = counts;
      }
      for (const row of page.items) {
        const key = replies ? decimal(row.sequence) : guid(row.id);
        if (seen.has(key)) throw new PublicReadFailure('RepeatedPublicRow'); seen.add(key);
        if (replies) { if (previousSequence !== null && BigInt(key) >= BigInt(previousSequence)) throw new PublicReadFailure('ReplySequenceOrderInvalid'); previousSequence = key; }
        rows.push(row);
      }
      if (page.nextBefore === null) {
        if (!replies && BigInt(summary.totalCount) !== BigInt(rows.length)) throw new PublicReadFailure('ScopeCountDoesNotMatchCompletePages');
        return { rows, summary, pages: pageNumber + 1 };
      }
      const next = decimal(page.nextBefore);
      if (!page.items.length || BigInt(next) <= 0n || before !== null && BigInt(next) >= BigInt(before)) throw new PublicReadFailure('InvalidOrRepeatedPublicCursor');
      if (replies && next !== previousSequence) throw new PublicReadFailure('ReplyCursorDoesNotMatchLastSequence');
      before = next;
    }
    throw new PublicReadFailure('PublicPaginationExceeded10000Pages');
  }
  try {
    assert((await stat(beforePath)).size <= 64 * 1024 * 1024, 'Baseline inventory exceeds 64 MiB');
    const bytes = await readFile(beforePath), baseline = safeJson(new TextDecoder('utf-8', { fatal: true }).decode(bytes)), evidence = baseline.publicEvidence;
    report.beforeSha256 = sha256(bytes); report.sourceCapturedAt = baseline.sourceCapturedAt ?? baseline.capturedAt;
    report.beforeIsCutoverFence = baseline.isCutoverFence === true;
    assert(evidence?.version === 1 && evidence.ready === true && Array.isArray(evidence.scopes) && Array.isArray(evidence.jobs), 'Baseline lacks valid per-record public evidence; capture a fresh extended inventory');
    assert(evidence.scopes.length <= 100000 && evidence.jobs.length <= 100000, 'Baseline exceeds bounded scope/job count');
    report.legacyInventory = baseline.inventory;
    for (const scope of evidence.scopes) {
      const projectId = guid(scope.projectId); assert.equal(typeof scope.directory, 'string');
      assert(Array.isArray(scope.comments) && Array.isArray(scope.replies), 'Invalid scope baseline');
      const address = { projectId, directory: scope.directory, sourceScope: scope.sourceScope };
      const differencesBeforeScope = report.differences.length;
      const result = { ...address, expectedComments: scope.comments.length, expectedReplies: scope.replies.length, listedComments: null, commentsChecked: 0, replyRowsChecked: 0, failures: [], complete: false };
      report.scopes.push(result);
      const prefix = `/api/plugins/git-changes/projects/${projectId}/review`;
      try {
        const list = await pages(prefix + '/comments', scope.directory, { projectId, sourceScope: scope.sourceScope, operation: 'comments.list' });
        result.listedComments = list.rows.length; result.pages = list.pages; result.publicCounts = list.summary;
        const indexed = new Map(list.rows.map(row => [guid(row.id), row]));
        const expectedIds = new Set(scope.comments.map(comment => guid(comment.id)));
        const missing = [...expectedIds].filter(id => !indexed.has(id));
        if (missing.length) result.failures.push({ code: 'ArchivedIdsMissingFromHistoricalScope', ids: missing });
        for (const id of indexed.keys()) if (!expectedIds.has(id)) differing('additional-current-comment', address, 'id', null, id);
        if (decimal(scope.expectedOpenCount) !== list.summary.openCount) differing('current-scope-state', address, 'openCount', decimal(scope.expectedOpenCount), list.summary.openCount);
        for (const expected of scope.comments) {
          const id = guid(expected.id), rowAddress = { ...address, commentId: id };
          try {
            if (indexed.has(id)) {
              compare('comment-list-content-or-state', rowAddress, expected.public, commentEvidence(indexed.get(id)), ['revision', 'resolved', 'createdAtTicks', 'text', 'targetSha256', 'quote']);
            }
            const detail = await get(prefix + '/comments/' + id, { projectId, commentId: id, operation: 'comments.detail' });
            if (guid(detail.comment?.id) !== id) throw new PublicReadFailure('PublicDetailAddressMismatch');
            compare('comment-detail-content-or-state', rowAddress, expected.public, commentEvidence(detail.comment), ['revision', 'resolved', 'createdAtTicks', 'text', 'targetSha256', 'quote']);
            compare('original-patch', rowAddress, { patch: expected.patch }, { patch: textDigest(detail.patch) }, ['patch']);
            result.commentsChecked++; report.coverage.commentsChecked++;
            const history = await pages(prefix + '/comments/' + id + '/replies', null, { projectId, commentId: id, operation: 'comments.replies' }, true);
            const actual = new Map(history.rows.map(row => { const item = replyEvidence(row); if (item.commentId !== id) throw new PublicReadFailure('PublicReplyAddressMismatch'); return [item.sequence, item]; }));
            const expectedReplies = scope.replies.filter(item => item.public.commentId === id), expectedSequences = new Set(expectedReplies.map(item => item.public.sequence));
            for (const item of expectedReplies) {
              const replyAddress = { ...rowAddress, itemId: item.itemId, replySequence: item.public.sequence };
              if (!actual.has(item.public.sequence)) { result.failures.push({ code: 'ArchivedReplyMissing', ...replyAddress }); continue; }
              compare('historical-reply-content-or-state', replyAddress, item.public, actual.get(item.public.sequence), ['jobId', 'commentId', 'status', 'reply', 'error', 'chatId', 'completedAtTicks']);
              result.replyRowsChecked++; report.coverage.replyRowsChecked++;
            }
            for (const [sequence, item] of actual) if (!expectedSequences.has(sequence)) differing('additional-current-reply', rowAddress, 'reply', null,
              { sequence, jobId: item.jobId, status: phaseSummary(item.status), chatId: item.chatId });
            if (indexed.has(id)) {
              const listedLatest = indexed.get(id).latestReply, actualLatest = history.rows[0] ?? null;
              if ((listedLatest === null) !== (actualLatest === null) || listedLatest !== null && replyEvidence(listedLatest).publicSha256 !== replyEvidence(actualLatest).publicSha256)
                result.failures.push({ code: 'LatestReplyChangedBetweenPublicReads', commentId: id });
            }
          } catch (error) { result.failures.push({ code: error instanceof PublicReadFailure ? error.code : 'MalformedCommentOrReplyDto', commentId: id, statusCode: error.status ?? null }); }
        }
        result.complete = result.failures.length === 0 && result.commentsChecked === scope.comments.length && result.replyRowsChecked === scope.replies.length;
        if (result.complete && scope.comments.length) {
          const candidate = scope.comments.find(item => indexed.has(item.id) && !indexed.get(item.id).resolved) ?? scope.comments[0];
          report.uiTargets.push({ projectId, directory: scope.directory, sourceScope: scope.sourceScope, commentId: candidate.id,
            path: candidate.location.path, directoryExistenceVerified: false, archivedIdsReachableThroughPublicScope: true,
            baselineDifferencesForScope: report.differences.length - differencesBeforeScope });
        }
      } catch (error) { result.failures.push({ code: error instanceof PublicReadFailure ? error.code : 'MalformedScopeOrPublicDto', statusCode: error.status ?? null }); }
      result.differences = report.differences.length - differencesBeforeScope;
      if (!result.complete) report.failures.push({ code: 'ScopeIncomplete', ...address, failures: result.failures });
    }
    for (const expected of evidence.jobs) {
      const projectId = guid(expected.projectId), requestId = guid(expected.public.requestId), result = { projectId, requestId, jobId: expected.public.jobId, matched: false };
      report.jobs.push(result);
      try {
        const actual = receiptEvidence(await get(`/api/plugins/git-changes/projects/${projectId}/review/jobs/receipts/${requestId}`, { projectId, requestId, operation: 'reviews.receipt' }));
        compare('historical-job-receipt', { projectId, requestId }, expected.public, actual, ['jobId', 'requestId', 'commentIds', 'createdAtTicks']);
        result.matched = actual.publicSha256 === expected.public.publicSha256; report.coverage.jobReceiptsChecked++;
      } catch (error) { result.code = error instanceof PublicReadFailure ? error.code : 'MalformedPublicReceipt'; result.statusCode = error.status ?? null; report.failures.push(result); }
    }
    report.outcome = report.failures.length ? 'incomplete' : report.differences.length ? 'differences' : 'matched';
    report.passed = report.outcome === 'matched';
    report.interpretation = 'A live pre-update inventory is not the updater cutover fence. Differences may reflect legitimate intervening writes; inspect them against the controlled freeze. This script never overwrites, resolves, retries prompts or infers data loss from a difference alone.';
  } catch { report.failures.push({ code: 'BaselineOrVerificationSetupInvalid', action: 'Capture a fresh extended read-only inventory; do not fall back to installed private storage.' }); }
  report.capturedAt = new Date().toISOString();
  await writeFile(join(output, 'preservation.json'), JSON.stringify(report, null, 2));
  console.log(JSON.stringify({ output, outcome: report.outcome, passed: report.passed, coverage: report.coverage, differences: report.differences.length, failures: report.failures.length, uiTargets: report.uiTargets }, null, 2));
  process.exitCode = report.passed ? 0 : report.outcome === 'differences' ? 2 : 1;
}
if (process.argv[1] && import.meta.url === pathToFileURL(resolve(process.argv[1])).href) await main();
