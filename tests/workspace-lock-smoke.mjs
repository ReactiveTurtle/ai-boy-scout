import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { mkdtemp, mkdir, copyFile, writeFile, readFile, readdir, rm } from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Run through scripts/invoke-verify.ps1.');
const session = process.env.BOY_SCOUT_VERIFY_SESSION;
const repository = fileURLToPath(new URL('../', import.meta.url));
const scratch = await mkdtemp(path.join(repository, 'artifacts', 'workspace-lock-smoke-'));
const children = [];
const quote = value => `'${value.replaceAll("'", "''")}'`;
const delay = ms => new Promise(resolve => setTimeout(resolve, ms));

function startPowerShell(command) {
  const env = { ...process.env };
  delete env.BOY_SCOUT_VERIFY_SESSION;
  delete env.BOY_SCOUT_UPDATE_SESSION;
  const child = spawn('powershell.exe', ['-NoProfile', '-NonInteractive', '-OutputFormat', 'Text', '-ExecutionPolicy', 'Bypass',
    '-EncodedCommand', Buffer.from(command, 'utf16le').toString('base64')], { env, windowsHide: true });
  const result = { child, output: '', code: undefined };
  child.stdout.on('data', data => { result.output += data.toString(); });
  child.stderr.on('data', data => { result.output += data.toString(); });
  result.done = new Promise((resolve, reject) => {
    child.on('error', reject);
    child.on('exit', code => { result.code = code; resolve(code); });
  });
  children.push(result);
  return result;
}

async function waitFor(predicate, message, related = []) {
  const deadline = Date.now() + 25_000;
  while (Date.now() < deadline) {
    if (await predicate()) return;
    await delay(50);
  }
  throw new Error(`${message}\n${related.map(item => item.output).join('\n')}`);
}

async function fixture(name) {
  const root = path.join(scratch, name);
  await mkdir(path.join(root, 'scripts'), { recursive: true });
  await mkdir(path.join(root, 'artifacts'));
  for (const script of ['invoke-verify.ps1', 'invoke-update.ps1', 'workspace-lock.ps1', 'wish-lock-lifecycle.ps1']) {
    await copyFile(path.join(repository, 'scripts', script), path.join(root, 'scripts', script));
  }
  const trace = path.join(root, 'trace');
  await writeFile(trace, '');
  return {
    root,
    trace,
    async entries() { return (await readFile(trace, 'utf8')).trim().split(/\r?\n/).filter(Boolean); },
    async release(id) { await writeFile(path.join(root, `${id}.gate`), ''); },
    start(kind, id, extra = '') {
      // Opening an independent exclusive file inside the protected command
      // makes overlapping execution fail rather than relying on timestamps.
      const command = `$ErrorActionPreference = 'Stop'; ` +
        `$exclusive = [IO.File]::Open(${quote(path.join(root, 'critical'))}, 'OpenOrCreate', 'ReadWrite', 'None'); ` +
        `try { [IO.File]::AppendAllText(${quote(trace)}, ${quote(`start:${id}\n`)}); ` +
        `$deadline = [DateTime]::UtcNow.AddSeconds(60); ` +
        `while (-not (Test-Path -LiteralPath ${quote(path.join(root, `${id}.gate`))})) { ` +
        `if ([DateTime]::UtcNow -gt $deadline) { throw 'Gate timeout' }; Start-Sleep -Milliseconds 50 }; ` +
        `[IO.File]::AppendAllText(${quote(trace)}, ${quote(`end:${id}\n`)}); ${extra} } finally { $exclusive.Dispose() }`;
      return this.raw(kind, command);
    },
    raw(kind, command) {
      return startPowerShell(`& ${quote(path.join(root, 'scripts', `invoke-${kind}.ps1`))} ` +
        `-SessionId ${quote(session)} -Command ${quote(command)}; exit $LASTEXITCODE`);
    },
  };
}

async function started(f, id, child) {
  await waitFor(async () => (await f.entries()).includes(`start:${id}`), `Command ${id} did not start`, [child]);
}

async function queued(child, position) {
  await waitFor(() => child.output.includes(`queue at position ${position} `) &&
    child.output.includes(`Queue position: ${position} of `),
    `Expected queue position ${position}`, [child]);
}

