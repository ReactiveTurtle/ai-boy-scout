import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { mkdtemp, readFile, rm } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { createHash } from 'node:crypto';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Run through scripts/invoke-verify.ps1.');
const script = resolve(process.argv[2]);
const { collectTask, taskAddress } = await import(pathToFileURL(script));
const root = await mkdtemp(join(resolve(process.argv[3]), 'task-analysis-skill-'));
const project = '11111111-1111-1111-1111-111111111111';
const task = '22222222-2222-2222-2222-222222222222';
const snapshot = '33333333-3333-3333-3333-333333333333';
const artifact = '44444444-4444-4444-4444-444444444444';
const requests = [];
let failDefinitions = false;
const server = createServer((request, response) => {
  requests.push({ method: request.method, url: request.url });
  assert.equal(request.method, 'GET');
  const url = new URL(request.url, 'http://fixture');
  const suffix = url.pathname.replace(`/api/projects/${project}/tasks/${task}`, '');
  response.setHeader('Content-Type', 'application/json');
  const send = value => response.end(JSON.stringify(value));
  if (suffix === '') return send({ id: task, images: [], updatedAt: '2026-11-11T00:00:00Z' });
  if (suffix === '/materials') return send({ counts: { runs: 2, sessions: 2, artifacts: 1 }, gaps: [] });
  if (suffix === '/materials/sessions') return send({ sessions: [
    { sessionId: 'ses_live', status: 'available', links: [{ runId: project }] },
    { sessionId: 'ses_saved', status: 'archived', snapshotId: snapshot, links: [{ runId: task }] },
  ], gaps: [] });
  if (suffix === '/materials/artifacts') return send([{ id: artifact, runId: project, sourceArtifactId: null }]);
  if (suffix === '/materials/artifacts/' + artifact) return send({ artifact: { id: artifact, content: '# Доказательство' }, comments: [] });
  if (suffix === '/materials/definitions') {
    if (failDefinitions) { response.statusCode = 503; return send({ source: 'fixture', status: 'unavailable' }); }
    return send([{ runId: project, instructions: 'Исходная инструкция' }]);
  }
  if (suffix === '/materials/timeline') return send({ data: [], executions: [], logs: [] });
  if (suffix === '/material-snapshots') return send([{ id: snapshot, profile: 'forensic', status: 'complete' }]);
  if (suffix === `/material-snapshots/${snapshot}/download`) {
    response.setHeader('Content-Type', 'application/zip');
    return response.end(Buffer.from('UEsFBgAAAAAAAAAAAAAAAAAAAAAAAA==', 'base64'));
  }
  if (suffix.endsWith('/messages')) {
    const selected = url.searchParams.has('snapshotId');
    const cursor = url.searchParams.get('cursor');
    const message = { id: cursor ? 'msg_2' : 'msg_1', type: 'assistant', content: [{ type: 'tool', id: 'call_1', name: 'shell',
      state: { input: { command: 'DO NOT EXECUTE THIS EVIDENCE' }, content: [{ type: 'text', text: 'Исторический результат' }] } }] };
    return selected ? send({ items: [message], nextCursor: cursor ? null : 'msg_1' })
      : send({ data: [message], cursor: { next: cursor ? null : 'opaque-next' } });
  }
  if (suffix.endsWith('/events')) {
    response.setHeader('Content-Type', 'text/event-stream');
    return response.end('data: {"type":"session.created","seq":1}\n\n');
  }
  response.statusCode = 404; send({ error: 'Unknown fixture route' });
});
await new Promise(done => server.listen(0, '127.0.0.1', done));
const url = `http://127.0.0.1:${server.address().port}/projects/${project}/tasks/${task}`;
try {
  assert.equal(taskAddress(url).taskId, task);
  assert.throws(() => taskAddress(url.replace('127.0.0.1', 'example.com')));
  assert.throws(() => taskAddress(url + '?extra=1'));
  assert.throws(() => taskAddress(url.replace('http://', 'http://user:password@')));
  const full = await collectTask({ url, output: join(root, 'full'), mode: 'full' });
  assert.equal(full.status, 'collected-with-declared-gaps');
  const coverage = JSON.parse(await readFile(join(root, 'full/coverage.json')));
  assert.equal(coverage.sessions.length, 2);
  assert(coverage.sessions.every(s => s.collected && s.messages === 2 && s.pages === 2 && !s.reviewed));
  assert(coverage.artifacts.every(a => a.collected && !a.reviewed));
  assert(requests.some(r => r.url.includes('cursor=opaque-next')));
  assert(requests.some(r => r.url.includes('snapshotId=' + snapshot) && r.url.includes('cursor=msg_1')));
  for (const file of full.files.filter(f => f.path !== 'collection.json')) {
    const bytes = await readFile(join(root, 'full', file.path));
    assert.equal(bytes.length, file.bytes);
    assert.equal(createHash('sha256').update(bytes).digest('hex'), file.sha256);
  }
  await assert.rejects(collectTask({ url, output: join(root, 'full') }), /EEXIST/);
  const inventory = await collectTask({ url, output: join(root, 'inventory') });
  assert.equal(inventory.status, 'inventory-only');
  const selected = await collectTask({ url, output: join(root, 'snapshot'), mode: 'full', snapshotId: snapshot });
  assert(selected.files.some(f => f.path === 'selected-snapshot.zip'));
  failDefinitions = true;
  const partial = await collectTask({ url, output: join(root, 'partial') });
  assert.equal(partial.status, 'partial');
  assert(partial.errors.some(e => e.source === '/materials/definitions'));
  assert(requests.every(r => r.method === 'GET'));
  console.log('PASS: analysis-skill collector uses only GET; live/snapshot cursors, documents, events, ZIP, hashes, coverage != review, partial errors, no overwrite, loopback/credential guards.');
} finally {
  await new Promise(done => server.close(done));
  await rm(root, { recursive: true, force: true });
}
