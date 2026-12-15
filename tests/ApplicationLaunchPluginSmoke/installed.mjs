import assert from 'node:assert/strict';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { createHash } from 'node:crypto';
import { resolve, join } from 'node:path';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [candidate, projectId, foreignProjectId] = process.argv.slice(2);
assert(candidate && projectId && foreignProjectId && projectId !== foreignProjectId, 'Pass the approved package snapshot, owner project and another project.');
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
const output = resolve('artifacts/application-launch-plugin/installed-' + Date.now()); await mkdir(output, { recursive: true });
async function get(path, status = 200) {
  const response = await fetch(base + path, { signal: AbortSignal.timeout(15000) });
  assert.equal(response.status, status, path); assert(response.headers.get('content-type')?.includes('application/json'), path + ': expected JSON');
  return response.json();
}
const catalog = await get('/api/plugins');
const engine = catalog.plugins.find(plugin => plugin.id === 'application-launch');
assert(engine && engine.version === '1.1.0' && engine.ownerProjectId === projectId, 'Engine must be explicitly installed with the approved version and project ownership.');
const settings = await get('/api/plugins/projects/' + projectId);
assert(settings.plugins.some(plugin => plugin.id === engine.id && plugin.enabled), 'Engine must be effectively available in its owning project.');
const capability = await get(`/api/plugins/application-launch/projects/${projectId}/capability`);
assert.deepEqual(capability, { supported: true, packageScriptsSupported: true });
const foreign = await get(`/api/plugins/application-launch/projects/${foreignProjectId}/capability`, 403);
assert.equal(foreign.code, 'PluginNotAvailableForProject', 'Project-scoped engine cannot be used by another project.');
assert(!(await get('/api/plugins/projects/' + foreignProjectId)).plugins.some(plugin => plugin.id === engine.id), 'Foreign project catalogue must not advertise this project-owned engine.');
const installed = resolve('artifacts/todo-graph/plugins/application-launch'), hashes = {};
const hash = data => createHash('sha256').update(data).digest('hex');
for (const file of ['plugin.json', 'ApplicationLaunch.Plugin.dll', 'Common.Processes.dll']) {
  const expected = hash(await readFile(join(candidate, file))), actual = hash(await readFile(join(installed, file)));
  assert.equal(actual, expected, 'Installed package differs from approved snapshot: ' + file); hashes[file] = actual;
}
for (const [file, source] of [['ModuleContracts.dll', 'src/Modules/Contracts/bin/Release/net10.0/ModuleContracts.dll'],
  ['TodoGraph.Plugins.Host.dll', 'src/Plugins/Host/bin/Release/net10.0/TodoGraph.Plugins.Host.dll']]) {
  const actual = hash(await readFile(resolve('artifacts/todo-graph', file)));
  assert.equal(actual, hash(await readFile(resolve(source))), 'Host SDK/resolver not published: ' + file); hashes[file] = actual;
}
const metadata = JSON.parse(await readFile(join(installed, '.todograph-installation.json'), 'utf8'));
assert.equal(metadata.projectId, projectId);
assert.deepEqual(await get('/api/plugins/projects/' + projectId), settings, 'Read-only verification must not change preferences.');
await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, readOnly: true, noScriptStarted: true, projectId, foreignProjectId, candidate: resolve(candidate),
  engine, capability, foreign, metadata, hashes, realVerifyExecuted: false }, null, 2));
console.log('PASS installed package-script SDK: exact approved engine/host identity, owner capability, foreign-project denial; GET-only, no script/Verify/fixture plugin execution. ' + output);
