// Owned, standalone SDK/owner-CLI integration only. Never loads a plugin into a
// host, creates native sessions, or addresses a real queue. Use invoke-verify.ps1.
import assert from 'node:assert/strict';
import { execFile } from 'node:child_process';
import { promisify } from 'node:util';
import { mkdir, readFile, writeFile, copyFile } from 'node:fs/promises';
import { createHash, randomUUID } from 'node:crypto';
import { fileURLToPath } from 'node:url';
import { join, resolve } from 'node:path';
import { makeOwner } from '../../opencode/plugins/wishes/src/owner.mjs';
import { Wishes, operationMethods } from '../../opencode/plugins/wishes/src/rpc.mjs';
import { bindLocation } from '../../opencode/plugins/wishes/src/index.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const source = fileURLToPath(new URL('../../', import.meta.url));
const proof = resolve(source, 'artifacts', `wish29-operations-cli-${randomUUID()}`);
const root = join(proof, 'repo'), foreign = join(proof, 'foreign');
await mkdir(join(root, 'scripts'), { recursive: true });
await mkdir(foreign, { recursive: true });
const exec = promisify(execFile), env = { ...process.env };
delete env.BOY_SCOUT_VERIFY_SESSION;
delete env.BOY_SCOUT_LOCK_PARENT;
delete env.OPENCODE_SESSION_ID;
const events = [], hashes = {}, owners = [];
let step = 'preflight';
const save = async extra => writeFile(join(proof, 'result.json'), JSON.stringify({ proof, step, events, hashes, ...extra }, null, 2));
const digest = value => createHash('sha256').update(value).digest('hex');
async function run(file, args, cwd = root, expectedExit = 0) {
  let result;
  try { result = await exec(file, args, { cwd, env, timeout: 60000, maxBuffer: 4 * 1024 * 1024, windowsHide: true, encoding: 'utf8' }); }
  catch (error) {
    events.push({ step, file, args, cwd, exit: error.code, stdout: error.stdout, stderr: error.stderr });
    if (error.code === expectedExit) return error.stdout.trim();
    throw error;
  }
  events.push({ step, file, args, cwd, exit: 0, stdout: result.stdout, stderr: result.stderr });
  assert.equal(expectedExit, 0, 'Own interrupted worker must exit exactly 17');
  return result.stdout.trim();
}
const cli = async (...args) => JSON.parse(await run('pwsh', ['-NoProfile', '-File', join(root, 'scripts/wishes.ps1'), ...args, '-Json']));
async function script(name, text, expectedExit = 0) {
  const path = join(proof, name);
  await writeFile(path, text);
  return run('pwsh', ['-NoProfile', '-File', path], root, expectedExit);
}
const ps = value => `'${value.replaceAll("'", "''")}'`;
async function denied(label, work, pattern) {
  let error;
  try { await work(); } catch (caught) { error = caught; }
  assert(error, `${label}: expected denial`);
  assert.match(error.message, pattern, `${label}: wrong denial reason`);
  events.push({ step, assertion: label, denial: error.message });
}
try {
  console.log(`OWN_FIXTURE=${proof}`);
  assert.equal(await run('git', ['rev-parse', 'HEAD'], source), '427cddbdfe01518dd5b7bb946d7fbb505fe803e5');
  const sdk = JSON.parse(await readFile(join(source, 'opencode/plugins/wishes/node_modules/@opencode/plugin/package.json'), 'utf8'));
  assert.equal(sdk.version, '2.2.7');
  assert.equal(Wishes.id, 'boy-scout-wishes');
  assert.equal(Wishes.methods.resolveInterrupted, operationMethods.resolveInterrupted);
  assert.equal(Wishes.methods.resolveInterrupted.input.additionalProperties, false);
  assert.equal(Wishes.methods.resolveInterrupted.input.properties.confirmed.const, true);
  assert.equal(Wishes.methods.resolveInterrupted.input.properties.acceptUnknownScope.const, true);
  // Real SDK Rpc.define import executes; no identity adapter or claimed host validation.
  for (const name of ['wishes.ps1', 'workspace-lock.ps1', 'wish-lock-lifecycle.ps1', 'wish-pool-status.ps1', 'wish-pool-task.ps1']) {
    const bytes = await readFile(join(source, 'scripts', name));
    const canonical = await readFile(join('D:/Projects/boy-scout/scripts', name));
    assert.equal(bytes.toString('utf8').replaceAll('\r\n', '\n'), canonical.toString('utf8').replaceAll('\r\n', '\n'), `Current canonical owner text differs: ${name}`);
    hashes[name] = { source: digest(bytes), canonical: digest(canonical) };
    await copyFile(join('D:/Projects/boy-scout/scripts', name), join(root, 'scripts', name));
  }
  for (const directory of [root, foreign]) {
    await run('git', ['init', '-q', '-b', 'main'], directory);
    await run('git', ['config', 'core.hooksPath', join(proof, 'empty-hooks')], directory);
    await run('git', ['config', 'commit.gpgsign', 'false'], directory);
  }
  await mkdir(join(proof, 'empty-hooks'));
  await run('git', ['config', 'user.name', 'owned-fixture']);
  await run('git', ['config', 'user.email', 'owned-fixture@example.invalid']);
  await writeFile(join(root, '.gitignore'), '/.agent-work/\n/artifacts/\n');
  await run('git', ['add', '.']);
  await run('git', ['commit', '-qm', 'owned copied owner baseline']);
  const invoke = `& ${ps(join(root, 'scripts/wishes.ps1'))}`;
  step = 'authoritative fixture CLI identity/dependencies';
  await script('setup.ps1', `$ErrorActionPreference='Stop'\n${invoke} add -Title 'Owned operation target' | Out-Null\n${invoke} claim -Id 1 -Session ses_ownedCliOperation -Agent pool-1 | Out-Null\n${invoke} add -Title 'Owned integrated dependency' | Out-Null\n${invoke} claim -Id 2 -Session ses_ownedCliIntegrated -Agent pool-2 | Out-Null\n${invoke} finish -Id 2 -Session ses_ownedCliIntegrated | Out-Null\n${invoke} add -Title 'Owned pending dependency' | Out-Null\n${invoke} add -Title 'Owned dependency observer' | Out-Null\n${invoke} claim -Id 4 -Session ses_ownedCliObserver -Agent pool-2 | Out-Null\n${invoke} block -Id 4 -Session ses_ownedCliObserver -DependsOn 2,3 -Reason 'Owned combined dependency fixture' | Out-Null\n`);
  step = 'own interrupted receipt/lease/process identity';
  await script('interrupted.ps1', `$ErrorActionPreference='Stop'\n. ${ps(join(root, 'scripts/workspace-lock.ps1'))}\n. ${ps(join(root, 'scripts/wish-lock-lifecycle.ps1'))}\n$op=New-WorkspaceOperation ${ps(root)} ${ps(join(root, 'artifacts/build-test.lock'))} 'ses_ownedCliOperation' 'inert fixture original command; NEVER EXECUTED'\nUpdate-WorkspaceOperation $op Queued @{position=1;queuedCount=1} $null\nUpdate-WorkspaceOperation $op Acquired $null $null\nUpdate-WorkspaceOperation $op Executing $null $null\n$op.data.requestId | Set-Content ${ps(join(proof, 'original-id.txt'))}\n[Environment]::Exit(17)\n`, 17);
  const requestId = (await readFile(join(proof, 'original-id.txt'), 'utf8')).trim();
  assert.match(requestId, /^[a-f0-9]{32}$/);
  const original = (await cli('list', '-Id', '1'))[0];
  assert.equal(original.Session, 'ses_ownedCliOperation');
  assert.equal(original.Branch, 'wishes/wish-000001');
  const receiptPath = `${original.LockOperations[0].lockPath}.operations/${requestId}.json`;
  const receiptBefore = await readFile(receiptPath);
  await writeFile(join(proof, 'original-receipt-before.json'), receiptBefore);
  const owner = makeOwner(root); owners.push(owner);
  const input = { directory: root, taskId: 1, requestId };
  step = 'real owner adapter inspect and combined dependency projection';
  const view = await owner.status({ directory: root });
  assert.equal(view.capabilities.dependencyObservation, 'wish-dependencies-v1');
  assert.equal(view.capabilities.executorAdmission, 'interchangeable-slots-v1');
  assert.equal(view.capabilities.operationResolution, 'workspace-interruption-resolution-v1');
  const dependency = view.tasks.find(row => row.id === 4);
  assert.deepEqual(dependency.block.observation.pendingIds, [3]);
  assert.deepEqual(dependency.block.observation.integratedIds, [2]);
  assert.deepEqual(dependency.block.dependsOn, [2, 3]);
  assert(view.tasks.find(row => row.id === 1).operationsRequiringInspection.some(op => op.requestId === requestId));
  const fresh = await owner.inspectOperation(input);
  assert.equal(fresh.reasonCode, 'LegacyScopeIncomplete');
  assert.equal(fresh.executionState, 'Unknown');
  assert.equal(fresh.canResolve, true);
  await writeFile(join(proof, 'inspect-before.json'), JSON.stringify(fresh, null, 2));
  const decision = { ...input, expectedRevision: fresh.revision, reason: 'Explicit owned integration fixture decision; unknown scope accepted', confirmed: true, acceptUnknownScope: true };
  step = 'specific negative pre-dispatch guards';
  await denied('foreign project', () => owner.inspectOperation({ ...input, directory: foreign }), /проекту-владельцу/);
  await denied('foreign task', () => owner.inspectOperation({ ...input, taskId: 4 }), /identity/);
  await denied('foreign request', () => owner.inspectOperation({ ...input, requestId: 'f'.repeat(32) }), /identity/);
  await denied('caller session forbidden', () => owner.resolveInterrupted({ ...decision, session: 'ses_foreign' }), /исходный ID/);
  await denied('reason required', () => owner.resolveInterrupted({ ...decision, reason: ' ' }), /причина до 2000/);
  await denied('confirmation required', () => owner.resolveInterrupted({ ...decision, confirmed: false }), /явное подтверждение/);
  await denied('unknown scope acknowledgment', () => owner.resolveInterrupted({ ...decision, acceptUnknownScope: false }), /явное подтверждение/);
  await denied('stale revision', () => owner.resolveInterrupted({ ...decision, expectedRevision: '0'.repeat(64) }), /Наблюдение изменилось/);
  const location = bindLocation({ location: { directory: root } }, target => owner.inspectOperation(target));
  const refusal = await location({ ...input, directory: foreign }, { error: (type, message, data) => ({ type, message, data }) });
  assert.equal(refusal.type, 'unavailable');
  assert.match(refusal.data.reason, /Адрес RPC не совпадает/);
  // Controlled missing-capability fault ONLY in the copied fixture declaration;
  // actual CLI still executes. Restore exact bytes before any resolution write.
  const statusPath = join(root, 'scripts/wish-pool-status.ps1');
  const statusBytes = await readFile(statusPath), statusText = statusBytes.toString('utf8');
  const marker = "operationResolution='workspace-interruption-resolution-v1'";
  assert.equal(statusText.split(marker).length, 2, 'Capability fixture marker must occur exactly once');
  try {
    await writeFile(statusPath, statusText.replace(marker, "operationResolution='fixture-unsupported'"));
    await denied('absent supported capability', () => owner.resolveInterrupted(decision), /Canonical wishes.ps1 не поддерживает/);
  } finally { await writeFile(statusPath, statusBytes); }
  assert.equal(((await cli('list', '-Id', '1'))[0].OperationResolutions ?? []).length, 0);
  step = 'real owner CLI resolve';
  const resolved = await owner.resolveInterrupted(decision);
  await writeFile(join(proof, 'resolve-result.json'), JSON.stringify(resolved, null, 2));
  assert.equal(resolved.state, 'confirmed', 'If unconfirmed, inspect original fixture ID; never replay write');
  assert.equal(resolved.resolution.outcome, 'Unknown');
  assert.equal(resolved.resolution.historicalScopeProven, false);
  const after = await owner.inspectOperation(input);
  assert.equal(after.executionState, 'Unknown');
  assert.equal(after.outcome, 'Unknown');
  assert.equal(after.transitionEligible, false);
  assert.equal(after.transitionAllowed, true);
  assert.equal(after.transitionBasis, 'OwnerResolution');
  assert.equal(after.canResolve, false);
  assert.match(after.lastResolution.warning, /исход неизвестен/);
  await writeFile(join(proof, 'inspect-after.json'), JSON.stringify(after, null, 2));
  step = 'duplicate denied/no replay; original bytes and task history unchanged';
  await denied('owner refuses second decision', () => owner.resolveInterrupted(decision), /Наблюдение изменилось|нерешённый LegacyScopeIncomplete/);
  const finalTask = (await cli('list', '-Id', '1'))[0];
  assert.equal(finalTask.OperationResolutions.length, 1);
  assert.equal(finalTask.OperationResolutions[0].ownerSession, original.Session);
  for (const key of ['Status', 'Session', 'Branch', 'Worktree', 'History', 'LockOperations']) assert.deepEqual(finalTask[key], original[key], `Resolve changed ${key}`);
  assert.deepEqual(await readFile(receiptPath), receiptBefore, 'Original interrupted receipt bytes changed');
  const finalView = await cli('status', '-Limit', '20');
  assert.deepEqual(finalView.tasks.find(row => row.id === 4).block.observation.integratedIds, [2]);
  assert.deepEqual(finalView.tasks.find(row => row.id === 4).block.observation.pendingIds, [3]);
  assert.equal(finalView.tasks.find(row => row.id === 1).operationsRequiringInspection[0].lastResolution.outcome, 'Unknown');
  await save({ passed: true, originalRequestId: requestId, sdkVersion: sdk.version, actualCommandAdapter: true, originalBytesUnchanged: true, resolutionEvents: 1, hostRpcValidation: false, nativeTui: false });
  console.log(`PASS SDK import + actual owner CLI integration: ${proof}`);
} catch (error) {
  await save({ passed: false, error: { name: error.name, message: error.message, stack: error.stack, actual: error.actual, expected: error.expected } });
  console.error(`FAIL step=${step}; evidence=${proof}; ${error.stack}`);
  process.exitCode = 1;
} finally {
  for (const owner of owners) { await owner.drainOperations(); owner.close(); }
  // Deliberately retain only OWN inert fixture repositories/worktrees/receipts for
  // review. No broad process kill, lock removal, cleanup of user trees, or retry.
}
