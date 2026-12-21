// Pure contract tests + OWN disposable child-CLI/Git regression; NO host calls.
// Importing the guarded runner never invokes its postinstall main.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { createHash } from 'node:crypto';
import { execFile } from 'node:child_process';
import { promisify } from 'node:util';
import { mkdtemp, mkdir, writeFile, readFile, copyFile, rm, access, stat } from 'node:fs/promises';
import { join, resolve } from 'node:path';
import { tmpdir } from 'node:os';
import { packagedFiles, fingerprint, canonicalRoot, targetFingerprint, targetPath, oldPath, oldFingerprint, retained034Path, retained034Fingerprint, validateRelease, rpcEnvelope, initializeOwnedGitFixture, verifyForeignRefusal, verifyOperationFormatRefusals } from './operations-installed-rpc.mjs';

const release = () => ({ id: 'boy-scout-wishes', version: '0.3.6', fingerprint: targetFingerprint, packagePath: targetPath, repositoryRoot: canonicalRoot, installedAt: '2026-12-21T12:00:00Z' });
test('release receipt must identify exact immutable036/root/version/fingerprint;035/034 retained separately', () => {
  validateRelease(release());
  for (const patch of [{ id: 'other' }, { version: '0.3.5' }, { fingerprint: '0'.repeat(64) }, { packagePath: `${targetPath}-other` }, { repositoryRoot: 'D:/foreign' }, { installedAt: '' }])
    assert.throws(() => validateRelease({ ...release(), ...patch }));
  assert(oldPath.endsWith(`/0.3.5-${oldFingerprint.slice(0, 16)}`));
  assert(retained034Path.endsWith(`/0.3.4-${retained034Fingerprint.slice(0, 16)}`));
});
test('fingerprint uses installer ordered eight filenames+bytes then normalized deployment JSON', () => {
  const buffers = Object.fromEntries([...packagedFiles].reverse().map(f => [f, Buffer.from(`own:${f}`)]));
  const deployment = { repositoryRoot: canonicalRoot }, h = createHash('sha256');
  for (const f of packagedFiles) { h.update(f); h.update(buffers[f]); }
  h.update(JSON.stringify(deployment));
  assert.equal(fingerprint(buffers, deployment), h.digest('hex'));
  assert.notEqual(fingerprint({ ...buffers, 'src/rpc.mjs': Buffer.from('drift') }, deployment), fingerprint(buffers, deployment));
  assert.notEqual(fingerprint(buffers, { repositoryRoot: 'D:/foreign' }), fingerprint(buffers, deployment));
});
test('host success envelope is output, never SDK data or inferred successful exit', () => {
  assert.deepEqual(rpcEnvelope({ exit: 0, value: { output: { state: 'confirmed' } } }), { state: 'confirmed' });
  assert.throws(() => rpcEnvelope({ exit: 0, value: { data: {} } }));
  assert.throws(() => rpcEnvelope({ exit: 1, value: { output: {} } }));
});
test('schema and declared owner refusals need actual nonzero exit and exact typed error', () => {
  const invalid = { type: 'rpc.invalid_input', message: 'invalid' };
  assert.equal(rpcEnvelope({ exit: 1, value: invalid }, 'rpc.invalid_input'), invalid);
  const unavailable = { type: 'unavailable', message: 'unavailable', data: { reason: 'OWN reason' } };
  assert.equal(rpcEnvelope({ exit: 1, value: unavailable }, 'unavailable'), unavailable);
  for (const value of [{ ...unavailable, type: 'rpc.invalid_output' }, { ...unavailable, data: {} }, { ...unavailable, data: { reason: 17 } }, { ...unavailable, data: { reason: 'x', extra: true } }])
    assert.throws(() => rpcEnvelope({ exit: 1, value }, 'unavailable'));
  assert.throws(() => rpcEnvelope({ exit: 0, value: invalid }, 'rpc.invalid_input'));
});

test('foreign refusal awaits catalog readiness and uses separate evidence before ONE strict status call', async () => {
  const directory = 'D:/OWN/foreign', trace = [];
  let release;
  const ready = new Promise(resolve => { release = resolve; });
  const probe = verifyForeignRefusal(directory, async (actualDirectory, evidenceFile) => {
    trace.push(['catalog', actualDirectory, evidenceFile]);
    await ready;
    trace.push(['ready']);
  }, async (...args) => {
    trace.push(['status', ...args]);
    return rpcEnvelope({ exit: 1, value: { type: 'unavailable', message: 'unavailable', data: { reason: 'Не относится к проекту-владельцу.' } } }, args[3]);
  });
  assert.deepEqual(trace, [['catalog', directory, 'foreign-catalog.json']]);
  release(); await probe;
  assert.deepEqual(trace, [['catalog', directory, 'foreign-catalog.json'], ['ready'], ['status', directory, 'status', { directory }, 'unavailable']]);
});

