// Read-only final receipts for the actual user-resumed run; no fixture, controls or model dispatch.
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const crypto = require('node:crypto');
(async () => {
  if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
  const [output] = process.argv.slice(2), firstDir = path.join(path.dirname(output), '20261119-01');
  const read = async file => JSON.parse(await fs.readFile(file, 'utf8'));
  const origin = 'http://127.0.0.1:5207', base = origin + '/api/projects/37db93da-0111-4b8f-ba22-db7b003d91bb/tasks/d32863e9-6c0b-4d0e-a73d-8240569cfdaf/analyses';
  const get = async url => { const r = await fetch(url.startsWith('/') ? origin + url : url, { signal: AbortSignal.timeout(20000) }); assert.equal(r.status, 200); return r.json(); };
  const hash = value => crypto.createHash('sha256').update(value).digest('hex').toUpperCase();
  const observation = await read(path.join(output, 'real-output-repair-observation.json'));
  const first = await read(path.join(firstDir, 'real-output-repair-observation.json'));
  const before = await read(path.join(firstDir, 'before-resume.json'));
  assert.equal(first.writes.length, 1); assert.equal(first.writes[0].body.expectedRevision, 9); assert.equal(observation.writes.length, 0);
  assert.equal(observation.errors.length, 0); assert.equal(observation.fixture, false);
  const repair = observation.nativeChats.find(c => c.label === 'output-repair-543');
  assert.equal(repair.requests.length, 1); assert.equal(repair.responses.length, 1);
  assert.equal(repair.requests[0].id, 'msg_analysis_output_repair_7_543_0');
  assert.equal(repair.requests[0].mode, 'OutputRepair'); assert.equal(repair.requests[0].hasEvidenceContent, false);
  assert.equal(repair.requests[0].sourceBindings, 6); assert.equal(repair.requests[0].originalConclusionCharacters, 8460);
  const original = await get(base + '/7/notes/543/original-answer'), raw = JSON.parse(original.answer);
  assert.equal(hash(original.answer), original.sha256); assert.equal(original.sha256, '83E611AE27058329E0BF0D8407B6ED6827179F0485584B726E59B0B7C3F8E2E9');
  const native = await get(origin + original.chatUrl.replace('/api/opencode/chats/', '/api/chats/') + '/messages?limit=100');
  assert.deepEqual(native.messages.map(m => m.id), before.oldPacketMessageIds, 'No reread/attempt1 sent to original packet chat.');
  async function notes(id) {
    const items = []; let after = null;
    do { const p = await get(base + '/' + id + '/notes' + (after == null ? '' : '?after=' + after)); items.push(...p.items); after = p.nextCursor; } while (after != null);
    return items;
  }
  const all = await notes(7), compact = all.find(n => n.id === 543);
  assert.equal(hash(JSON.stringify(all.filter(n => n.id < 543))), before.oldNotesSha256);
  assert.equal(compact.blockedReason, raw.blockedReason); assert.equal(compact.conclusion.length, 6848);
  const identifiers = [...new Set(raw.conclusion.match(/\b(?:[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}|[A-F0-9]{64}|ses_[A-Za-z0-9_]+)\b/g))];
  const missing = identifiers.filter(id => !compact.conclusion.includes(id)); assert.deepEqual(missing, []);
  const frozen = await read('artifacts/task-analysis-output-repair-installed-20261119/frozen-chain-before.json');
  const unchanged = [];
  for (const expected of frozen.analyses.filter(a => a.id !== 7)) {
    const detail = await get(base + '/' + expected.id), originalNotes = await notes(expected.id);
    const fingerprint = hash(JSON.stringify({ analysis: detail.analysis, report: detail.report, files: detail.files, notes: originalNotes, gaps: detail.gaps }));
    assert.equal(fingerprint.toLowerCase(), expected.sha256); unchanged.push(expected.id);
  }
  const last = observation.snapshots.at(-1), current = await get(base + '/7');
  const result = { status: 'PASS', at: new Date().toISOString(), realUserResumeRequests: 1, rawPacket543Reread: false,
    original: { characters: raw.conclusion.length, sha256: original.sha256 }, compactCharacters: compact.conclusion.length,
    repairCalls: repair.requests.length, repairInputBytes: repair.requests[0].inputBytes, repairSeconds: repair.responses[0].durationSeconds,
    exactIdentifiersPreserved: identifiers.length, missingIdentifiers: missing,
    prior199NotesUnchanged: true, historicalAnalysesUnchanged: unchanged,
    observedReviews: last.newNotes, observedProgress: { at: last.at, processedCharacters: last.processedCharacters,
      knownCharacters: last.knownCharacters, savedConclusions: last.savedConclusions, budgetPasses: last.budgetPasses, estimate: last.estimate },
    current: { status: current.analysis.status, revision: current.analysis.revision, pauseReason: current.analysis.pauseReason,
      processedCharacters: current.progress.processedCharacters, savedConclusions: current.progress.savedConclusions, budgetPasses: current.progress.budgetPasses },
    observerWritesDuringVerification: 0, limitation: 'Actual repair and next3 Reviews observed; remaining full-history queue/synthesis not completed or accepted.' };
  await fs.writeFile(path.join(output, 'real-output-repair-verification.json'), JSON.stringify(result, null, 2)); console.log(JSON.stringify(result));
})().catch(error => { console.error(error); process.exitCode = 1; });
