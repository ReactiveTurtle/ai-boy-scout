import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { mkdir, readFile, writeFile, copyFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';

if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.BOY_SCOUT_UPDATE_SESSION)
  throw new Error('Use invoke-update.ps1: lifecycle then build/test locks are required.');
const output = resolve(process.argv.at(-1));
assert(process.argv.includes('--capture') || process.argv.includes('--check'), 'Pass --capture or --check and a unique evidence directory.');
await mkdir(output, { recursive: true });
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
async function get(path) { const response = await fetch(base + path); assert(response.ok, `${path}: HTTP ${response.status}`); return response.json(); }
async function snapshot() {
  const plugins = await get('/api/plugins');
  for (const id of ['application-launch', 'service-management-launch'])
    assert(!plugins.plugins.some(item => item.id === id), `Opt-in launch package installed without separate consent: ${id}`);
  const projects = [];
  for (const project of await get('/api/projects')) {
    const discovery = await get(`/api/projects/${project.id}/application`);
    const panel = await get(`/api/projects/${project.id}/application-panel`);
    const settings = await get(`/api/plugins/projects/${project.id}`);
    const tasks = [];
    for (const task of discovery.tasks) {
      const status = await get(task.statusUrl);
      assert(!status.canStop, 'A managed application is active; do not restart it for this check.');
      tasks.push({ taskId: task.taskId, worktreePath: status.worktreePath, canStart: status.canStart, canStop: status.canStop,
        startDisabledReason: status.startDisabledReason, services: status.services.map(service => ({ name: service.name, state: service.state })) });
    }
    tasks.sort((a, b) => a.taskId.localeCompare(b.taskId));
    projects.push({ projectId: project.id, profile: discovery.profile, panel, settings, tasks });
  }
  projects.sort((a, b) => a.projectId.localeCompare(b.projectId));
  return { projects, packages: plugins.plugins.map(item => ({ id: item.id, version: item.version, ownerProjectId: item.ownerProjectId })).sort((a, b) => a.id.localeCompare(b.id)) };
}
if (process.argv.includes('--capture')) {
  await writeFile(join(output, 'before.json'), JSON.stringify(await snapshot(), null, 2));
  console.log('Captured read-only launch/instance/panel/plugin baseline: ' + output);
} else {
  const before = JSON.parse(await readFile(join(output, 'before.json'), 'utf8'));
  const after = await snapshot();
  await writeFile(join(output, 'after.json'), JSON.stringify(after, null, 2));
  assert.deepEqual(after, before, 'Installed launch/panel/plugin state changed across update; inspect before/after, do not restore user data.');
  if (!process.argv.includes('--expect-launch-uninstalled')) process.argv.push('--expect-launch-uninstalled');
  await import('../ProjectPluginsSmoke/installed.mjs');
  const commonOutput = resolve('artifacts/project-plugins/installed');
  const common = JSON.parse(await readFile(join(commonOutput, 'result.json'), 'utf8'));
  for (let index = 0; index < common.checks.length; index++)
    await copyFile(join(commonOutput, `project-${index + 1}.png`), join(output, `project-${index + 1}.png`));
  const identity = {};
  for (const [name, source] of [
    ['ModuleContracts.dll', 'src/Modules/Contracts/bin/Release/net10.0/ModuleContracts.dll'],
    ['TodoGraph.Plugins.Host.dll', 'src/Plugins/Host/bin/Release/net10.0/TodoGraph.Plugins.Host.dll'],
  ]) {
    const hash = bytes => createHash('sha256').update(bytes).digest('hex');
    const installed = hash(await readFile(resolve('artifacts/todo-graph', name)));
    assert.equal(installed, hash(await readFile(resolve(source))), `Installed identity mismatch: ${name}`);
    identity[name] = installed;
  }
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, identity, readOnly: true,
    savedStateUnchanged: true, launchPackagesNotInstalled: true, runtimeSwitched: false, common }, null, 2));
  console.log('PASS installed host/SDK identity and unchanged launch/panel/plugin state: ' + output);
}
