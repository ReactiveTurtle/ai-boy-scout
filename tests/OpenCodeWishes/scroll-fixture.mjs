import { readFile, writeFile } from 'node:fs/promises';
import { join } from 'node:path';
import { verifyNativeReuse } from './runtime-safety.mjs';

export async function reuseScrollFixture(previous, { api, run, proof }) {
  const owned = JSON.parse(await readFile(join(previous, 'owned.json'), 'utf8'));
  const identityPath = join(previous, 'native-session.json');
  // The earlier scroll fixture stored the same explicit identity in owned.json.
  // Adapt that record in memory; never overwrite the historical evidence.
  const checked = await verifyNativeReuse(previous, {
    readJSON: async path => path === identityPath ? { id: owned.session, location: { directory: owned.repo } } : JSON.parse(await readFile(path, 'utf8')),
    probe: async state => JSON.parse(await run('pwsh', ['-NoProfile', '-File', 'tests/OpenCodeWishes/terminal.ps1', '-Action', 'Process', '-StatePath', state])),
    api,
  });
  await writeFile(join(proof, 'reuse-checked.json'), JSON.stringify(checked, null, 2));
  return owned;
}
