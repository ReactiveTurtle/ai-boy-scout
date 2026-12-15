import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { copyFile, mkdir, readFile, writeFile } from 'node:fs/promises';
import { join, resolve } from 'node:path';

if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.BOY_SCOUT_UPDATE_SESSION)
  throw new Error('Use invoke-update.ps1: the read-only installed scenario requires lifecycle then build/test locks.');
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
const output = resolve('artifacts/launch-provider-binding/installed'); await mkdir(output, { recursive: true });
async function get(path) { const response = await fetch(base + path); assert(response.ok, `${path}: ${response.status}`); return response.json(); }
async function snapshot() {
  const result = [];
  for (const project of await get('/api/projects')) {
    const discovery = await get(`/api/projects/${project.id}/application`);
    const tasks = [];
    for (const task of discovery.tasks) {
      const status = await get(task.statusUrl);
      assert(!status.canStop, 'A managed task application is active; do not restart it for this check.');
      tasks.push({ taskId: task.taskId, worktreePath: status.worktreePath, canStart: status.canStart, canStop: status.canStop,
        startDisabledReason: status.startDisabledReason, services: status.services.map(service => ({ name: service.name, state: service.state })) });
    }
    tasks.sort((a, b) => a.taskId.localeCompare(b.taskId));
    result.push({ projectId: project.id, profileVersion: discovery.profile.version, tasks });
  }
  return result.sort((a, b) => a.projectId.localeCompare(b.projectId));
}
if (process.argv.includes('--capture')) {
  await writeFile(join(output, 'before.json'), JSON.stringify(await snapshot(), null, 2));
  console.log('Captured read-only application baseline (no active managed task instances): ' + output);
} else {
  const before = JSON.parse(await readFile(join(output, 'before.json'), 'utf8'));
  assert.deepEqual(await snapshot(), before, 'Installed launch profile/task status changed across the update.');
  const identity = {};
  for (const [name, source] of [
    ['TodoGraph.Module.dll', 'src/TodoGraph.Api/bin/Release/net10.0/TodoGraph.Module.dll'],
    ['TodoGraph.Infrastructure.dll', 'src/TodoGraph.Infrastructure/bin/Release/net10.0/TodoGraph.Infrastructure.dll'],
  ]) {
    const hash = bytes => createHash('sha256').update(bytes).digest('hex');
    const actual = hash(await readFile(resolve('artifacts/todo-graph', name)));
    assert.equal(actual, hash(await readFile(resolve(source))), `Installed ${name} identity mismatch`); identity[name] = actual;
  }
  // Reuse the maintained visible/maximized Chrome, API-write blocking and project settings checks.
  if (!process.argv.includes('--expect-launch-uninstalled')) process.argv.push('--expect-launch-uninstalled');
  await import('../ProjectPluginsSmoke/installed.mjs');
  const commonOutput = resolve('artifacts/project-plugins/installed');
  const common = JSON.parse(await readFile(join(commonOutput, 'result.json'), 'utf8'));
  for (let i = 0; i < common.checks.length; i++) await copyFile(join(commonOutput, `project-${i + 1}.png`), join(output, `project-${i + 1}.png`));
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, identity, applicationStatusesUnchanged: true,
    before, readOnly: true, projectPackageNotInstalled: true, common }, null, 2));
  console.log('PASS installed binding backend identity and unchanged real application discovery/status: ' + output);
}
