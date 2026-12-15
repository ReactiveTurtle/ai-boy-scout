import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { randomUUID } from 'node:crypto';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const base = new URL(process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207');
assert(base.protocol === 'http:' && ['127.0.0.1', 'localhost', '[::1]'].includes(base.hostname) && base.pathname === '/' && !base.username && !base.password);
const output = resolve(process.env.PROJECT_CONTENT_PREFLIGHT_OUTPUT ?? `artifacts/project-content/preflight-${randomUUID()}`);
await mkdir(output, { recursive: false });
const projects = [], errors = [];
async function get(path) {
  assert(path.startsWith('/api/'));
  const response = await fetch(new URL(path, base), { signal: AbortSignal.timeout(20000), redirect: 'error', cache: 'no-store' });
  if (!response.ok) {
    const body = await response.json().catch(() => null);
    throw new Error(`${path}: HTTP ${response.status}: ${String(body?.error ?? body?.detail ?? body?.title ?? 'Read failed').slice(0, 2000)}`);
  }
  assert(response.headers.get('content-type')?.includes('application/json'), `${path}: expected JSON`);
  return response.json();
}
function summarize(state) {
  assert(Array.isArray(state.services));
  const services = state.services.map(service => ({ name: service.name, state: service.state, canStop: !!service.canStop,
    processIds: service.processIds, instanceId: service.instanceId ?? null,
    actions: (service.actions ?? []).map(action => ({ id: action.id, running: !!action.operation && (action.operation.canCancel || ['Reserved', 'Running', 'Starting', 'Pending', 'Cancelling'].includes(action.operation.state)) })) }));
  assert(services.every(service => Array.isArray(service.processIds)), 'Missing process evidence is not an empty runtime');
  return { observedAt: state.observedAt, canStop: !!state.canStop, instanceId: state.instanceId ?? null, services,
    active: !!state.canStop || services.some(service => service.canStop || service.processIds.length || ['Running', 'Starting', 'Stopping', 'WaitingForLaunch'].includes(service.state) || service.actions.some(action => action.running)) };
}
try {
  for (const project of await get('/api/projects')) {
    const root = `/api/projects/${encodeURIComponent(project.id)}`;
    const item = { id: project.id, name: project.name, scopes: [], excluded: [], errors: [] }; projects.push(item);
    try {
      const [application, worktrees] = await Promise.all([get(root + '/application'), get(root + '/git/worktrees')]);
      assert(Array.isArray(application.tasks) && Array.isArray(worktrees.worktrees));
      // The worktree application API explicitly rejects the main checkout before reading runtime.
      // Legacy task states, including tasks at that path, are still inspected below.
      for (const tree of worktrees.worktrees.filter(tree => tree.exists && !tree.isMainWorktree)) {
        try { item.scopes.push({ kind: 'worktree', directory: tree.path, ...summarize(await get(root + '/worktree/application?' + new URLSearchParams({ directory: tree.path }))) }); }
        catch (error) { item.errors.push({ directory: tree.path, error: String(error) }); }
      }
      item.excluded = worktrees.worktrees.filter(tree => tree.isMainWorktree || !tree.exists).map(tree => ({ directory: tree.path, reason: tree.isMainWorktree ? 'Main checkout is not a supported worktree application address; task states remain included.' : 'Worktree directory does not exist.' }));
      for (const task of application.tasks) {
        try { item.scopes.push({ kind: 'task', taskId: task.taskId, directory: task.worktreePath, ...summarize(await get(root + `/tasks/${encodeURIComponent(task.taskId)}/application`)) }); }
        catch (error) { item.errors.push({ taskId: task.taskId, error: String(error) }); }
      }
    } catch (error) { item.errors.push({ error: String(error) }); }
  }
} catch (error) { errors.push(String(error)); }
const active = projects.flatMap(project => project.scopes.filter(scope => scope.active).map(scope => ({ projectId: project.id, projectName: project.name, ...scope })));
const result = { capturedAt: new Date().toISOString(), readOnly: true, startsOrStopsSent: false, allowedAtObservation: errors.length === 0 && projects.every(project => project.errors.length === 0) && active.length === 0,
  projects, active, errors, note: 'Read-only snapshot, not an atomic admission fence or permission. Recheck before any stop/update; unknown effects/history are not closed.' };
await writeFile(join(output, 'preflight.json'), JSON.stringify(result, null, 2));
console.log(JSON.stringify({ output, allowedAtObservation: result.allowedAtObservation, activeScopes: active.length, errors: errors.length + projects.reduce((total, project) => total + project.errors.length, 0) }));
if (!result.allowedAtObservation) process.exitCode = 2;
