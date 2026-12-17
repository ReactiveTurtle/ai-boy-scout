import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { mkdir, mkdtemp, copyFile, writeFile, access } from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const repository = fileURLToPath(new URL('../../', import.meta.url));
const assembly = path.join(repository, 'tests/ScopedPluginTransactionSmoke/bin/Debug/net10.0/ScopedPluginTransactionSmoke.dll');
const root = await mkdtemp(path.join(repository, 'artifacts', 'scoped-queue-interop-'));
const children = [], exists = file => access(file).then(() => true, () => false);
const delay = ms => new Promise(resolve => setTimeout(resolve, ms));
const quote = text => `'${text.replaceAll("'", "''")}'`;
function child(exe, args, env = process.env) {
  const process = spawn(exe, args, { env, windowsHide: true }); const result = { process, output: '', code: undefined };
  process.stdout.on('data', chunk => { result.output += chunk; }); process.stderr.on('data', chunk => { result.output += chunk; });
  result.done = new Promise((resolve, reject) => { process.on('error', reject); process.on('exit', code => { result.code = code; resolve(code); }); });
  children.push(result); return result;
}
async function wait(predicate, description, related = []) {
  const deadline = Date.now() + 25000;
  while (Date.now() < deadline) { if (await predicate()) return; await delay(25); }
  throw new Error(description + '\n' + related.map(item => item.output).join('\n'));
}
async function fixture(name) {
  const directory = path.join(root, name); await mkdir(path.join(directory, 'scripts'), { recursive: true });
  await mkdir(path.join(directory, 'artifacts/plugin-update-locks'), { recursive: true });
  for (const file of ['workspace-lock.ps1', 'wish-lock-lifecycle.ps1', 'invoke-verify.ps1', 'invoke-update.ps1', 'invoke-plugin-update.ps1'])
    await copyFile(path.join(repository, 'scripts', file), path.join(directory, 'scripts', file));
  return {
    directory,
    csharp: (gate, id = '') => child('dotnet', [assembly, '--lock-child', directory, id ? 'plugin' : 'full', id || 'none', gate]),
    powershell(gate, id = '') {
      const shared = id ? 'ReadWrite' : 'None';
      const command = `$globalLatch = [IO.File]::Open(${quote(path.join(directory, 'independent-global'))}, 'OpenOrCreate', 'ReadWrite', '${shared}'); ` +
        (id ? `$localLatch = [IO.File]::Open(${quote(path.join(directory, 'independent-' + id))}, 'OpenOrCreate', 'ReadWrite', 'None'); ` : '') +
        `[IO.File]::WriteAllText(${quote(path.join(directory, gate + '.entered'))}, 'owned'); while (-not (Test-Path -LiteralPath ${quote(path.join(directory, gate + '.release'))})) { Start-Sleep -Milliseconds 25 }`;
      const invocation = `$ErrorActionPreference = 'Stop'; & ${quote(path.join(directory, 'scripts', id ? 'invoke-plugin-update.ps1' : 'invoke-update.ps1'))} ` +
        `-SessionId ${quote(process.env.BOY_SCOUT_VERIFY_SESSION)} -Command ${quote(command)} ` + (id ? `-PluginId ${quote(id)} ` : '') + '; exit $LASTEXITCODE';
      const env = { ...process.env }; for (const key of ['BOY_SCOUT_VERIFY_SESSION', 'BOY_SCOUT_UPDATE_SESSION', 'BOY_SCOUT_PLUGIN_UPDATE_SESSION', 'BOY_SCOUT_PLUGIN_UPDATE_ID']) delete env[key];
      return child('powershell.exe', ['-NoProfile', '-NonInteractive', '-OutputFormat', 'Text', '-ExecutionPolicy', 'Bypass', '-EncodedCommand', Buffer.from(invocation, 'utf16le').toString('base64')], env);
    },
    entered: (gate, result) => wait(() => exists(path.join(directory, gate + '.entered')), 'Did not enter ' + gate, [result]),
    release: gate => writeFile(path.join(directory, gate + '.release'), 'release'),
    exists: gate => exists(path.join(directory, gate + '.entered')),
  };
}
async function success(result) { await wait(() => result.code !== undefined, 'Child did not finish', [result]); assert.equal(await result.done, 0, result.output); }
try {
  const mixed = await fixture('mixed-plugin-fifo');
  const a = mixed.csharp('a', 'alpha'); await mixed.entered('a', a);
  const b = mixed.powershell('b', 'beta'); await mixed.entered('b', b);
  const second = mixed.powershell('a2', 'alpha'); await wait(() => second.output.includes('Queue position: 1 of '), 'Same ID not queued', [second]);
  assert.equal(await mixed.exists('a2'), false); await mixed.release('a'); await success(a); await mixed.entered('a2', second);
  assert.equal(b.code, undefined); await mixed.release('b'); await mixed.release('a2'); await success(b); await success(second);

  const fairness = await fixture('writer-fairness');
  const reader = fairness.csharp('reader', 'alpha'); await fairness.entered('reader', reader);
  const full = fairness.powershell('full'); await wait(() => full.output.includes('Queue position: 1 of '), 'Full update not queued', [full]);
  const late = fairness.csharp('late', 'beta'); await wait(() => late.output.includes('"Position":2'), 'New C# reader bypassed writer', [late]);
  await fairness.release('reader'); await success(reader); await fairness.entered('full', full); assert.equal(await fairness.exists('late'), false);
  await fairness.release('full'); await success(full); await fairness.entered('late', late); await fairness.release('late'); await success(late);

  const reverse = await fixture('csharp-writer-powershell-reader');
  const writer = reverse.csharp('writer'); await reverse.entered('writer', writer);
  const psReader = reverse.powershell('reader', 'alpha'); await wait(() => psReader.output.includes('Queue position: 1 of '), 'PS reader did not wait', [psReader]);
  await reverse.release('writer'); await success(writer); await reverse.entered('reader', psReader); await reverse.release('reader'); await success(psReader);

  const crash = await fixture('crash-cleanup');
  const holder = crash.powershell('holder', 'alpha'); await crash.entered('holder', holder);
  const abandoned = crash.csharp('abandoned', 'alpha'); await wait(() => abandoned.output.includes('"Position":1'), 'C# waiter missing', [abandoned]);
  const survivor = crash.powershell('survivor', 'alpha'); await wait(() => survivor.output.includes('Queue position: 2 of '), 'Survivor missing', [survivor]);
  abandoned.process.kill(); await abandoned.done; await crash.release('holder'); await success(holder);
  await crash.entered('survivor', survivor); await crash.release('survivor'); await success(survivor);
  const deadOwner = crash.csharp('dead-owner', 'beta'); await crash.entered('dead-owner', deadOwner);
  const after = crash.powershell('after'); await wait(() => after.output.includes('Queue position: 1 of '), 'Full waiter missing', [after]);
  deadOwner.process.kill(); await deadOwner.done; await crash.entered('after', after); await crash.release('after'); await success(after);

  await writeFile(path.join(root, 'result.json'), JSON.stringify({ passed: true, crossLanguageFifo: true, differentIdsParallel: true, fullUpdateFairness: true, bothDirections: true, killedWaiterAndOwner: true, independentLatches: true }, null, 2));
  console.log('PASS C#/PowerShell shared deployment admission, per-ID FIFO, full-update fairness and crash cleanup. ' + root);
} finally { for (const result of children) if (result.code === undefined) result.process.kill(); await Promise.allSettled(children.map(result => result.done)); }
