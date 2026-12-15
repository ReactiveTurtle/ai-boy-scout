// Observation only: API GET + read-only SQLite snapshots. Never resumes or interrupts a native turn.
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const crypto = require('node:crypto');
const { DatabaseSync } = require('node:sqlite');
(async () => {
  assert.ok(process.env.BOY_SCOUT_VERIFY_SESSION, 'Use invoke-verify.ps1.');
  const [baselineDir, observationDir] = process.argv.slice(2);
  const baseline = JSON.parse(await fs.readFile(path.join(baselineDir, 'range-before.json'), 'utf8'));
  const observation = JSON.parse(await fs.readFile(path.join(observationDir, 'real-analysis-observation.json'), 'utf8'));
  const hash = v => crypto.createHash('sha256').update(JSON.stringify(v)).digest('hex');
  const old = new DatabaseSync(path.join(baselineDir, 'before-update.db'), { readOnly: true });
  const db = new DatabaseSync(path.join(process.env.LOCALAPPDATA, 'todo-graph-v2/todo-graph.db'), { readOnly: true });
  let row, completed, added, ranges, accepted, receipts, oldCompleted;
  try {
    db.exec('BEGIN');
    for (let id = 1; id <= 6; id++) {
      assert.deepEqual(db.prepare('SELECT * FROM task_analyses WHERE Id=?').get(id), old.prepare('SELECT * FROM task_analyses WHERE Id=?').get(id), `Old analysis #${id} unchanged`);
      assert.deepEqual(db.prepare('SELECT * FROM task_analysis_passes WHERE AnalysisId=? ORDER BY Id').all(id), old.prepare('SELECT * FROM task_analysis_passes WHERE AnalysisId=? ORDER BY Id').all(id));
    }
    oldCompleted = old.prepare("SELECT * FROM task_analysis_passes WHERE AnalysisId=7 AND Status='Completed' ORDER BY Id").all();
    completed = db.prepare("SELECT * FROM task_analysis_passes WHERE AnalysisId=7 AND Status='Completed' ORDER BY Id").all();
    for (const pass of oldCompleted) {
      const now = completed.find(p => p.Id === pass.Id); assert.ok(now, 'Old conclusion not removed');
      const expected = { ...pass }, actual = { ...now };
      delete expected.ParentPassId; delete actual.ParentPassId; // New synthesis ancestry is permitted, not a change of conclusion/input.
      assert.deepEqual(actual, expected, `Old pass #${pass.Id} remains exact`);
    }
    const ids = new Set(oldCompleted.map(p => p.Id)); added = completed.filter(p => p.Kind === 'Review' && !ids.has(p.Id));
    assert.ok(added.length >= 5, 'At least five newly accepted real Reviews');
    row = db.prepare('SELECT * FROM task_analyses WHERE Id=7').get();
    assert.equal(row.ExecutionVersion, 2); assert.equal(row.ConcurrencyLimit, 4); assert.equal(row.PassLimit, 100); assert.equal(row.MinuteLimit, 30);
    assert.ok(row.BudgetPasses <= 100);
    assert.ok(db.prepare("SELECT COUNT(*) AS n FROM task_analysis_passes WHERE AnalysisId=7 AND Status='Running'").get().n <= 4);
    ranges = db.prepare('SELECT * FROM task_analysis_ranges WHERE AnalysisId=7 ORDER BY FileId, Offset').all();
    for (let i = 1; i < ranges.length; i++) if (ranges[i].FileId === ranges[i - 1].FileId) assert.ok(ranges[i - 1].End <= ranges[i].Offset, 'No overlapping or repeated pinned intervals');
    accepted = db.prepare('SELECT SUM(r.End-r.Offset) AS chars FROM task_analysis_ranges r JOIN task_analysis_receipts c ON c.PassId=r.PassId WHERE r.AnalysisId=7').get().chars;
    receipts = db.prepare('SELECT COUNT(*) AS n FROM task_analysis_receipts WHERE AnalysisId=7').get().n;
    assert.equal(receipts, completed.length);
    assert.ok(accepted > baseline.analyses.find(a => a.id === 7).processed);
    const pins = 'FileId, SnapshotId, Path, Sha256, Characters, ProjectionSha256, ProjectionCharacters';
    assert.deepEqual(db.prepare(`SELECT ${pins} FROM task_analysis_files WHERE AnalysisId=7 ORDER BY FileId`).all(), old.prepare(`SELECT ${pins} FROM task_analysis_files WHERE AnalysisId=7 ORDER BY FileId`).all());
    for (const f of old.prepare('SELECT FileId, AnalysisThrough FROM task_analysis_files WHERE AnalysisId=7').all())
      assert.ok(db.prepare('SELECT AnalysisThrough FROM task_analysis_files WHERE AnalysisId=7 AND FileId=?').get(f.FileId).AnalysisThrough >= f.AnalysisThrough);
    db.exec('COMMIT');
  } finally { db.close(); old.close(); }
  const origin = new URL(observation.taskUrl).origin;
  const api = origin + '/api' + new URL(observation.taskUrl).pathname + '/analyses/7';
  const get = async url => { const r = await fetch(url, { signal: AbortSignal.timeout(30000), cache: 'no-store' }); assert.ok(r.ok, `GET ${url}: ${r.status}`); return r.json(); };
  const notes = []; let cursor = 0;
  do { const page = await get(api + '/notes?afterCompletion=' + cursor); notes.push(...page.items); cursor = page.nextCompletionCursor; } while (cursor != null);
  const ids = new Set(oldCompleted.map(p => p.Id));
  const preserved = notes.filter(n => ids.has(n.id)).map(n => { const v = { ...n }; delete v.completionSequence; return v; }).sort((a, b) => a.id - b.id);
  assert.equal(preserved.length, oldCompleted.length); assert.equal(hash(preserved), baseline.analyses.find(a => a.id === 7).notes);
  const native = [], events = [];
  for (const p of added) {
    const timeline = (await get(origin + `/api/chats/${p.ChatId.toLowerCase()}/messages?limit=100`)).messages;
    const messageId = `msg_analysis_packet_7_${p.Id}_${p.Attempt}`;
    assert.equal(timeline.filter(m => m.type === 'user' && m.id === messageId).length, 1, 'One exact native user envelope per accepted attempt');
    let current = null; const answers = [];
    for (const m of timeline) {
      if (m.type === 'user' || m.type === 'synthetic') current = m.id;
      if (current === messageId && m.type === 'assistant' && m.time?.completed && !m.error && m.finish !== 'tool-calls') answers.push(m);
    }
    assert.ok(answers.length, 'Accepted Review has a real completed native answer');
    const last = answers.at(-1); const raw = (last.content ?? []).filter(c => c.type === 'text').map(c => c.text).join('');
    const parsed = JSON.parse(raw);
    if (p.OriginalAnswer == null) assert.equal(parsed.conclusion, p.Conclusion);
    else assert.equal(raw, p.OriginalAnswer);
    const start = answers[0].time.created, end = last.time.completed;
    assert.ok(end >= start); events.push([start, 1], [end, -1]);
    native.push({ passId: p.Id, messageId, assistantId: last.id, created: start, completed: end, nativeUserEnvelopes: 1, repaired: p.OriginalAnswer != null });
  }
  let active = 0, maxNativeOverlap = 0;
  for (const [, change] of events.sort((a, b) => a[0] - b[0] || a[1] - b[1])) { active += change; maxNativeOverlap = Math.max(maxNativeOverlap, active); }
  assert.ok(maxNativeOverlap >= 2 && maxNativeOverlap <= 4, 'Real native model turns overlap within four-slot cap');
  assert.ok(observation.snapshots.every(s => (s.activeCalls ?? 0) <= 4 && s.budgetPasses <= 100));
  assert.equal(observation.writes.length, 0); assert.deepEqual(observation.errors, []);
  const result = { status: 'PASS', checkedAt: new Date().toISOString(), analysisId: 7, oldNotesPreserved: oldCompleted.length, newAcceptedReviews: added.length,
    acceptedCharacters: accepted, receiptCount: receipts, budgetPasses: row.BudgetPasses, maxNativeOverlap, native, original543Preserved: true,
    oldAnalysesUnchanged: [1, 2, 3, 4, 5, 6], repeatedPinnedIntervals: 0, observerWrites: 0, limitation: 'Operational prefix only; full remaining real corpus/synthesis and whole-analysis speed not yet verified.' };
  await fs.writeFile(path.join(observationDir, 'live-range-audit.json'), JSON.stringify(result, null, 2)); console.log(JSON.stringify(result));
})().catch(error => { console.error(error); process.exitCode = 1; });
