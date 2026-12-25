import { readFile, writeFile } from 'node:fs/promises';
import { join, resolve } from 'node:path';
import { verifyNativeReuse } from './runtime-safety.mjs';
import assert from 'node:assert/strict';

export async function reuseScrollFixture(previous, { api, run, proof, clientProof = previous }) {
  const owned = JSON.parse(await readFile(join(previous, 'owned.json'), 'utf8'));
  // Later attempts reuse the original repo/session but have their own process
  // receipt. Reference it, never copy/edit historical identity or infer absence
  // from an earlier PID which the OS may have since reused.
  const recent = JSON.parse(await readFile(join(clientProof, 'owned.json'), 'utf8'));
  assert.equal(recent.session, owned.session, 'Latest client belongs to another fixture session');
  assert.equal(resolve(recent.repo).toLowerCase(), resolve(owned.repo).toLowerCase(), 'Latest client belongs to another fixture root');
  const identityPath = join(previous, 'native-session.json');
  const clientPath = join(previous, 'client.json'), recentClient = join(clientProof, 'client.json');
  // The earlier scroll fixture stored the same explicit identity in owned.json.
  // Adapt that record in memory; never overwrite the historical evidence.
  const checked = await verifyNativeReuse(previous, {
    readJSON: async path => path === identityPath ? { id: owned.session, location: { directory: owned.repo } } : JSON.parse(await readFile(path === clientPath ? recentClient : path, 'utf8')),
    probe: async () => JSON.parse(await run('pwsh', ['-NoProfile', '-File', 'tests/OpenCodeWishes/terminal.ps1', '-Action', 'Process', '-StatePath', recentClient])),
    api,
  });
  await writeFile(join(proof, 'reuse-checked.json'), JSON.stringify({ ...checked, clientProof }, null, 2));
  return owned;
}
