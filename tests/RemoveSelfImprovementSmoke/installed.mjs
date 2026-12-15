import assert from 'node:assert/strict';
import { DatabaseSync } from 'node:sqlite';
import { createHash } from 'node:crypto';
import { existsSync, readFileSync, writeFileSync, mkdirSync } from 'node:fs';
import { resolve, join } from 'node:path';

assert(process.env.BOY_SCOUT_VERIFY_SESSION, 'Use invoke-verify.ps1. This script performs read-only installed checks.');
const before = process.argv.includes('--before');
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
const output = resolve('artifacts/remove-self-improvement');
mkdirSync(output, { recursive: true });
const get = async path => {
  const response = await fetch(base + path, { signal: AbortSignal.timeout(20000) });
  assert.equal(response.status, 200, path);
  return response.json();
};
assert.equal((await get('/api/health')).status, 'ok');
const processes = await get('/api/processes');
const projects = await get('/api/projects');
assert(Array.isArray(await get('/api/inbox')));
const db = new DatabaseSync(join(process.env.LOCALAPPDATA, 'todo-graph-v2', 'todo-graph.db'), { readOnly: true });
try {
  const fingerprint = sql => createHash('sha256').update(JSON.stringify(db.prepare(sql).all())).digest('hex');
  const preserved = {
    projects: fingerprint('SELECT Id, Name, FullPath FROM projects ORDER BY Id'),
    tasks: fingerprint('SELECT Id, ProjectId, Title, Description FROM project_tasks ORDER BY Id'),
    definitions: fingerprint('SELECT * FROM processes ORDER BY Id'),
    stages: fingerprint('SELECT * FROM process_stages ORDER BY Id'),
  };
  const files = [];
  for (const project of projects) {
    const launch = join(project.fullPath, '.todograph', 'launch');
    const profile = join(launch, 'profile.json');
    if (existsSync(profile)) {
      files.push({ path: profile, sha256: createHash('sha256').update(readFileSync(profile)).digest('hex') });
      const state = JSON.parse(readFileSync(profile, 'utf8'));
      for (const [group, field] of [['services', 'scriptPath'], ['files', 'storagePath']])
        for (const item of state[group] ?? []) if (item[field]) {
          const path = resolve(project.fullPath, item[field]);
          files.push({ path, sha256: createHash('sha256').update(readFileSync(path)).digest('hex') });
        }
    }
    if (!before) {
      assert(!existsSync(join(launch, 'preparation.json')), 'Legacy preparation remains');
      assert(!existsSync(join(launch, 'preparations')), 'Legacy candidates remain');
    }
  }
  const retiredTables = db.prepare("SELECT name FROM sqlite_master WHERE type='table' AND (name LIKE 'process_feedback%' OR name LIKE 'process_recovery%' OR name IN ('blocked_repair_reviews','stage_scripts_preparations','application_panel_preparations')) ORDER BY name").all().map(row => row.name);
  if (before) {
    // Hashes/identities only: no feature history, DB copy, session messages or backup.
    writeFileSync(join(output, 'preservation-baseline.json'), JSON.stringify({ preserved, files, capturedAt: new Date().toISOString() }, null, 2));
    console.log(JSON.stringify({ preflight: true, retiredTableCount: retiredTables.length, processes: processes.length, projects: projects.length, publishedFiles: files.length }));
  } else {
    assert.deepEqual(retiredTables, []);
    assert.equal(db.prepare("SELECT COUNT(*) AS n FROM pragma_table_info('task_analyses') WHERE name IN ('HandoffStatus','HandoffError','FeedbackId','FeedbackProcessId','HandedAt')").get().n, 0);
    assert.equal(db.prepare("SELECT COUNT(*) AS n FROM process_versions WHERE Origin='ai'").get().n, 0);
    assert.equal(db.prepare("SELECT COUNT(*) AS n FROM process_runs WHERE Status='WaitingForFeedback'").get().n, 0);
    assert.equal(db.prepare("SELECT COUNT(*) AS n FROM process_run_log_entries WHERE Kind IN ('FeedbackWaitRegistered','FeedbackWaitReviewRequested','InfrastructureRecoveryRequested')").get().n, 0);
    assert.equal(db.prepare('PRAGMA integrity_check').get().integrity_check, 'ok');
    const root = join(process.env.LOCALAPPDATA, 'todo-graph-v2');
    for (const name of ['repair-profiles', 'repair-checks', 'feedback-review-grant.json']) assert(!existsSync(join(root, name)), name);
    const baselinePath = join(output, 'preservation-baseline.json');
    const baseline = existsSync(baselinePath) ? JSON.parse(readFileSync(baselinePath, 'utf8')) : null;
    if (baseline) {
      assert.deepEqual(preserved, baseline.preserved, 'Unrelated project/task/definition content changed; investigate before claiming preservation');
      for (const file of baseline.files) assert.equal(createHash('sha256').update(readFileSync(file.path)).digest('hex'), file.sha256, file.path);
    }
    for (const path of [`/api/processes/${processes[0].id}/feedback`, `/api/processes/${processes[0].id}/feedback/recovery`, `/api/processes/${processes[0].id}/author`, `/api/projects/${projects[0].id}/application-preparation`]) {
      const response = await fetch(base + path, { signal: AbortSignal.timeout(10000) });
      assert.equal(response.status, 404, path);
    }
    const result = { status: 'PASS', verifiedScope: 'Installed retirement schema/files/API; preservation is independently tested on isolated fixtures', verifiedAt: new Date().toISOString(), retiredTables: 0, legacyAiVersions: 0, retiredMarkers: 0, projectCandidateFiles: 0, publishedFilesReadable: files.length, publishedFilesUnchanged: baseline ? baseline.files.length : null, unrelatedContentHashesUnchanged: baseline ? true : null, preservationBaselineAvailable: !!baseline, sqliteIntegrity: 'ok', noModifyingHttpRequests: true };
    writeFileSync(join(output, 'installed-result.json'), JSON.stringify(result, null, 2));
    console.log(JSON.stringify(result));
  }
} finally { db.close(); }
