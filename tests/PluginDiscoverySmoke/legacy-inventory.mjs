import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { mkdir, writeFile } from 'node:fs/promises';
import { join, resolve } from 'node:path';
import { DatabaseSync } from 'node:sqlite';
import { commentEvidence, dateTicks, decimal, guid, receiptEvidence, replyEvidence, safeJson, semanticDigest, sha256, targetProjection, textDigest } from './installed-preservation.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const [outputArg] = process.argv.slice(2);
assert(outputArg, 'Pass a new output directory. This command only reads the legacy database.');
const databasePath = process.env.TODO_GRAPH_DB ?? join(process.env.LOCALAPPDATA, 'todo-graph-v2', 'todo-graph.db');
const output = resolve(outputArg);
const database = new DatabaseSync(databasePath, { readOnly: true });
const tables = ['repository_review_comments', 'repository_review_decisions', 'repository_review_jobs', 'repository_review_items'];
const inventory = {};
const scopes = new Map(), comments = new Map(), jobs = new Map(), decisions = [], issues = [];
const requiredColumns = {
  repository_review_comments: ['Sequence', 'Id', 'ProjectId', 'Scope', 'RepositoryPath', 'Directory', 'RequestId', 'RequestJson', 'Text', 'TargetJson', 'Patch', 'CreatedAt', 'Resolved', 'Revision'],
  repository_review_decisions: ['ProjectId', 'RequestId', 'CommentId', 'ExpectedRevision', 'Resolved', 'Revision', 'CreatedAt'],
  repository_review_jobs: ['Sequence', 'Id', 'ProjectId', 'RequestId', 'RequestJson', 'Scope', 'ActiveScope', 'Directory', 'Model', 'Variant', 'Status', 'LeaseOwner', 'LeaseUntil', 'CreatedAt', 'CompletedAt'],
  repository_review_items: ['Sequence', 'Id', 'JobId', 'CommentId', 'CommentRevision', 'ContextJson', 'Status', 'ChatId', 'Reply', 'Error', 'CompletedAt']
};
const flag = value => { assert([0, 1, 0n, 1n].includes(value), 'Invalid stored boolean'); return value === 1 || value === 1n; };
const rowJson = row => JSON.stringify(row, (_, value) => typeof value === 'bigint'
  ? value >= BigInt(Number.MIN_SAFE_INTEGER) && value <= BigInt(Number.MAX_SAFE_INTEGER) ? Number(value) : value.toString() : value);
