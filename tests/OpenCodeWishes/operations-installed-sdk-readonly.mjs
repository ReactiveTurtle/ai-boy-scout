// Explicit, minimal POST-INSTALL entry. Importing this module performs NO I/O.
import assert from 'node:assert/strict';
import { mkdir, readFile, open } from 'node:fs/promises';
import { resolve, join, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';
import { canonicalRoot, packagedFiles, fingerprint, readonlyTarget,
  validateReadonlyRelease, normalize, narrowAllowedOperations, narrowInvalidTaskProbe } from './operations-installed-rpc.mjs';
import { loadInstalledSdk, createInstalledTransport, validateManagedDiscoveryPolicy,
  managedSecurityContext } from './installed-sdk-transport.mjs';

export const boundaryArgument = '--acknowledge-discovery-before-origin-check-and-redirects';
const source = fileURLToPath(new URL('../../', import.meta.url));

async function writeNewJson(path, value) {
  const file = await open(path, 'wx');
  try { await file.writeFile(JSON.stringify(value, null, 2), 'utf8'); await file.sync(); }
  finally { await file.close(); }
}

// Test injections are offline only; the direct CLI always uses the existing SDK.
export async function runInstalledReadonly({ outputDirectory, expectedURL, releaseFile, boundaryAcknowledged, target = '036' },
  { loadSdk = loadInstalledSdk, fetch: fetchImpl = globalThis.fetch } = {}) {
  const profile = readonlyTarget(target);
  if (target === '038') assert.equal(normalize(resolve(releaseFile)), normalize(join(profile.packagePath, 'release.json')),
    'Target038 requires its original installed release.json; no copied/foreign baseline');
  const policy = { mode: 'official-managed-discovery', expectedURL,
    acknowledgeDiscoveryBeforeOriginCheck: boundaryAcknowledged, securityContext: managedSecurityContext };
  validateManagedDiscoveryPolicy(policy); // No discovery or evidence files on missing/wrong policy.
  const out = resolve(outputDirectory);
  assert.equal(normalize(dirname(out)), normalize(join(source, 'artifacts')), 'NEW output must be direct child of own artifacts');
  await mkdir(out); // CREATE_ONLY. If EEXIST, never write into or resume this directory.
  let journal, lastDefinitiveReply;
  const sequence = [];
  try {
    await writeNewJson(join(out, 'start-intent.json'), { operation: 'ONE readonly invalid-task probe',
      outputDirectory: out, policy, target, targetProfile: profile, allowedOperations: narrowAllowedOperations,
      input: { directory: canonicalRoot, taskId: 0, requestId: '0'.repeat(32) },
      originBeforeDiscovery: 'Unsupported', sdkHealthBeforeOriginCheckMayRedirect: true,
      currentServicePidVersionWillBePinned: true, retryAllowed: false, resolvesAllowed: false });
    const release = JSON.parse(await readFile(resolve(releaseFile), 'utf8')); validateReadonlyRelease(release, target);
    const installedRelease = JSON.parse(await readFile(join(profile.packagePath, 'release.json'), 'utf8'));
    assert.deepEqual(installedRelease, release);
    const pkg = JSON.parse(await readFile(join(profile.packagePath, 'package.json'), 'utf8'));
    assert.equal(pkg.name, profile.id); assert.equal(pkg.version, profile.version); assert.equal(pkg.type, 'module');
    assert.deepEqual(pkg.exports, { '.': './src/index.mjs', './rpc': './src/rpc.mjs', './tui': './src/tui.tsx', './gui-experimental': './dist/gui-experimental.cjs' });
    const deployment = JSON.parse(await readFile(join(profile.packagePath, 'deployment.json'), 'utf8'));
    assert.deepEqual(deployment, { repositoryRoot: canonicalRoot });
    const payload = {};
    for (const file of packagedFiles) payload[file] = await readFile(join(profile.packagePath, file));
    const plugin = JSON.parse(payload['plugin.json'].toString('utf8'));
    assert.equal(plugin.id, profile.id); assert.equal(plugin.version, profile.version);
    assert.equal(fingerprint(payload, deployment), profile.fingerprint);
    await writeNewJson(join(out, 'package-proof.json'), { release, fingerprint: profile.fingerprint, sourcePath: profile.packagePath, target });
    journal = await open(join(out, 'journal.jsonl'), 'wx');
    const record = async event => {
      // Transport already redacts endpoint auth and sensitive errors. Keep the
      // received reply in memory BEFORE attempting any durable journal write.
      if (event.operation === 'definitive-reply') lastDefinitiveReply = structuredClone(event);
      sequence.push({ operation: event.operation, path: event.path, httpMethod: event.httpMethod, status: event.status });
      await journal.writeFile(`${JSON.stringify(event)}\n`, 'utf8'); await journal.sync();
    };
    const transport = createInstalledTransport({ ...await loadSdk(), fetch: fetchImpl, record });
    const result = await narrowInvalidTaskProbe({ transport, policy, target });
    await record({ operation: 'narrow-completed', allowedTrace: result.trace });
    await journal.close(); journal = undefined;
    const evidence = { passed: true, target, targetProfile: profile, allowedTrace: result.trace, sequence,
      pinnedIdentity: lastDefinitiveReply.identity, securityContext: managedSecurityContext,
      definitiveReply: lastDefinitiveReply, originBeforeDiscovery: 'Unsupported',
      sdkHealthBeforeOriginCheckMayRedirect: true, resolves: 0, nativeSessions: 0, retryAllowed: false };
    await writeNewJson(join(out, 'result.json'), evidence);
    return evidence;
  } catch (error) {
    const evidence = { passed: false, target, targetProfile: profile, code: 'ReadonlyProbeFailed', sequence,
      lastDefinitiveReply, replyReceived: !!error.reply || !!lastDefinitiveReply,
      probeReplyReceived: lastDefinitiveReply?.path?.endsWith('/inspectOperation') === true, retryAllowed: false,
      secondaryEvidenceFailed: error.secondaryEvidenceFailed === true };
    // No arbitrary error message/stack, auth or registration objects are emitted.
    console.log(JSON.stringify({ proof: 'Readonly probe FAIL/STOP', replyReceived: evidence.replyReceived,
      lastDefinitivePath: lastDefinitiveReply?.path, evidencePersisted: false, retryAllowed: false }));
    try { await writeNewJson(join(out, 'failure.json'), evidence); }
    catch { evidence.failureEvidencePersisted = false; }
    error.readonlyEvidence = evidence; throw error;
  } finally { if (journal) try { await journal.close(); } catch { /* Primary failure is retained. */ } }
}

async function main() {
  try {
    assert(process.env.BOY_SCOUT_VERIFY_SESSION, 'Use invoke-verify.ps1');
    const args = process.argv.slice(2);
    assert(args.length === 4 || args.length === 5, 'Arguments: NEW output, expected URL28894, selected release JSON, explicit boundary acknowledgement, optional --target=036|038');
    assert.equal(args[3], boundaryArgument, 'Explicit discovery/redirect boundary acknowledgement required');
    const target = args.length === 4 ? '036' : /^--target=(036|038)$/.exec(args[4])?.[1];
    assert(target, 'Unknown/missing explicit target selector'); readonlyTarget(target);
    const result = await runInstalledReadonly({ outputDirectory: args[0], expectedURL: args[1],
      releaseFile: args[2], boundaryAcknowledged: true, target });
    console.log(JSON.stringify({ passed: result.passed, allowedTrace: result.allowedTrace,
      pinnedIdentity: result.pinnedIdentity, outputDirectory: resolve(args[0]) }));
  } catch {
    process.exitCode = 1;
    console.error('Readonly SDK probe failed; STOP. Inspect original output evidence; no retry or runtime recovery.');
  }
}
if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) await main();
