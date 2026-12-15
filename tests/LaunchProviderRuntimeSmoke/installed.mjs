import assert from 'node:assert/strict';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';

if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.BOY_SCOUT_UPDATE_SESSION)
  throw new Error('Use invoke-update.ps1: lifecycle then build/test locks.');
const [mode, directory, ...options] = process.argv.slice(2);
assert(['--capture', '--check'].includes(mode) && directory);
assert(options.every(option => option === '--preserve-installed-launch-packages'));
const preserveLaunchPackages = options.includes('--preserve-installed-launch-packages');
const output = resolve(directory); await mkdir(output, { recursive: true });
if (mode === '--capture') {
  try { await readFile(join(output, 'before.json')); throw new Error('Do not overwrite the original installed baseline.'); }
  catch (error) { if (error.code !== 'ENOENT') throw error; }
}
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
async function get(path) { const response = await fetch(base + path); assert(response.ok, `${path}: HTTP ${response.status}`); return response.json(); }
async function snapshot() {
  const catalog = await get('/api/plugins');
  if (!preserveLaunchPackages) for (const id of ['application-launch', 'service-management-launch'])
    assert(!catalog.plugins.some(plugin => plugin.id === id), `Launch package installed outside this proof's absent-package baseline: ${id}. Stop; preserve existing packages and ask before adopting a separate baseline.`);
  const projects = [];
  for (const project of await get('/api/projects')) {
    const discovery = await get(`/api/projects/${project.id}/application`);
    const panel = await get(`/api/projects/${project.id}/application-panel`);
    const settings = await get(`/api/plugins/projects/${project.id}`);
    const tasks = [];
    for (const task of discovery.tasks) {
      const state = await get(task.statusUrl); assert(!state.canStop, 'Managed application active: do not restart it for this check.');
      tasks.push({ taskId: task.taskId, worktreePath: state.worktreePath, canStart: state.canStart, canStop: state.canStop,
        reason: state.startDisabledReason, selected: state.selectedComponents, preset: state.launchPreset,
        services: state.services.map(service => ({ name: service.name, state: service.state })) });
    }
    tasks.sort((a, b) => a.taskId.localeCompare(b.taskId));
    const preferences = settings.plugins.map(plugin => ({ id: plugin.id, configuredEnabled: plugin.configuredEnabled })).sort((a, b) => a.id.localeCompare(b.id));
    projects.push({ projectId: project.id, profile: discovery.profile, panel, preferences, tasks, instructions: discovery.instructions });
  }
  projects.sort((a, b) => a.projectId.localeCompare(b.projectId));
  return { projects, packages: catalog.plugins.map(plugin => ({ id: plugin.id, version: plugin.version, ownerProjectId: plugin.ownerProjectId })).sort((a, b) => a.id.localeCompare(b.id)) };
}
// Compare wire JSON, not JS-only undefined optional members omitted by serialization.
const current = JSON.parse(JSON.stringify(await snapshot()));
await writeFile(join(output, mode === '--capture' ? 'before.json' : 'after.json'), JSON.stringify(current, null, 2));
if (mode === '--capture') console.log('Captured installed launch/user preferences/ownership baseline (no writes): ' + output);
else {
  const before = JSON.parse(await readFile(join(output, 'before.json'), 'utf8'));
  // Stored consumer data must remain exact. Package version metadata and delivered agent instructions
  // are release data, not saved preferences; version changes are reported explicitly rather than hidden.
  const saved = value => value.projects.map(({ instructions, ...project }) => project);
  assert.deepEqual(saved(current), saved(before), 'Saved launch data/task statuses/preferences changed; do not restore or overwrite user data.');
  assert.deepEqual(current.packages.map(({ version, ...owner }) => owner), before.packages.map(({ version, ...owner }) => owner), 'Package IDs/ownership changed.');
  if (preserveLaunchPackages) {
    const launches = value => value.packages.filter(plugin => ['application-launch', 'service-management-launch'].includes(plugin.id));
    assert.deepEqual(launches(current), launches(before), 'An existing launch package version/ownership changed; preserving the installed state does not authorize a launch-package update.');
  }
  const catalogVersionChanges = current.packages.filter((plugin, index) => plugin.version !== before.packages[index].version)
    .map((plugin, index) => ({ id: plugin.id, from: before.packages.find(old => old.id === plugin.id).version, to: plugin.version }));
  for (const project of current.projects) assert(project.instructions.includes('Pending starts also reserve') &&
    project.instructions.includes('text reply is not permission') && project.instructions.includes('do not clear the journal'), 'Installed discovery lacks provider instructions.');
  await writeFile(join(output, 'runtime-installed-result.json'), JSON.stringify({ passed: true, readOnly: true, savedLaunchDataUnchanged: true,
    ownershipUnchanged: true, launchPackagesNotInstalled: !current.packages.some(plugin => ['application-launch', 'service-management-launch'].includes(plugin.id)),
    existingLaunchPackagesPreserved: preserveLaunchPackages, actualDiscoveryInstructions: true, catalogVersionChanges,
    realBoundLaunchChecked: false }, null, 2));
  console.log('PASS installed launch data/ownership/discovery instructions; release version differences explicitly recorded: ' + output);
}
