import assert from 'node:assert/strict';
import { test } from 'node:test';
import { mkdtemp, mkdir, readFile, writeFile, unlink, rename, rm } from 'node:fs/promises';
import { join, resolve } from 'node:path';
import { tmpdir } from 'node:os';
import { ownedConfig, verifyNativeReuse, cleanupAttemptedClient } from './runtime-safety.mjs';
import { reuseScrollFixture } from './scroll-fixture.mjs';

const windows = process.platform === 'win32';
test('fixture references a later real client receipt without rewriting old identity or relaxing absent/pending guards', async t => {
  const root = await temporary(t), original = join(root, 'original'), latest = join(root, 'latest'), proof = join(root, 'proof');
  for (const path of [original, latest, proof]) await mkdir(path);
  const repo = join(original, 'repo'), session = 'ses_owned';
  const client = { session, pid: 200, started: '2026-12-24T00:00:00Z', exe: 'C:/owned/opencode.exe' };
  for (const path of [original, latest]) await writeFile(join(path, 'owned.json'), JSON.stringify({ repo, session }));
  const historical = JSON.stringify({ ...client, pid: 100 }); await writeFile(join(original, 'client.json'), historical);
  await writeFile(join(latest, 'client.json'), JSON.stringify(client));
  let state = 'Absent', probes = 0, reads = 0;
  const run = async (file, args) => {
    probes++; assert.equal(args.at(-1), join(latest, 'client.json'));
    return JSON.stringify({ ...client, state });
  };
  const api = async (method, path) => {
    reads++; assert.equal(method, 'get');
    return { data: path.endsWith('/active') ? {} : path === `/api/session/${session}` ? { id: session, location: { directory: repo } } : [] };
  };
  assert.deepEqual(await reuseScrollFixture(original, { api, run, proof, clientProof: latest }), { repo, session });
  assert.equal(await readFile(join(original, 'client.json'), 'utf8'), historical);
  assert.equal(JSON.parse(await readFile(join(proof, 'reuse-checked.json'), 'utf8')).clientProof, latest);
  for (state of ['Reused', 'Unknown', 'OwnedLive']) {
    const before = reads;
    await assert.rejects(reuseScrollFixture(original, { api, run, proof, clientProof: latest }), /no new launch/);
    assert.equal(reads, before, 'Unsafe latest process stops before native reads');
  }
  const before = probes;
  await writeFile(join(latest, 'owned.json'), JSON.stringify({ repo, session: 'ses_foreign' }));
  await assert.rejects(reuseScrollFixture(original, { api, run, proof, clientProof: latest }), /another fixture session/);
  assert.equal(probes, before);
});
async function temporary(t) {
  const parent = join(tmpdir(), 'opencode'); await mkdir(parent, { recursive: true });
  const root = await mkdtemp(join(parent, 'wish29-runtime-safety-'));
  t.after(() => rm(root, { recursive: true, force: true })); return root;
}
test('absent-only config refuses existing baseline and never restores/deletes it', async t => {
  const root = await temporary(t), file = join(root, 'opencode.jsonc');
  await writeFile(file, 'foreign baseline'); const lease = ownedConfig(file, 'candidate');
  await assert.rejects(lease.publish(), /exists/); assert.equal((await lease.release()).state, 'Untouched');
  assert.equal(await readFile(file, 'utf8'), 'foreign baseline');
});
test('CREATE_NEW refuses a config appearing after absent precheck, preserving concurrent bytes', { skip: !windows }, async t => {
  const root = await temporary(t), file = join(root, 'opencode.jsonc');
  const lease = ownedConfig(file, 'candidate', { afterAbsent: () => writeFile(file, 'concurrent foreign', { flag: 'wx' }) });
  await assert.rejects(lease.publish()); await assert.rejects(lease.release(), /unconfirmed/);
  assert.equal(await readFile(file, 'utf8'), 'concurrent foreign');
});
test('held Windows handle denies concurrent write/replace/delete and removes only validated original handle', { skip: !windows }, async t => {
  const root = await temporary(t), file = join(root, 'opencode.jsonc'), replacement = join(root, 'replacement');
  const lease = ownedConfig(file, '{"own":true}');
  let removed = false;
  try {
    const publication = await lease.publish(); assert.equal(publication.state, 'Published'); assert(publication.identity);
    assert.equal(await readFile(file, 'utf8'), '{"own":true}');
    await assert.rejects(writeFile(file, 'foreign')); await assert.rejects(unlink(file));
    await writeFile(replacement, 'foreign replacement'); await assert.rejects(rename(replacement, file));
    assert.equal(await readFile(file, 'utf8'), '{"own":true}');
    assert.equal((await lease.release()).state, 'Removed'); removed = true;
    await assert.rejects(readFile(file), { code: 'ENOENT' });
    await writeFile(file, 'new foreign after release');
    await assert.rejects(lease.release(), /not replayed/);
    assert.equal(await readFile(file, 'utf8'), 'new foreign after release');
  } finally { if (!removed) await lease.release().catch(() => {}); }
});

