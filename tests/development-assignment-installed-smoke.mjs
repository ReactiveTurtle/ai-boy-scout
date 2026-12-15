import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { readFileSync } from 'node:fs';
import path from 'node:path';
import { DatabaseSync } from 'node:sqlite';

assert.ok(process.env.BOY_SCOUT_VERIFY_SESSION, 'Use scripts/invoke-verify.ps1 with a unique SessionId.');
const origin = 'http://127.0.0.1:5207';
const health = await fetch(`${origin}/api/health`, { signal: AbortSignal.timeout(5000) });
assert.equal(health.status, 200);
assert.equal((await health.json()).status, 'ok');
const ui = await fetch(origin, { signal: AbortSignal.timeout(5000) });
assert.equal(ui.status, 200);
assert.match(ui.headers.get('content-type') ?? '', /text\/html/);

const hash = file => createHash('sha256').update(readFileSync(file)).digest('hex');
for (const [project, assembly] of [['TodoGraph.Infrastructure', 'TodoGraph.Infrastructure'], ['TodoGraph.Api', 'TodoGraph.Module'],
  ['Modules/SessionManagement', 'SessionManagement'], ['Modules/Contracts', 'ModuleContracts']]) {
  assert.equal(hash(path.join('artifacts', 'todo-graph', `${assembly}.dll`)),
    hash(path.join('src', project, 'bin', 'Release', 'net10.0', `${assembly}.dll`)), `${assembly}: installed assembly matches the published Release build`);
}

const database = path.join(process.env.LOCALAPPDATA, 'todo-graph-v2', 'todo-graph.db');
const db = new DatabaseSync(database, { readOnly: true });
try {
  assert.ok(db.prepare("SELECT MigrationId FROM __EFMigrationsHistory WHERE MigrationId LIKE '%_AddDevelopmentAssignments'").get(),
    'Running installation migrated assignment storage');
  assert.ok(db.prepare("SELECT MigrationId FROM __EFMigrationsHistory WHERE MigrationId LIKE '%_AddDevelopmentAssignmentExecution'").get(),
    'Running installation migrated assignment execution fences');
  assert.ok(db.prepare("SELECT MigrationId FROM __EFMigrationsHistory WHERE MigrationId LIKE '%_AddDevelopmentDialogue'").get(),
    'Running installation migrated nullable-run chat and coordinator fences');
  assert.ok(db.prepare("SELECT MigrationId FROM __EFMigrationsHistory WHERE MigrationId LIKE '%_AddDevelopmentStageEvents'").get(),
    'Running installation migrated confirmed host completion events');
   const columns = new Set(db.prepare("PRAGMA table_info('development_assignments')").all().map(item => item.name));
  for (const name of ['Id', 'RequestId', 'SourceSupplementId', 'Kind', 'Instruction', 'RunId', 'ExecutionId', 'SourceRevision',
    'State', 'DispatchRequestId', 'Directory', 'ContextRevision', 'ExecutorChatId', 'ChatCreationStarted', 'SubmissionStarted', 'ResultJson'])
    assert.ok(columns.has(name), `Assignment storage includes ${name}`);
  assert.ok(db.prepare("PRAGMA index_list('development_assignments')").all()
    .some(item => item.name === 'IX_development_assignments_TaskId_RequestId' && item.unique === 1), 'RequestId uniqueness enforced by SQLite');
  assert.ok(db.prepare("PRAGMA foreign_key_list('development_assignments')").all()
    .some(item => item.table === 'task_supplements' && item.from === 'SourceSupplementId'), 'Assignment references existing TodoGraph dialogue');
  assert.equal(db.prepare(`SELECT COUNT(*) AS count FROM development_assignments a LEFT JOIN task_supplements s ON s.Id = a.SourceSupplementId
    WHERE s.Id IS NULL OR s.TaskId <> a.TaskId OR s.ProjectId <> a.ProjectId OR a.Kind NOT IN ('Stage', 'Standalone')
       OR (a.Kind = 'Standalone' AND (a.RunId IS NOT NULL OR a.ExecutionId IS NOT NULL))
       OR (a.Kind = 'Stage' AND (a.RunId IS NULL OR a.ExecutionId IS NULL OR a.SourceRevision IS NULL))`).get().count, 0,
    'Installed assignments preserve source/task and Stage/Standalone invariants');
   assert.equal(db.prepare(`SELECT COUNT(*) AS count FROM development_assignments a JOIN task_supplements s ON s.Id = a.SourceSupplementId WHERE a.State <> 'Recorded'
     AND (a.DispatchRequestId IS NULL OR a.Directory IS NULL OR (a.ContextRunId IS NULL AND s.RunId IS NOT NULL) OR a.ContextRevision IS NULL OR a.Model IS NULL)`).get().count, 0,
    'Admitted assignments retain their pinned execution identity/context');
} finally { db.close(); }
console.log('PASS: installed API/UI ready, matching Release/module assemblies, assignment storage/execution migrations and read-only data invariants.');
console.log('Read-only installation check does not dispatch a production assignment. Full real chat-to-coordinator-to-executor edit/read is checked by DevelopmentDialogueSmoke --native; visible Chrome UI by its --browser scenario.');