test('foreign readiness failure dispatches ZERO status calls without fallback', async () => {
  for (const reason of ['unavailable', 'failed', 'duplicate', 'wrong source', 'wrong location', 'no RPC']) {
    let calls = 0;
    const failure = new Error(reason);
    await assert.rejects(verifyForeignRefusal('D:/OWN/foreign', async () => { throw failure; }, async () => { calls++; }), error => error === failure);
    assert.equal(calls, 0, reason);
  }
});

test('036 exact-length invalid hex uses strict owner unavailable, never builtin or input-schema fallback', async () => {
  const directory = 'D:/OWN/fixture';
  const input = { directory, taskId: 1, requestId: 'a'.repeat(32) };
  const decision = { ...input, expectedRevision: 'b'.repeat(64), reason: 'OWN', confirmed: true, acceptUnknownScope: true };
  const calls = [];
  await verifyOperationFormatRefusals(directory, input, decision, async (actual, method, value, error) => {
    calls.push({ method, value }); assert.equal(actual, directory); assert.equal(error, 'unavailable');
    const size = value.requestId === input.requestId ? 64 : 32;
    assert.equal((size === 32 ? value.requestId : value.expectedRevision).length, size);
    return rpcEnvelope({ exit: 1, value: { type: 'unavailable', message: 'unavailable', data: { reason: `${size} lowercase hex` } } }, error);
  });
  assert.equal(calls.length, 6);
  assert.equal(calls.filter(c => c.method === 'inspectOperation').length, 2);
  assert.equal(calls.filter(c => c.method === 'resolveInterrupted').length, 4);
  for (const type of ['rpc.invalid_input', 'rpc.unavailable']) {
    let attempts = 0;
    await assert.rejects(verifyOperationFormatRefusals(directory, input, decision, async (actual, method, value, error) => {
      attempts++; return rpcEnvelope({ exit: 1, value: { type, message: 'wrong boundary' } }, error);
    }));
    assert.equal(attempts, 1, 'No retry/fallback after wrong error layer');
  }
  await assert.rejects(verifyOperationFormatRefusals(directory, input, decision, async () => ({ data: { reason: 'wrong reason' } })));
});

test('foreign refusal rejects builtin rpc.unavailable and wrong/missing owner reason after readiness', async () => {
  for (const value of [
    { type: 'rpc.unavailable', message: 'RPC is unavailable: boy-scout-wishes' },
    { type: 'unavailable', message: 'unavailable', data: { reason: 'different reason' } },
    { type: 'unavailable', message: 'unavailable', data: {} },
  ]) {
    let calls = 0;
    await assert.rejects(verifyForeignRefusal('D:/OWN/foreign', async () => {}, async (directory, method, input, expectedError) => {
      calls++;
      return rpcEnvelope({ exit: 1, value }, expectedError);
    }));
    assert.equal(calls, 1, 'No POST retry on refusal mismatch');
  }
});

