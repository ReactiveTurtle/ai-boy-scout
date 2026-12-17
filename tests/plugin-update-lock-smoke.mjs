import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { copyFile, mkdir, mkdtemp, writeFile, access } from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Run through scripts/invoke-verify.ps1.');
const repository = fileURLToPath(new URL('../', import.meta.url));
const scratch = await mkdtemp(path.join(repository, 'artifacts', 'plugin-update-lock-smoke-'));
const children = [];
const session = process.env.BOY_SCOUT_VERIFY_SESSION;
const quote = value => `'${value.replaceAll("'", "''")}'`;
const delay = ms => new Promise(resolve => setTimeout(resolve, ms));
const exists = file => access(file).then(() => true, () => false);

function shell(command) {
  // These children exercise copied wrappers with fixture-only file actions, not real builds or deployments.
  const env = { ...process.env };
  for (const key of ['BOY_SCOUT_VERIFY_SESSION', 'BOY_SCOUT_UPDATE_SESSION', 'BOY_SCOUT_PLUGIN_UPDATE_SESSION', 'BOY_SCOUT_PLUGIN_UPDATE_ID']) delete env[key];
  const child = spawn('powershell.exe', ['-NoProfile', '-NonInteractive', '-OutputFormat', 'Text', '-ExecutionPolicy', 'Bypass',
    '-EncodedCommand', Buffer.from("$ErrorActionPreference = 'Stop'; " + command, 'utf16le').toString('base64')], { env, windowsHide: true });
  const result = { child, code: undefined, output: '' };
  child.stdout.on('data', data => { result.output += data; });
  child.stderr.on('data', data => { result.output += data; });
  result.done = new Promise((resolve, reject) => {
    child.on('error', reject);
    child.on('exit', code => { result.code = code; resolve(code); });
  });
  children.push(result); return result;
}

async function wait(predicate, description, related = []) {
  const deadline = Date.now() + 25000;
  while (Date.now() < deadline) {
    if (await predicate()) return;
    await delay(50);
  }
  throw new Error(`${description}\n${related.map(item => item.output).join('\n')}`);
}
async function success(child) {
  await wait(() => child.code !== undefined, 'Child did not finish', [child]);
  assert.equal(await child.done, 0, child.output);
}
async function fixture(name) {
  const root = path.join(scratch, name);
  await mkdir(path.join(root, 'scripts'), { recursive: true });
  await mkdir(path.join(root, 'artifacts'));
  for (const file of ['workspace-lock.ps1', 'wish-lock-lifecycle.ps1', 'invoke-verify.ps1', 'invoke-update.ps1', 'invoke-plugin-update.ps1']) {
    await copyFile(path.join(repository, 'scripts', file), path.join(root, 'scripts', file));
  }
  const marker = (id, phase) => path.join(root, `${id}.${phase}`);
  const gate = id => `$deadline = [DateTime]::UtcNow.AddSeconds(60); while (-not (Test-Path -LiteralPath ${quote(marker(id, 'release'))})) { ` +
    `if ([DateTime]::UtcNow -gt $deadline) { throw 'Owned fixture gate timed out' }; Start-Sleep -Milliseconds 50 }; `;
  function raw(kind, command, pluginId, buildCommand) {
    let invoke = `& ${quote(path.join(root, 'scripts', `invoke-${kind}.ps1`))} -SessionId ${quote(session)} -Command ${quote(command)}`;
    if (pluginId) invoke += ` -PluginId ${quote(pluginId)}`;
    if (buildCommand) invoke += ` -BuildCommand ${quote(buildCommand)}`;
    return shell(invoke + '; exit $LASTEXITCODE');
  }
  function start(kind, id, pluginId, buildCommand) {
    const shared = pluginId ? 'ReadWrite' : 'None';
    const command = `$ErrorActionPreference = 'Stop'; ` +
      `$globalLatch = [IO.File]::Open(${quote(path.join(root, 'independent-global-latch'))}, 'OpenOrCreate', 'ReadWrite', '${shared}'); ` +
      `$localLatch = $null; try { ` +
      (pluginId ? `$localLatch = [IO.File]::Open(${quote(path.join(root, `independent-${pluginId}-latch`))}, 'OpenOrCreate', 'ReadWrite', 'None'); ` : '') +
      `[IO.File]::WriteAllText(${quote(marker(id, 'start'))}, 'started'); ` + gate(id) +
      `[IO.File]::WriteAllText(${quote(marker(id, 'end'))}, 'ended') ` +
      `} finally { if ($null -ne $localLatch) { $localLatch.Dispose() }; $globalLatch.Dispose() }`;
    return raw(kind, command, pluginId, buildCommand);
  }
  return {
    root, marker, raw, start,
    release: id => writeFile(marker(id, 'release'), 'release'),
    started: (id, child) => wait(() => exists(marker(id, 'start')), `Command ${id} did not start`, [child]),
  };
}
async function queued(child, description, position = 1) {
  await wait(() => child.output.includes(`waiting for the ${description} lock. Queue position: ${position} of `),
    `Not waiting for ${description} at ${position}`, [child]);
}

