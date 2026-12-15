import assert from 'node:assert/strict';
import { isLineEvidenceRead } from './installed-read-policy.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const base = new URL('http://127.0.0.1:5207');
const target = { projectId: '11111111-1111-1111-1111-111111111111', directory: 'D:\\owned\\worktree' };
const url = new URL(`/api/plugins/git-changes/projects/${target.projectId}/line-sources`, base);
const body = { directory: target.directory, comparison: 'Parent', path: 'путь/код.ts', oldPath: null, side: 'New', originalBaseBlob: 'abc123' };
const allowed = (u = url, method = 'POST', b = body) => isLineEvidenceRead(u, method, typeof b === 'string' ? b : JSON.stringify(b), base, target);
assert(allowed());
assert(allowed(url, 'POST', { ...body, oldPath: 'old/code.ts', originalBaseBlob: null, comparison: 'Staged', side: 'Old' }));
for (const method of ['PUT', 'PATCH', 'DELETE']) assert(!allowed(url, method));
for (const changed of [new URL('/api/plugins/git-changes/projects/foreign/line-sources', base), new URL(url.href + '?action=write'),
  new URL(url.href.replace('/line-sources', '/comments')), new URL(url.href.replace(base.origin, 'https://foreign.invalid'))]) assert(!allowed(changed));
for (const change of [{ directory: 'D:\\other' }, { action: 'Accept' }, { comparison: 'Commit' }, { side: 'Both' },
  { path: '../outside' }, { path: '/absolute' }, { path: 'C:/absolute' }, { path: 'bad\\path' }, { path: '' }, { oldPath: '../../outside' },
  { originalBaseBlob: 'HEAD' }, { originalBaseBlob: 'a'.repeat(65) }]) assert(!allowed(url, 'POST', { ...body, ...change }));
assert(!allowed(url, 'POST', '{invalid'));
assert(!allowed(url, 'POST', {}));
console.log('PASS addressed read policy: exact owner line evidence only; foreign scope, mutation routes/fields/methods, unsafe paths and malformed bodies refused.');