async function success(child) {
  await waitFor(() => child.code !== undefined, 'Child did not finish', [child]);
  assert.equal(await child.done, 0, child.output);
}

try {
  for (const kind of ['verify', 'update']) {
    const f = await fixture(`fifo-${kind}`);
    const owner = f.start(kind, 'owner');
    await started(f, 'owner', owner);
    const first = f.start(kind, 'first');
    await queued(first, 1);
    const cancelled = f.start(kind, 'cancelled');
    await queued(cancelled, 2);
    const third = f.start(kind, 'third');
    await queued(third, 3);
    assert.match(third.output, /Owner: session/);
    cancelled.child.kill();
    await cancelled.done;
    const fourth = f.start(kind, 'fourth');
    await queued(fourth, 3);
    for (const id of ['first', 'third', 'fourth']) await f.release(id);
    await f.release('owner');
    for (const child of [owner, first, third, fourth]) await success(child);
    assert.deepEqual(await f.entries(), ['start:owner', 'end:owner', 'start:first', 'end:first',
      'start:third', 'end:third', 'start:fourth', 'end:fourth']);
    for (const directory of (await readdir(path.join(f.root, 'artifacts'))).filter(name => name.endsWith('.queue'))) {
      assert.deepEqual(await readdir(path.join(f.root, 'artifacts', directory)), []);
    }
    console.log(`PASS ${kind}: FIFO, same-session independent requests, exclusive execution, abandoned middle ticket, empty queue`);

    const crash = await fixture(`crash-${kind}`);
    const holder = crash.start(kind, 'holder');
    await started(crash, 'holder', holder);
    const head = crash.start(kind, 'head');
    await queued(head, 1);
    const survivor = crash.start(kind, 'survivor');
    await queued(survivor, 2);
    head.child.kill();
    await head.done;
    await waitFor(() => survivor.output.includes('Queue position: 1 of 1.'), 'Dead head was not skipped', [survivor]);
    holder.child.kill();
    await holder.done;
    await started(crash, 'survivor', survivor);
    await crash.release('survivor');
    await success(survivor);
    assert.deepEqual(await crash.entries(), ['start:holder', 'start:survivor', 'end:survivor']);
    console.log(`PASS ${kind}: killed queue head and killed lock owner do not block progress`);

    const errors = await fixture(`errors-${kind}`);
    const native = errors.raw(kind, 'cmd.exe /c exit 23');
    await waitFor(() => native.code !== undefined, 'Native exit timed out', [native]);
    assert.equal(native.code, 23, native.output);
    const exception = errors.raw(kind, "throw 'expected failure'");
    await waitFor(() => exception.code !== undefined, 'Exception timed out', [exception]);
    assert.notEqual(exception.code, 0, exception.output);
    const next = errors.raw(kind, "Write-Host 'after failure'");
    await success(next);
    assert.match(next.output, /after failure/);
    console.log(`PASS ${kind}: native exit code, exception, lock release after failure`);
  }

  const legacy = await fixture('legacy');
  const lockPath = path.join(legacy.root, 'artifacts', 'build-test.lock');
  const legacyGate = path.join(legacy.root, 'legacy.gate');
  const oldOwner = startPowerShell(`$ErrorActionPreference = 'Stop'; ` +
    `$lock = [IO.File]::Open(${quote(lockPath)}, 'OpenOrCreate', 'ReadWrite', 'Read'); ` +
    `try { $bytes = [Text.Encoding]::UTF8.GetBytes(' {"sessionId":"legacy-owner","processId":1,"hostName":"test","startedAt":"test","command":"legacy"}'); ` +
    `$lock.SetLength(0); $lock.Write($bytes, 0, $bytes.Length); $lock.Flush($true); Write-Host 'legacy ready'; ` +
    `while (-not (Test-Path -LiteralPath ${quote(legacyGate)})) { Start-Sleep -Milliseconds 50 } } finally { $lock.Dispose() }`);
  await waitFor(() => oldOwner.output.includes('legacy ready'), 'Legacy owner not ready', [oldOwner]);
  const newWaiter = legacy.raw('verify', "Write-Host 'new owner'");
  await waitFor(() => newWaiter.output.includes("Owner: session 'legacy-owner'"), 'Legacy owner was not reported', [newWaiter]);
  await writeFile(legacyGate, '');
  await success(oldOwner);
  await success(newWaiter);
  console.log('PASS compatibility: queue waits for an existing owner without a queue ticket');

  const nested = await fixture('lock-order');
  const build = nested.start('verify', 'build');
  await started(nested, 'build', build);
  const update = nested.start('update', 'update');
  await waitFor(() => update.output.includes('TodoGraph update lock acquired') &&
    update.output.includes('Queue position: 1 of 1.'), 'Update did not wait for build while holding update lock', [update]);
  const laterBuild = nested.start('verify', 'later-build');
  await queued(laterBuild, 2);
  const laterUpdate = nested.start('update', 'later-update');
  await waitFor(() => laterUpdate.output.includes('waiting for the TodoGraph update lock'), 'Second update bypassed update lock', [laterUpdate]);
  for (const id of ['update', 'later-build', 'later-update', 'build']) await nested.release(id);
  for (const child of [build, update, laterBuild, laterUpdate]) await success(child);
  assert.deepEqual(await nested.entries(), ['start:build', 'end:build', 'start:update', 'end:update',
    'start:later-build', 'end:later-build', 'start:later-update', 'end:later-update']);
  const reversed = nested.raw('verify', `& ${quote(path.join(nested.root, 'scripts', 'invoke-update.ps1'))} ` +
    `-SessionId ${quote(session)} -Command 'Write-Host forbidden'`);
  await waitFor(() => reversed.code !== undefined, 'Reversed order did not finish', [reversed]);
  assert.notEqual(reversed.code, 0, reversed.output);
  assert.match(reversed.output, /Lock order must be update/);
  console.log('PASS lock order: update holds update lock while queued for build; FIFO in both queues; reverse order rejected');

  const publication = await fixture('publication-version');
  const artifact = path.join(publication.root, 'built-version');
  const published = path.join(publication.root, 'published-version');
  const publishGate = path.join(publication.root, 'publish.gate');
  const readyGate = path.join(publication.root, 'ready.gate');
  const waitGate = gate => `$deadline = [DateTime]::UtcNow.AddSeconds(60); ` +
    `while (-not (Test-Path -LiteralPath ${quote(gate)})) { ` +
    `if ([DateTime]::UtcNow -gt $deadline) { throw 'Phase gate timeout' }; Start-Sleep -Milliseconds 50 }; `;
  const publishing = publication.raw('update',
    `[IO.File]::WriteAllText(${quote(artifact)}, 'version-A'); Write-Host 'build phase complete'; ` +
    waitGate(publishGate) +
    `Copy-Item -LiteralPath ${quote(artifact)} -Destination ${quote(published)}; Write-Host 'publish phase complete'; ` +
    waitGate(readyGate) + "Write-Host 'readiness phase complete'");
  await waitFor(() => publishing.output.includes('build phase complete'), 'Update did not finish build phase', [publishing]);
  const competingBuild = publication.raw('verify',
    `[IO.File]::WriteAllText(${quote(artifact)}, 'version-B'); Write-Host 'competing build complete'`);
  await queued(competingBuild, 1);
  assert.equal(await readFile(artifact, 'utf8'), 'version-A');
  assert.equal(competingBuild.code, undefined, competingBuild.output);
  await writeFile(publishGate, '');
  await waitFor(() => publishing.output.includes('publish phase complete'), 'Update did not finish publication', [publishing]);
  assert.equal(await readFile(published, 'utf8'), 'version-A');
  assert.equal(await readFile(artifact, 'utf8'), 'version-A');
  assert.equal(competingBuild.code, undefined, competingBuild.output);
  assert.ok(!competingBuild.output.includes('competing build complete'), competingBuild.output);
  await writeFile(readyGate, '');
  await success(publishing);
  await success(competingBuild);
  assert.equal(await readFile(artifact, 'utf8'), 'version-B');
  assert.equal(await readFile(published, 'utf8'), 'version-A');
  console.log('PASS publication: build lock stays held between build and publish and through readiness; competing build cannot replace published version');
} finally {
  for (const result of children) {
    if (result.code === undefined) result.child.kill();
  }
  await Promise.allSettled(children.map(result => result.done));
  await rm(scratch, { recursive: true, force: true });
}
