// Read-only installed preflight + consistent SQLite backup. No model, control POST, or source DB writes.
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const { DatabaseSync, backup } = require('node:sqlite');
(async () => {
  if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
  const [taskUrl, output] = process.argv.slice(2), url = new URL(taskUrl);
  assert.equal(url.hostname, '127.0.0.1');
  const get = async target => { const r = await fetch(target, { signal: AbortSignal.timeout(20000) }); assert.equal(r.status, 200); return r.json(); };
  const projectApi = url.origin + '/api' + url.pathname.split('/tasks/')[0];
  const discovery = await get(projectApi + '/application'), runtime = [];
  for (const task of discovery.tasks) {
    const state = await get(url.origin + task.statusUrl);
    const active = state.services.filter(service => service.processIds?.length || ['Running', 'Starting', 'WaitingForLaunch'].includes(service.state));
    assert.ok(!state.canStop && active.length === 0, 'Application runtime must be inactive before update; never stop it here.');
    runtime.push({ taskId: task.taskId, canStop: state.canStop, active: active.length });
  }
  const sourcePath = path.join(process.env.LOCALAPPDATA, 'todo-graph-v2', 'todo-graph.db');
  const source = new DatabaseSync(sourcePath, { readOnly: true });
  let destination, pass;
  try {
    assert.equal(source.prepare('SELECT COUNT(*) AS n FROM task_analyses WHERE ActiveTaskId IS NOT NULL').get().n, 0, 'No active analyses during migration/update.');
    pass = source.prepare('SELECT Id, AnalysisId, Attempt, Status, ChatId, SourcesJson, InputJson FROM task_analysis_passes WHERE Id=543 AND AnalysisId=7').get();
    assert.equal(pass.Status, 'Interrupted'); assert.equal(pass.Attempt, 1);
    const packet = JSON.parse(pass.InputJson);
    // Keep only provenance for offline response replay, not another copy of the raw96k prompt.
    pass.InputJson = JSON.stringify({ representation: packet.representation });
    destination = path.join(path.dirname(sourcePath), 'backups', `output-repair-${new Date().toISOString().replaceAll(':', '-')}.db`);
    await backup(source, destination);
  } finally { source.close(); }
  const copy = new DatabaseSync(destination, { readOnly: true }); let integrity;
  try { integrity = copy.prepare('PRAGMA integrity_check').get().integrity_check; assert.equal(integrity, 'ok'); } finally { copy.close(); }
  await fs.mkdir(output, { recursive: true });
  await fs.writeFile(path.join(output, 'packet543-bindings.json'), JSON.stringify(pass, null, 2), { flag: 'wx' });
  await fs.writeFile(path.join(output, 'backup-result.json'), JSON.stringify({ destination, integrity, runtime, originalSourceWrites: 0, modelCalls: 0 }, null, 2), { flag: 'wx' });
  console.log(JSON.stringify({ destination, integrity, runtimeTasks: runtime.length, active: 0, sourceWrites: 0, modelCalls: 0 }));
})().catch(error => { console.error(error); process.exitCode = 1; });
