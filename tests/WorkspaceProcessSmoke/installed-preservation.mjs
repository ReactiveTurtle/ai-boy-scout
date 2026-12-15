import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { DatabaseSync, backup } from 'node:sqlite';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const before = process.argv.includes('--before');
const output = resolve(process.env.TODOGRAPH_PRESERVATION_OUTPUT ?? 'artifacts/workspace-process/installed'); await mkdir(output, { recursive: true });
const source = process.env.TODO_GRAPH_DB ?? join(process.env.LOCALAPPDATA, 'todo-graph-v2/todo-graph.db');
const db = new DatabaseSync(source, { readOnly: true });
const tables = {
  runs: 'SELECT Id, ProjectTaskId FROM process_runs',
  tasks: 'SELECT Id, ProjectId, InitialDescription, Description, Title, TaskNumber FROM project_tasks',
  documents: 'SELECT Id, ProcessRunId, Name, Content FROM process_artifacts WHERE Kind = \'Markdown\'',
  comments: 'SELECT Id, ProcessRunId, ArtifactId, Text FROM artifact_comments',
  executions: 'SELECT Id, ProcessRunId, StageId FROM process_run_stage_executions',
  log: 'SELECT ProcessRunId || \':\' || Sequence AS Id, Text, Kind, StageExecutionId FROM process_run_log_entries',
};
function snapshot(connection = db) {
  const result = {};
  for (const [name, sql] of Object.entries(tables)) {
    result[name] = {};
    for (const row of connection.prepare(sql).iterate()) result[name][row.Id] = createHash('sha256').update(JSON.stringify(row)).digest('hex');
  }
  return result;
}
try {
  if (before) {
    const path = resolve(output, 'before-update-' + new Date().toISOString().replaceAll(':', '-') + '.db');
    await backup(db, path);
    const saved = new DatabaseSync(path, { readOnly: true });
    try {
      assert.equal(saved.prepare('PRAGMA quick_check').get().quick_check, 'ok');
      await writeFile(resolve(output, 'before.json'), JSON.stringify({ database: source, backup: path, tables: snapshot(saved) }));
    } finally { saved.close(); }
    console.log('PASS consistent SQLite backup before workspace migration: ' + path);
  } else {
    const saved = JSON.parse(await readFile(resolve(output, 'before.json'), 'utf8')), current = snapshot(), counts = {};
    assert.equal(source, saved.database);
    for (const [name, rows] of Object.entries(saved.tables)) {
      counts[name] = Object.keys(rows).length;
      for (const [id, hash] of Object.entries(rows)) assert.equal(current[name][id], hash, `${name}/${id} was removed or rewritten`);
    }
    const migrations = db.prepare('SELECT MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId').all().map(x => x.MigrationId);
    assert(migrations.includes('20261123132000_BackfillWorkspaceHistoryOwnership'));
    await writeFile(resolve(output, 'preservation-result.json'), JSON.stringify({ passed: true, counts, migrations, backup: saved.backup }, null, 2));
    console.log('PASS installed migration: old run owners/tasks/documents/comments/executions/log entries preserved. ' + JSON.stringify(counts));
  }
} finally { db.close(); }
