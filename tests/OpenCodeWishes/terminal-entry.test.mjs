import assert from 'node:assert/strict';
import { execFile } from 'node:child_process';
import { promisify } from 'node:util';
import { mkdtemp, mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import test from 'node:test';

const exec = promisify(execFile), helper = resolve('tests/OpenCodeWishes/terminal.ps1');
async function fixture() {
  assert(process.env.BOY_SCOUT_VERIFY_SESSION, 'Use invoke-verify.ps1');
  await mkdir('artifacts', { recursive: true });
  const root = await mkdtemp(resolve('artifacts/terminal-entry-')), state = join(root, 'absent.json');
  // Inert, absent process identity; neither check attaches a console, launches a
  // client, activates a window or touches a production session/queue record.
  await writeFile(state, JSON.stringify({ pid: 2147483647, started: '2020-01-01T00:00:00.0000000Z', exe: 'C:/absent/opencode.exe', session: 'own-entry-fixture' }));
  return state;
}
test('isolated -File entry accepts the read-only process probe', async () => {
  const state = await fixture();
  const result = await exec('pwsh', ['-NoProfile', '-File', helper, '-Action', 'Process', '-StatePath', state], { windowsHide: true, timeout: 15000 });
  assert.equal(JSON.parse(result.stdout).state, 'Absent');
});
test('in-process invocation is rejected before console attachment', async () => {
  const state = await fixture();
  await assert.rejects(exec('pwsh', ['-NoProfile', '-Command', `& '${helper.replaceAll("'", "''")}' -Action Process -StatePath '${state.replaceAll("'", "''")}'`],
    { windowsHide: true, timeout: 15000 }), error => {
    assert.equal(error.code, 1);
    assert.match(error.stderr, /separate pwsh -NoProfile -File process/);
    return true;
  });
});
