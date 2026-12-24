// Narrow test-fixture safety helpers; no host, provider or native-session writes.
import assert from 'node:assert/strict';
import { lstat } from 'node:fs/promises';
import { spawn } from 'node:child_process';
import { createInterface } from 'node:readline';
import { resolve, join } from 'node:path';
import { fileURLToPath } from 'node:url';

export function ownedConfig(path, bytes, { afterAbsent } = {}) {
  let child, reader, pending, ready, exited, released = false, stderr = '';
  const receive = () => new Promise((yes, no) => {
    assert(!pending, 'Only one bounded lease request');
    const timer = setTimeout(() => { pending = undefined; no(new Error('Config lease response unknown; preserve file and do not republish.')); }, 15000);
    pending = { yes: value => { clearTimeout(timer); pending = undefined; yes(value); }, no: error => { clearTimeout(timer); pending = undefined; no(error); } };
  });
  const waitClosed = async () => {
    let timer;
    try { return await Promise.race([exited, new Promise((_, no) => { timer = setTimeout(() => no(new Error('Exact config lease child did not exit; original scope Unknown, no retry/kill.')), 5000); })]); }
    finally { clearTimeout(timer); }
  };
  return {
    async publish() {
      assert(!child, 'Publication is never retried');
      // Absent-only fixture policy; an existing baseline is never overwritten.
      await lstat(path).then(() => { throw new Error('Fixture config exists; no publication or restore allowed.'); }, error => { if (error.code !== 'ENOENT') throw error; });
      await afterAbsent?.(); // Test-only race adapter; CREATE_NEW remains authoritative.
      child = spawn('pwsh', ['-NoProfile', '-File', fileURLToPath(new URL('./owned-config.ps1', import.meta.url)), '-Path', path], { windowsHide: true, stdio: ['pipe', 'pipe', 'pipe'] });
      exited = new Promise(yes => child.once('close', code => yes(code)));
      reader = createInterface({ input: child.stdout });
      reader.on('line', line => {
        try { const result = JSON.parse(line); if (pending) pending.yes(result); }
        catch { pending?.no(new Error('Invalid config lease reply; outcome unknown.')); }
      });
      child.stderr.on('data', chunk => { stderr = (stderr + chunk).slice(-2000); });
      child.stdin.on('error', error => pending?.no(error));
      child.on('error', error => pending?.no(error));
      child.on('close', code => pending?.no(new Error(`Config lease closed (${code}): ${stderr}`)));
      const reply = receive(); // Keep the exact child pipe open until explicit release.
      child.stdin.write(`${JSON.stringify({ base64: Buffer.from(bytes).toString('base64') })}\n`);
      const result = await reply;
      assert.equal(result.state, 'Published', result.error ?? 'Publication not confirmed');
      ready = result; return result;
    },
    async release() {
      assert(!released, 'Cleanup is not replayed after its original attempt'); released = true;
      if (!child) return { state: 'Untouched' };
      if (!ready) {
        child.stdin.end(); await waitClosed(); reader.close();
        throw new Error('Publication identity unconfirmed; file retained, no pathname delete or automatic retry.');
      }
      const reply = receive(); child.stdin.write(`${JSON.stringify({ action: 'release', identity: ready.identity })}\n`);
      const result = await reply; child.stdin.end(); const code = await waitClosed(); reader.close();
      assert.equal(result.state, 'Removed', result.error ?? 'Guarded cleanup unconfirmed'); assert.equal(code, 0);
      return result;
    },
  };
}

const samePath = (a, b) => resolve(a).replaceAll('\\', '/').toLowerCase() === resolve(b).replaceAll('\\', '/').toLowerCase();
export async function verifyNativeReuse(previous, { readJSON, probe, api }) {
  const native = await readJSON(join(previous, 'native-session.json'));
  const client = await readJSON(join(previous, 'client.json'));
  const root = resolve(previous, 'repo');
  assert(native?.id && samePath(native.location.directory, root), 'Saved session is outside the addressed own fixture');
  assert.equal(client.session, native.id); assert(Number.isSafeInteger(client.pid) && client.pid > 0);
  assert(client.started && client.exe, 'Saved exact process identity is required');
  const process = await probe(join(previous, 'client.json'));
  assert.equal(process.state, 'Absent', 'Previous client live/reused/unknown; no new launch');
  assert.equal(process.pid, client.pid); assert.equal(process.started, client.started);
  assert.equal(process.session, native.id); assert(samePath(process.exe, client.exe), 'Previous client proof changed during read');
  const path = `/api/session/${encodeURIComponent(native.id)}`;
  const current = (await api('get', path)).data;
  assert.equal(current?.id, native.id); assert(samePath(current.location.directory, root), 'Current native session location differs');
  const messages = (await api('get', `${path}/message?limit=1&order=desc`)).data;
  assert(Array.isArray(messages) && messages.length === 0, 'Existing native messages; no attachment');
  for (const suffix of ['permission', 'form', 'inbox']) {
    const pending = (await api('get', `${path}/${suffix}`)).data;
    assert(Array.isArray(pending) && pending.length === 0, `Native ${suffix} unavailable or pending; no attachment`);
  }
  const active = (await api('get', '/api/session/active')).data;
  assert(active !== null && typeof active === 'object' && !Array.isArray(active), 'Native active map is malformed; no attachment');
  assert(Object.values(active).every(value => value !== null && typeof value === 'object' && !Array.isArray(value) && value.type === 'running'),
    'Native active map entry is malformed; no attachment');
  assert(!Object.hasOwn(active, native.id), 'Native execution is not confirmed idle');
  return { native, client, root, previousProcess: process, verifiedAt: new Date().toISOString(), messages: 0, pending: 0 };
}

export async function cleanupAttemptedClient(attempt, { readJSON, probe, close }) {
  if (!attempt.attempted) return { state: 'NotAttempted' };
  // Read original state even after a failed helper response. Missing identity is
  // UNKNOWN launch scope, never proof that Start-Process did not run.
  try {
    const saved = await readJSON(attempt.statePath);
    assert.equal(saved.session, attempt.session); assert.equal(saved.launchId, attempt.launchId);
    assert(samePath(saved.exe, attempt.exe), 'Launch executable differs');
    assert(Number.isSafeInteger(saved.pid) && saved.pid > 0 && saved.started, 'Incomplete launch identity');
    const observed = await probe(attempt.statePath);
    assert.equal(observed.pid, saved.pid); assert.equal(observed.started, saved.started);
    assert.equal(observed.session, saved.session); assert(samePath(observed.exe, saved.exe), 'Cleanup proof no longer matches original state');
    if (observed.state === 'Absent') return { state: 'ClientAbsent', originalOutcome: 'NotInferred', saved };
    assert.equal(observed.state, 'OwnedLive', 'Client identity reused/inaccessible/unknown; do not close');
    await close(attempt.statePath, saved);
    return { state: 'ClosedExactClient', saved };
  } catch (error) { return { state: 'UnknownLaunch', error: error.message, nextAction: 'Inspect this original state/intent; no new Launch, process-pattern kill or session create.' }; }
}