try {
  const parallel = await fixture('parallel-and-local-fifo');
  const alpha = parallel.start('plugin-update', 'alpha-first', 'alpha');
  await parallel.started('alpha-first', alpha);
  const beta = parallel.start('plugin-update', 'beta', 'beta');
  await parallel.started('beta', beta);
  assert.equal(alpha.code, undefined, alpha.output);
  const alphaSecond = parallel.start('plugin-update', 'alpha-second', 'alpha');
  await queued(alphaSecond, "Plugin 'alpha' update");
  assert.equal(await exists(parallel.marker('alpha-second', 'start')), false);
  await parallel.release('alpha-first'); await success(alpha);
  await parallel.started('alpha-second', alphaSecond);
  assert.equal(beta.code, undefined, beta.output);
  await parallel.release('alpha-second'); await parallel.release('beta');
  await success(alphaSecond); await success(beta);
  console.log('PASS different IDs execute concurrently; same ID is exclusive FIFO without monopolizing shared build outputs.');

  const fairness = await fixture('full-update-fences-readers');
  const activeA = fairness.start('plugin-update', 'a', 'alpha'); await fairness.started('a', activeA);
  const activeB = fairness.start('plugin-update', 'b', 'beta'); await fairness.started('b', activeB);
  const full = fairness.start('update', 'full'); await queued(full, 'TodoGraph update');
  const late = fairness.start('plugin-update', 'late', 'gamma'); await queued(late, 'TodoGraph deployment admission', 2);
  assert.match(full.output, /Shared gate: last entrant/);
  await fairness.release('a'); await success(activeA);
  assert.equal(await exists(fairness.marker('full', 'start')), false, 'Full update overlapped the second reader');
  assert.equal(await exists(fairness.marker('late', 'start')), false, 'New reader bypassed a queued writer');
  await fairness.release('b'); await success(activeB); await fairness.started('full', full);
  assert.equal(await exists(fairness.marker('late', 'start')), false);
  await fairness.release('full'); await success(full); await fairness.started('late', late);
  await fairness.release('late'); await success(late);
  console.log('PASS full update excludes every plugin and is not starved by a newer plugin admission.');

  const writerFirst = await fixture('writer-then-reader-cohort');
  const writer = writerFirst.start('update', 'full'); await writerFirst.started('full', writer);
  const readerA = writerFirst.start('plugin-update', 'a', 'alpha'); await queued(readerA, 'TodoGraph deployment admission');
  const readerB = writerFirst.start('plugin-update', 'b', 'beta'); await queued(readerB, 'TodoGraph deployment admission', 2);
  await writerFirst.release('full'); await success(writer);
  await writerFirst.started('a', readerA); await writerFirst.started('b', readerB);
  for (const id of ['a', 'b']) await writerFirst.release(id);
  await success(readerA); await success(readerB);
  console.log('PASS consecutive shared admissions join concurrently after exclusive publication.');

  const abandoned = await fixture('abandoned-local-queue');
  const holder = abandoned.start('plugin-update', 'holder', 'alpha'); await abandoned.started('holder', holder);
  const cancelled = abandoned.start('plugin-update', 'cancelled', 'alpha'); await queued(cancelled, "Plugin 'alpha' update");
  const survivor = abandoned.start('plugin-update', 'survivor', 'alpha'); await queued(survivor, "Plugin 'alpha' update", 2);
  cancelled.child.kill(); await cancelled.done;
  await queued(survivor, "Plugin 'alpha' update");
  holder.child.kill(); await holder.done;
  await abandoned.started('survivor', survivor); await abandoned.release('survivor'); await success(survivor);
  const fullAfterCrash = abandoned.raw('update', "Write-Host 'shared handles released'"); await success(fullAfterCrash);
  console.log('PASS killed waiter and killed plugin owner release both scoped and shared handles without stale-ticket blockage.');

  const build = await fixture('separate-build-and-publication');
  const buildCommand = id => `if (-not $env:BOY_SCOUT_VERIFY_SESSION -or $env:BOY_SCOUT_PLUGIN_UPDATE_ID -ne '${id}') { throw 'Missing build identity' }; ` +
    `[IO.File]::WriteAllText(${quote(build.marker(id, 'built'))}, 'immutable fixture snapshot')`;
  const publishA = build.start('plugin-update', 'publish-a', 'alpha', buildCommand('alpha'));
  await build.started('publish-a', publishA);
  const publishB = build.start('plugin-update', 'publish-b', 'beta', buildCommand('beta'));
  await build.started('publish-b', publishB);
  assert.equal(await exists(build.marker('alpha', 'built')), true);
  assert.equal(await exists(build.marker('beta', 'built')), true);
  assert.equal(publishA.code, undefined, 'Publication blocked all later builds');
  await build.release('publish-a'); await build.release('publish-b'); await success(publishA); await success(publishB);
  const buildFailed = build.raw('plugin-update', `[IO.File]::WriteAllText(${quote(build.marker('forbidden', 'start'))}, 'bad')`, 'alpha', 'cmd.exe /c exit 23');
  await wait(() => buildFailed.code !== undefined, 'Failed build did not return', [buildFailed]);
  assert.equal(buildFailed.code, 23, buildFailed.output);
  assert.equal(await exists(build.marker('forbidden', 'start')), false, 'Publication ran after failed build');
  console.log('PASS build lock covers compilation only; immutable-artifact publication can overlap; build failure prevents publication.');

  const errors = await fixture('errors-and-lock-order');
  for (const [command, expected] of [['cmd.exe /c exit 23', 23], ["throw 'owned failure'", 1]]) {
    const failure = errors.raw('plugin-update', command, 'alpha');
    await wait(() => failure.code !== undefined, 'Failure did not finish', [failure]);
    assert.equal(failure.code, expected, failure.output);
    await success(errors.raw('update', "Write-Host 'exclusive recovered'"));
  }
  const nestedPlugin = errors.raw('verify', `& ${quote(path.join(errors.root, 'scripts/invoke-plugin-update.ps1'))} ` +
    `-SessionId ${quote(session)} -PluginId alpha -Command 'Write-Host forbidden'`);
  await wait(() => nestedPlugin.code !== undefined, 'Nested plugin call did not reject', [nestedPlugin]);
  assert.notEqual(nestedPlugin.code, 0); assert.match(nestedPlugin.output, /Start plugin maintenance outside/);
  const nestedFull = errors.raw('plugin-update', `& ${quote(path.join(errors.root, 'scripts/invoke-update.ps1'))} ` +
    `-SessionId ${quote(session)} -Command 'Write-Host forbidden'`, 'alpha');
  await wait(() => nestedFull.code !== undefined, 'Nested full update did not reject', [nestedFull]);
  assert.notEqual(nestedFull.code, 0); assert.match(nestedFull.output, /Lock order must be update/);
  const invalid = errors.raw('plugin-update', `[IO.File]::WriteAllText(${quote(errors.marker('invalid', 'start'))}, 'forbidden')`, '../escape');
  await wait(() => invalid.code !== undefined, 'Invalid ID did not reject', [invalid]); assert.notEqual(invalid.code, 0);
  assert.equal(await exists(errors.marker('invalid', 'start')), false, 'Invalid plugin ID executed the command');
  console.log('PASS exit codes, exception cleanup, invalid plugin IDs and reverse/nested lock order rejection.');
  await writeFile(path.join(scratch, 'result.json'), JSON.stringify({ passed: true, scope: 'Copied infrastructure wrappers and fixture-only file actions; no installed DLL or runtime reload performed' }, null, 2));
  console.log('PASS plugin-scoped publication coordination. ' + scratch);
} finally {
  for (const result of children) if (result.code === undefined) result.child.kill();
  await Promise.allSettled(children.map(result => result.done));
}
