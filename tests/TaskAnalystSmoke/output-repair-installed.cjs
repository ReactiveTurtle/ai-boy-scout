// GET/read-only SQLite assertion after install. Never resumes the real rejected packet.
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const { DatabaseSync } = require('node:sqlite');
(async () => {
  if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
  const [taskUrl, output] = process.argv.slice(2), url = new URL(taskUrl); assert.equal(url.hostname, '127.0.0.1');
  const reply = await fetch(url.origin + '/api' + url.pathname + '/analyses/7'); assert.equal(reply.status, 200); const state = await reply.json();
  assert.equal(state.analysis.status, 'Paused'); assert.equal(state.analysis.revision, 9);
  assert.equal(state.progress.processedCharacters, 191940); assert.equal(state.progress.savedConclusions, 199);
  assert.equal(state.analysis.pauseReason, 'Пакет аналитика не содержит допустимое заключение. Прогресс не продвинут.');
  const db = new DatabaseSync(path.join(process.env.LOCALAPPDATA, 'todo-graph-v2', 'todo-graph.db'), { readOnly: true });
  let migration, pass;
  try {
    migration = db.prepare('SELECT MigrationId FROM __EFMigrationsHistory WHERE MigrationId LIKE ?').get('%_AddTaskAnalysisOutputRepair'); assert.ok(migration);
    pass = db.prepare('SELECT Id, AnalysisId, Attempt, Status, OriginalAnswer, OriginalAnswerAttempt, OutputRepairState, OutputRepairChatId, OutputRepairInputJson, OutputRepairError FROM task_analysis_passes WHERE Id=543').get();
    assert.equal(pass.AnalysisId, 7); assert.equal(pass.Attempt, 1); assert.equal(pass.Status, 'Interrupted');
    for (const key of ['OriginalAnswer', 'OriginalAnswerAttempt', 'OutputRepairState', 'OutputRepairChatId', 'OutputRepairInputJson', 'OutputRepairError']) assert.equal(pass[key], null);
  } finally { db.close(); }
  const result = { status: 'PASS', migration: migration.MigrationId, realAnalysis: { id: 7, status: state.analysis.status,
    revision: state.analysis.revision, notes: state.progress.savedConclusions, processedCharacters: state.progress.processedCharacters },
    realPacket: pass, liveModelStarted: false, observerWrites: 0, limitation: 'Real repair requires explicit resume; only controlled installed-byte fixture exercises model adapter.' };
  await fs.writeFile(path.join(output, 'output-repair-installed-result.json'), JSON.stringify(result, null, 2)); console.log(JSON.stringify(result));
})().catch(error => { console.error(error); process.exitCode = 1; });
