import assert from 'node:assert/strict';
import { readFile, writeFile } from 'node:fs/promises';
import { join, resolve, sep } from 'node:path';
import { pathToFileURL } from 'node:url';
import { commentLineRelevance, commentLineSourceRequest } from '../../src/TodoGraph.WebApp/src/app/shared/git-diff/entities/comment-line-relevance.ts';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const { createTwoFilesPatch } = await import(pathToFileURL(resolve('src/TodoGraph.WebApp/node_modules/diff/libesm/index.js')));
const base = ['alpha', 'target one', 'target two', 'omega', 'tail'].join('\n') + '\n';
const initial = base.replace('alpha', 'branch alpha');
const patch = 'diff --git a/test.txt b/test.txt\nindex ' + '1'.repeat(40) + '..' + '2'.repeat(40) + ' 100644\n' + createTwoFilesPatch('a/test.txt', 'b/test.txt', base, initial);
const detail = { comment: { id: 'fixture', target: { path: 'test.txt', comparison: 'Parent', line: { side: 'New', number: 2, endNumber: 3, text: 'target one\ntarget two' } } }, patch };
const source = text => ({ state: 'Ready', reason: null, originalBase: base, currentText: text, currentPath: 'test.txt', observedAt: new Date().toISOString() });
assert.equal(commentLineSourceRequest(detail, 'fixture').originalBaseBlob, '1'.repeat(40));
assert.equal(commentLineSourceRequest({ ...detail, patch: patch.replace('1'.repeat(40) + '..' + '2'.repeat(40), 'abcdef0..1234567') }, 'fixture').originalBaseBlob, 'abcdef0');
assert.equal(commentLineRelevance(detail, source(initial)).state, 'Current');
assert.equal(commentLineRelevance(detail, source(initial.replace('tail', 'unrelated tail'))).state, 'Current');
assert.equal(commentLineRelevance(detail, source('inserted above\n' + initial)).currentNumber, 3);
assert.equal(commentLineRelevance(detail, source(initial.replace('target one', 'changed target'))).state, 'Outdated');
assert.equal(commentLineRelevance(detail, source(initial.replace('target one\ntarget two\n', ''))).state, 'Outdated');
assert.equal(commentLineRelevance(detail, source(initial.replace('target one\ntarget two', 'target one\ninserted inside range\ntarget two'))).state, 'Outdated');
assert.equal(commentLineRelevance(detail, { ...source(null), state: 'Missing' }).state, 'Outdated');
assert.equal(commentLineRelevance(detail, { ...source(null), state: 'Unknown', originalBase: null }).state, 'Unknown');
assert.equal(commentLineRelevance({ ...detail, comment: { ...detail.comment, target: { ...detail.comment.target, line: { ...detail.comment.target.line, text: 'incorrect quote' } } } }, source(initial)).state, 'Unknown');
const duplicates = Array(20).fill('same').join('\n') + '\n';
const duplicateDetail = { comment: { id: 'duplicate', target: { path: 'dup.txt', comparison: 'Staged', line: { side: 'Old', number: 10, text: 'same' } } }, patch: 'source evidence' };
assert.equal(commentLineRelevance(duplicateDetail, { ...source(duplicates + 'same\n'), originalBase: duplicates }).state, 'Unknown');
assert.equal(commentLineRelevance(detail, source(initial.replace(/\n/g, '\r\n'))).state, 'Current');
const [url, projectId, directory, folder] = process.argv.slice(2);
if (url) {
  const output = resolve(folder), root = resolve(directory); assert(root.startsWith(output + sep));
  const anchors = JSON.parse(await readFile(join(output, 'line-relevance-anchors.json'), 'utf8'));
  const results = [];
  async function check(comment, override = {}) {
    const response = await fetch(`${url}/api/plugins/git-changes/projects/${projectId}/review/comments/${comment.id}`); assert(response.ok); const saved = await response.json();
    const request = { ...commentLineSourceRequest(saved, directory), ...override };
    const sources = await fetch(`${url}/api/plugins/git-changes/projects/${projectId}/line-sources`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(request) });
    assert(sources.ok, await sources.clone().text()); const evidence = await sources.json();
    const relevance = commentLineRelevance(saved, evidence); results.push({ commentId: comment.id, comparison: comment.target.comparison, side: comment.target.line.side, ...relevance }); return relevance;
  }
  for (const comment of anchors) assert.equal((await check(comment)).state, 'Current', `${comment.target.comparison}/${comment.target.line.side} native source reconstructs saved line`);
  const comment = anchors.find(item => item.target.comparison === 'Parent' && item.target.line.side === 'New');
  const file = join(root, comment.target.path), original = await readFile(file, 'utf8');
  try {
    await writeFile(file, 'inserted above\n' + original);
    assert.equal((await check(comment)).currentNumber, comment.target.line.number + 1, 'Native source tracks inserted lines above the saved range');
    await writeFile(file, original.replace('line020', 'human changed selected line'));
    assert.equal((await check(comment)).state, 'Outdated', 'A changed selected line is visibly outdated');
    const removed = original.replace(/line020\r?\nline021\r?\nline022\r?\n/, ''); assert.notEqual(removed, original, 'Fixture deletion must actually remove the selected CRLF/LF range');
    await writeFile(file, removed);
    assert.equal((await check(comment)).state, 'Outdated', 'Deleted selected range is outdated');
    const split = original.replace(/line020\r?\nline021/, 'line020\ninserted inside range\nline021'); assert.notEqual(split, original, 'Fixture insertion must actually split the selected CRLF/LF range');
    await writeFile(file, split);
    assert.equal((await check(comment)).state, 'Outdated', 'A split range is not presented as current');
    assert.equal((await check(comment, { originalBaseBlob: 'f'.repeat(40) })).state, 'Unknown', 'Missing original blob cannot produce a false current/outdated result');
    const unsafe = await fetch(`${url}/api/plugins/git-changes/projects/${projectId}/line-sources`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ ...commentLineSourceRequest({ comment, patch: 'index ' + '1'.repeat(40) + '..' + '2'.repeat(40) }, directory), path: '../outside.txt' }) });
    assert.equal(unsafe.status, 400, 'Path traversal is rejected before reading files');
  } finally { await writeFile(file, original); }
  await writeFile(join(output, 'line-relevance-result.json'), JSON.stringify({ passed: true, shifted: true, unrelatedChange: true, changed: true, deleted: true, splitRange: true, ambiguousUnknown: true, missingBlobUnknown: true, results }, null, 2));
}
console.log('PASS line relevance: existing diff library, exact source restore, Old/New, unrelated edit, shift, changed/deleted/split range, duplicate ambiguity, CRLF and safe read-only native sources.');