function scopeFor(row) {
  const projectId = guid(row.ProjectId); assert.equal(typeof row.Scope, 'string'); assert.equal(typeof row.Directory, 'string');
  assert(row.Directory.length > 0, 'Missing historical directory');
  // The actual service filters by ProjectId + stored Scope. Keep case variants of
  // an address together, rather than falsely treating them as separate stores.
  const key = semanticDigest({ projectId, sourceScope: row.Scope });
  if (!scopes.has(key)) scopes.set(key, { key, projectId, sourceScope: row.Scope, directory: row.Directory,
    directoryAddresses: [], repositoryPaths: [], expectedOpenCount: 0, comments: [], replies: [], jobIds: [] });
  const scope = scopes.get(key);
  if (!scope.directoryAddresses.includes(row.Directory)) scope.directoryAddresses.push(row.Directory);
  if (typeof row.RepositoryPath === 'string' && !scope.repositoryPaths.includes(row.RepositoryPath)) scope.repositoryPaths.push(row.RepositoryPath);
  return scope;
}
function retain(table, row, rawRowSha256) {
  try {
    if (table === 'repository_review_comments') {
      const scope = scopeFor(row), id = guid(row.Id), target = targetProjection(safeJson(row.TargetJson));
      assert(!comments.has(id), 'Duplicate archived comment ID');
      const entry = { id, projectId: scope.projectId, sequence: decimal(row.Sequence), requestId: guid(row.RequestId),
        requestJson: textDigest(row.RequestJson), directorySha256: textDigest(row.Directory).sha256, rawRowSha256,
        targetJson: textDigest(row.TargetJson), patch: textDigest(row.Patch),
        location: { path: target.path, comparison: target.comparison, side: target.line?.side ?? null,
          number: target.line?.number ?? null, endNumber: target.line?.endNumber ?? null },
        public: commentEvidence({ id, text: row.Text, target: safeJson(row.TargetJson), createdAt: row.CreatedAt, resolved: flag(row.Resolved), revision: row.Revision }) };
      comments.set(id, { entry, scope }); scope.comments.push(entry); if (!entry.public.resolved) scope.expectedOpenCount++;
    } else if (table === 'repository_review_decisions') {
      const commentId = guid(row.CommentId), comment = comments.get(commentId);
      assert(comment && comment.entry.projectId === guid(row.ProjectId), 'Orphan/cross-project archived decision');
      decisions.push({ projectId: guid(row.ProjectId), requestId: guid(row.RequestId), commentId, scopeKey: comment.scope.key,
        expectedRevision: decimal(row.ExpectedRevision), revision: decimal(row.Revision), resolved: flag(row.Resolved), createdAtTicks: dateTicks(row.CreatedAt), rawRowSha256,
        publicReceiptReadAvailable: false });
    } else if (table === 'repository_review_jobs') {
      const scope = scopeFor(row), id = guid(row.Id); assert(!jobs.has(id), 'Duplicate archived job ID');
      const entry = { projectId: scope.projectId, scopeKey: scope.key, sequence: decimal(row.Sequence), status: row.Status,
        requestJson: textDigest(row.RequestJson), model: textDigest(row.Model), variant: textDigest(row.Variant), rawRowSha256,
        dto: { jobId: id, requestId: guid(row.RequestId), commentIds: [], createdAt: row.CreatedAt } };
      receiptEvidence(entry.dto); // Validate the mapped timestamp/identity within the per-row error boundary.
      jobs.set(id, entry); scope.jobIds.push(id);
    } else {
      const commentId = guid(row.CommentId), jobId = guid(row.JobId), comment = comments.get(commentId), job = jobs.get(jobId);
      assert(comment && job && comment.entry.projectId === job.projectId, 'Orphan/cross-project archived reply');
      const entry = { itemId: guid(row.Id), commentRevision: decimal(row.CommentRevision), contextJson: textDigest(row.ContextJson), rawRowSha256,
        public: replyEvidence({ sequence: row.Sequence, jobId, commentId, status: row.Status, reply: row.Reply, error: row.Error, chatId: row.ChatId,
          completedAt: row.CompletedAt }) };
      comment.scope.replies.push(entry); job.dto.commentIds.push(commentId); // SELECT order is the exact receipt order.
    }
  } catch { issues.push({ table, rawRowSha256, code: 'LegacyPublicDtoProjectionUnavailable', action: 'Retain the archive; inspect schema/data locally without exporting raw text. This inventory is not a usable public-comparison baseline.' }); }
}
try {
  const sourceCaptureStartedAt = new Date().toISOString();
  database.exec('PRAGMA query_only = ON; BEGIN');
  for (const table of tables) {
    const digest = createHash('sha256'); let count = 0, jsonBytes = 0;
    // Identifiers are the fixed historical schema, never caller-provided SQL.
    const columns = database.prepare(`PRAGMA table_info("${table}")`).all();
    assert(columns.length, 'Legacy table is missing: ' + table);
    assert(requiredColumns[table].every(name => columns.some(column => column.name === name)), 'Fixed historical columns are missing: ' + table);
    const ordering = columns.some(column => column.name === 'Sequence') ? '"Sequence"' : '"ProjectId", "RequestId"';
    const query = database.prepare(`SELECT * FROM "${table}" ORDER BY ${ordering}`); query.setReadBigInts(true);
    for (const row of query.iterate()) {
      const json = rowJson(row);
      count++; jsonBytes += Buffer.byteLength(json); digest.update(json + '\n');
      retain(table, row, sha256(json));
    }
    inventory[table] = { count, jsonBytes, sha256: digest.digest('hex') };
  }
  const phases = database.prepare('SELECT "Status" AS status, COUNT(*) AS count FROM "repository_review_jobs" GROUP BY "Status" ORDER BY "Status"').all();
  const replies = database.prepare('SELECT "Status" AS status, COUNT(*) AS count FROM "repository_review_items" GROUP BY "Status" ORDER BY "Status"').all();
  database.exec('COMMIT');
  const sourceCapturedAt = new Date().toISOString();
  await mkdir(resolve(output, '..'), { recursive: true }); await mkdir(output);
  const retainedScopes = [...scopes.values()].sort((left, right) => left.key < right.key ? -1 : left.key > right.key ? 1 : 0);
  const retainedJobs = [...jobs.values()].map(({ dto, ...entry }) => ({ ...entry, public: receiptEvidence(dto) }));
  const projects = [...new Set(retainedScopes.map(scope => scope.projectId))].sort().map(projectId => {
    const selected = retainedScopes.filter(scope => scope.projectId === projectId);
    return { projectId, scopeCount: selected.length, comments: selected.reduce((count, scope) => count + scope.comments.length, 0),
      replies: selected.reduce((count, scope) => count + scope.replies.length, 0), directories: [...new Set(selected.flatMap(scope => scope.directoryAddresses))].sort() };
  });
  const result = { capturedAt: new Date().toISOString(), sourceCapturedAt, sourceCaptureStartedAt, databasePath, inventory, jobPhases: phases, replyPhases: replies,
    readOnly: true, rawCommentTextExported: false, rawReplyTextExported: false, isCutoverFence: false,
    publicEvidence: { version: 1, ready: issues.length === 0, sourceCapturedAt, isCutoverFence: false,
      normalization: 'Known RepositoryReviewContracts DTO fields only; case-insensitive saved target members; sorted-key semantic JSON SHA256; exact UTF-8 text/patch/quote/error digests without trimming; UUID case normalized; long values as decimal strings; DateTimeOffset as exact 100ns UTC ticks. Original row/TargetJson hashes are retained separately.',
      projects, scopes: retainedScopes, jobs: retainedJobs, decisions, issues } };
  await writeFile(join(output, 'inventory.json'), JSON.stringify(result, null, 2));
  console.log(JSON.stringify({ output, inventory, jobPhases: phases, replyPhases: replies, publicComparisonReady: result.publicEvidence.ready, projects, issues: issues.length, isCutoverFence: false }, null, 2));
  if (issues.length) process.exitCode = 1;
} finally { database.close(); }