test('OWN local hooks/signing settings protect real child CLI claim -> Git worktree add against fake global config', async t => {
  const parent = join(tmpdir(), 'opencode'); await mkdir(parent, { recursive: true });
  const out = await mkdtemp(join(parent, 'wish29-installed-host-hooks-'));
  t.after(() => rm(out, { recursive: true, force: true })); // Only this disposable OWN tree.
  const root = join(out, 'repo'), foreign = join(out, 'foreign'), control = join(out, 'positive-control');
  const emptyHooks = join(out, 'empty-hooks'), fakeHooks = join(out, 'fake-global-hooks');
  const marker = join(out, 'protected-hook-marker'), controlMarker = join(out, 'positive-hook-marker');
  const fakeGlobal = join(out, 'OWN-global.gitconfig');
  for (const dir of [root, foreign, control, emptyHooks, fakeHooks]) await mkdir(dir);
  const quoteConfig = value => `"${value.replaceAll('\\', '/').replaceAll('"', '\\"')}"`;
  await writeFile(fakeGlobal, `[core]\n hooksPath = ${quoteConfig(fakeHooks)}\n[commit]\n gpgsign = true\n[gpg]\n program = ${quoteConfig(join(out, 'signing-must-not-run'))}\n[user]\n name = OWN hook fixture\n email = own-fixture@example.invalid\n`);
  // Git's shell builtin printf only; marker destination is OWN child environment.
  await writeFile(join(fakeHooks, 'post-checkout'), '#!/bin/sh\nprintf "%s\\n" "OWN fake post-checkout" >> "$OWN_GIT_HOOK_MARKER"\n', { mode: 0o755 });
  const env = { ...process.env, GIT_CONFIG_GLOBAL: fakeGlobal, GIT_CONFIG_NOSYSTEM: '1', OWN_GIT_HOOK_MARKER: marker };
  for (const key of ['GIT_CONFIG_PARAMETERS', 'GIT_CONFIG_COUNT', 'BOY_SCOUT_VERIFY_SESSION', 'BOY_SCOUT_LOCK_PARENT', 'OPENCODE_SESSION_ID']) delete env[key];
  const exec = promisify(execFile);
  const run = async (file, args, cwd, extra = {}) => (await exec(file, args, { cwd, env: { ...env, ...extra }, windowsHide: true, timeout: 60000, maxBuffer: 2 * 1024 * 1024, encoding: 'utf8' })).stdout.trim();
  const rawGit = (args, dir, extra) => run('git', args, dir, extra);
  // Same defense-in-depth -c adapter as runner, but child CLI below gets NO -c.
  const git = (args, dir) => rawGit(['-c', `core.hooksPath=${emptyHooks}`, '-c', 'commit.gpgsign=false', ...args], dir);
  for (const dir of [root, foreign]) await initializeOwnedGitFixture(dir, emptyHooks, git);
  for (const dir of [root, foreign]) {
    assert.equal(await rawGit(['config', '--local', '--get', 'core.hooksPath'], dir), emptyHooks);
    assert.equal(await rawGit(['config', '--local', '--get', 'commit.gpgsign'], dir), 'false');
    assert.equal(await rawGit(['config', '--get', 'commit.gpgsign'], dir), 'false');
  }
  assert.equal(await rawGit(['config', '--file', fakeGlobal, '--get', 'commit.gpgsign'], root), 'true');
  const fakeBefore = await readFile(fakeGlobal);

  // Harmless positive control: prove THIS fake global hook really runs on a
  // disposable worktree when local protection is absent; never reads real global.
  await git(['init', '-q', '--template=', '-b', 'main'], control);
  await writeFile(join(control, 'own.txt'), 'OWN positive control\n');
  await rawGit(['add', '.'], control);
  await rawGit(['-c', 'commit.gpgsign=false', 'commit', '-qm', 'OWN positive control baseline'], control);
  await rawGit(['worktree', 'add', '-q', '--no-track', '-b', 'own-positive', join(out, 'positive-worktree'), 'main'], control, { OWN_GIT_HOOK_MARKER: controlMarker });
  assert.equal((await readFile(controlMarker, 'utf8')).trim(), 'OWN fake post-checkout');

  await mkdir(join(root, 'scripts'));
  const scripts = ['wishes.ps1', 'workspace-lock.ps1', 'wish-lock-lifecycle.ps1', 'wish-pool-status.ps1', 'wish-pool-task.ps1'];
  for (const name of scripts) await copyFile(join(canonicalRoot, 'scripts', name), join(root, 'scripts', name));
  const cliHash = createHash('sha256').update(await readFile(join(root, 'scripts/wishes.ps1'))).digest('hex');
  await writeFile(join(root, '.gitignore'), '/.agent-work/\n/artifacts/\n');
  await rawGit(['add', '.'], root);
  await rawGit(['commit', '-qm', 'OWN actual current canonical CLI baseline'], root); // No per-command signing override.
  const cli = (...args) => run('pwsh', ['-NoProfile', '-File', join(root, 'scripts/wishes.ps1'), ...args, ...(args[0] === 'list' ? ['-Json'] : [])], root);
  await cli('add', '-Title', 'OWN hook-isolation fixture');
  await cli('claim', '-Id', '1', '-Session', 'ses_ownedHookRegression', '-Agent', 'pool-1');
  const claim = JSON.parse(await cli('list', '-Id', '1'))[0];
  const worktree = `${root}-wish-000001`;
  assert.equal(claim.Id, 1); assert.equal(claim.Status, 'active'); assert.equal(claim.Session, 'ses_ownedHookRegression');
  const actualDirectory = await stat(claim.Worktree, { bigint: true });
  const expectedDirectory = await stat(worktree, { bigint: true });
  assert(actualDirectory.isDirectory() && expectedDirectory.isDirectory(), 'Both OWN worktree paths must exist as directories');
  assert(actualDirectory.ino > 0n && expectedDirectory.ino > 0n, 'Filesystem identity unavailable; do not infer equality from a Windows alias');
  assert.equal(actualDirectory.dev, expectedDirectory.dev);
  assert.equal(actualDirectory.ino, expectedDirectory.ino);
  assert.equal(await rawGit(['branch', '--show-current'], worktree), 'wishes/wish-000001');
  assert.equal(await rawGit(['config', '--local', '--get', 'core.hooksPath'], worktree), emptyHooks);
  assert.equal(await rawGit(['config', '--local', '--get', 'commit.gpgsign'], worktree), 'false');
  assert.equal(await rawGit(['config', '--get', 'commit.gpgsign'], worktree), 'false');
  await assert.rejects(access(marker), { code: 'ENOENT' });
  assert.deepEqual(await readFile(fakeGlobal), fakeBefore);
  console.log(JSON.stringify({ proof: 'OWN real child claim/worktree isolation', cliSha256: cliHash, childExit: 0, syntheticSession: claim.Session,
    worktree: claim.Worktree, positiveHookRan: true, protectedHookRan: false, inheritedLocalSigning: false, realGlobalEdited: false, hostCalled: false }));
});