function nativeFixture() {
  const previous = resolve('own-fake-previous'), root = join(previous, 'repo');
  const native = { id: 'ses_ownedFixture', location: { directory: root } };
  const client = { session: native.id, pid: 12345, started: '2026-12-19T00:00:00.0000000Z', exe: resolve('opencode.exe'), launchId: 'originalAttempt' };
  const f = { previous, root, native, client, calls: [], messages: [], active: {}, pending: {}, processState: 'Absent', current: structuredClone(native) };
  f.io = {
    readJSON: async path => path.endsWith('native-session.json') ? native : client,
    probe: async () => { if (f.processError) throw new Error(f.processError); return { ...client, state: f.processState, ...f.processPatch }; },
    api: async (method, path) => {
      f.calls.push({ method, path }); assert.equal(method, 'get', 'No native mutation is allowed');
      if (f.apiError) throw new Error(f.apiError);
      if (path === '/api/session/active') return { data: f.active };
      if (path.includes('/message?')) return { data: f.messages };
      for (const name of ['permission', 'form', 'inbox']) if (path.endsWith(`/${name}`)) return { data: f.pending[name] ?? [] };
      return { data: f.current };
    },
  }; return f;
}
test('reuse requires exact absent prior process plus fresh saved session/location, empty messages/pending and idle', async () => {
  const f = nativeFixture(); const proof = await verifyNativeReuse(f.previous, f.io);
  assert.equal(proof.native.id, f.native.id); assert.equal(proof.messages, 0); assert.equal(proof.pending, 0);
  assert.equal(f.calls.length, 6); assert(f.calls.every(call => call.method === 'get'));
});
test('active response must be a valid SessionID-to-running map; idle requires own key absent', async () => {
  const invalid = [
    () => [], () => null,
    id => ({ [id]: null }), id => ({ [id]: undefined }), id => ({ [id]: false }),
    id => ({ [id]: {} }), id => ({ [id]: [] }), id => ({ [id]: { type: 'idle' } }),
    () => ({ ses_other: null }), () => ({ ses_other: { type: 'unknown' } }),
  ];
  for (const map of invalid) {
    const f = nativeFixture(); f.active = map(f.native.id);
    await assert.rejects(verifyNativeReuse(f.previous, f.io), /active map.*malformed/);
  }
  const running = nativeFixture(); running.active = { [running.native.id]: { type: 'running' } };
  await assert.rejects(verifyNativeReuse(running.previous, running.io), /not confirmed idle/);
  for (const map of [{}, { ses_other: { type: 'running' } }]) {
    const idle = nativeFixture(); idle.active = map;
    assert.equal((await verifyNativeReuse(idle.previous, idle.io)).native.id, idle.native.id);
  }
});
test('live/reused/access-unknown prior client denies attachment before native reads', async () => {
  for (const state of ['OwnedLive', 'Reused', 'Unknown']) {
    const f = nativeFixture(); f.processState = state;
    await assert.rejects(verifyNativeReuse(f.previous, f.io)); assert.equal(f.calls.length, 0);
  }
  const f = nativeFixture(); f.processError = 'Access denied';
  await assert.rejects(verifyNativeReuse(f.previous, f.io), /Access denied/); assert.equal(f.calls.length, 0);
  f.processError = null; f.processPatch = { pid: 99 };
  await assert.rejects(verifyNativeReuse(f.previous, f.io)); assert.equal(f.calls.length, 0);
});
test('foreign saved path/session/current location/messages/pending/read failure all deny reuse, no create fallback', async () => {
  const cases = [
    f => { f.native.location.directory = resolve('foreign-project'); },
    f => { f.client.session = 'ses_foreign'; },
    f => { f.current.id = 'ses_foreign'; },
    f => { f.current.location.directory = resolve('foreign-project'); },
    f => { f.messages = [{ id: 'existing' }]; },
    f => { f.pending.permission = [{ id: 'question' }]; },
    f => { f.pending.form = [{ id: 'form' }]; },
    f => { f.pending.inbox = [{ id: 'input' }]; },
    f => { f.active[f.native.id] = { type: 'running' }; },
    f => { f.apiError = 'GET unavailable'; },
  ];
  for (const change of cases) { const f = nativeFixture(); change(f); await assert.rejects(verifyNativeReuse(f.previous, f.io)); assert(f.calls.every(call => call.method === 'get')); }
});
test('partial launch error still inspects saved original identity and closes only its confirmed own live client', async () => {
  const f = nativeFixture(), calls = [];
  const attempt = { attempted: true, statePath: 'new-client.json', session: f.native.id, exe: f.client.exe, launchId: f.client.launchId };
  const result = await cleanupAttemptedClient(attempt, { readJSON: async path => { calls.push(['read', path]); return f.client; },
    probe: async path => { calls.push(['probe', path]); return { ...f.client, state: 'OwnedLive' }; },
    close: async (path, saved) => { calls.push(['close', path]); assert.equal(saved.pid, f.client.pid); } });
  assert.equal(result.state, 'ClosedExactClient'); assert.deepEqual(calls.map(call => call[0]), ['read', 'probe', 'close']);
});
test('missing/unreadable/foreign/reused launch identity remains Unknown, never close/relaunch by pattern', async () => {
  const f = nativeFixture(); let closes = 0;
  const attempt = { attempted: true, statePath: 'original.json', session: f.native.id, exe: f.client.exe, launchId: f.client.launchId };
  for (const kind of ['missing', 'access', 'differentAttempt', 'Reused', 'Unknown', 'changedProof']) {
    const result = await cleanupAttemptedClient(attempt, {
      readJSON: async () => { if (['missing', 'access'].includes(kind)) throw new Error(kind); return { ...f.client, ...(kind === 'differentAttempt' ? { launchId: 'foreign' } : {}) }; },
      probe: async () => ({ ...f.client, state: ['Reused', 'Unknown'].includes(kind) ? kind : 'OwnedLive', ...(kind === 'changedProof' ? { pid: 222 } : {}) }),
      close: async () => { closes++; },
    }); assert.equal(result.state, 'UnknownLaunch'); assert.match(result.nextAction, /no new Launch/);
  }
  assert.equal(closes, 0);
});
test('confirmed absent client is not an inferred operation outcome; no attempted launch performs no cleanup', async () => {
  const f = nativeFixture(); const io = { readJSON: async () => f.client, probe: async () => ({ ...f.client, state: 'Absent' }), close: async () => assert.fail('No close of absent client') };
  const attempt = { attempted: true, statePath: 'original.json', session: f.native.id, exe: f.client.exe, launchId: f.client.launchId };
  assert.equal((await cleanupAttemptedClient(attempt, io)).originalOutcome, 'NotInferred');
  assert.equal((await cleanupAttemptedClient({ attempted: false }, { readJSON: () => assert.fail('Not attempted') })).state, 'NotAttempted');
});
