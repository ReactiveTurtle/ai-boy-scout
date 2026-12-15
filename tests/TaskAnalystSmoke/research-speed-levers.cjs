// Offline/read-only analysis of an existing run. Native GETs only; ZERO model/control/source writes.
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const crypto = require('node:crypto');
const { DatabaseSync } = require('node:sqlite');

(async () => {
  if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
  const [output] = process.argv.slice(2); assert.ok(output);
  await fs.mkdir(output, { recursive: true });
  const digest = value => crypto.createHash('sha256').update(value).digest('hex').toUpperCase();
  const db = new DatabaseSync(path.join(process.env.LOCALAPPDATA, 'todo-graph-v2', 'todo-graph.db'), { readOnly: true });
  let analysis, files, passes;
  try {
    db.exec('BEGIN');
    analysis = db.prepare('SELECT Id, ProjectId, TaskId, SnapshotId, ProjectionVersion, Status, Revision, BudgetPasses, PassLimit, MinuteLimit FROM task_analyses WHERE Id=7').get();
    files = db.prepare('SELECT FileId, Path, Sha256, ProjectionSha256, ProjectionCharacters, AnalysisThrough FROM task_analysis_files WHERE AnalysisId=7 ORDER BY FileId').all();
    passes = db.prepare('SELECT Id, Kind, Status, ParentPassId, Conclusion, BlockedReason, CreatedAt, CompletedAt, ProcessingMilliseconds, CycleStartedAt, ChatId, OutputRepairChatId, InputJson, SourcesJson, OriginalAnswer, OutputRepairState FROM task_analysis_passes WHERE AnalysisId=7 ORDER BY Id').all();
    db.exec('COMMIT');
  } finally { db.close(); }
  assert.equal(analysis.ProjectionVersion, 3); assert.equal(analysis.PassLimit, 100); assert.equal(analysis.MinuteLimit, 30);
  const cache = path.join(process.env.LOCALAPPDATA, 'todo-graph-v2', 'analysis-projections', '7');
  const categories = new Map(), lines = new Map(), paragraphs = new Map(), literalValues = new Map();
  const blockIds = new Map(), registry = []; let canonicalRowCharacters = 0, shortIdRowCharacters = 0, hostReferenceOccurrences = 0;
  const shortId = id => { assert.match(id, /^[A-F0-9]{64}$/); if (!blockIds.has(id)) { blockIds.set(id, 'b' + registry.length.toString(36)); registry.push(id); } return blockIds.get(id); };
  const restoreId = id => { assert.match(id, /^b[0-9a-z]+$/); return registry[parseInt(id.slice(1), 36)]; };
  function ids(node, reverse = false) {
    if (!Array.isArray(node)) return node;
    const tag = node[0];
    if (tag === 'ref' || tag === 'shared-ref') {
      if (!reverse) hostReferenceOccurrences++;
      return [tag, reverse ? restoreId(node[1]) : shortId(node[1]), ...node.slice(2)];
    }
    if (tag === 'object') return [tag, node[1].map(([key, value]) => [key, ids(value, reverse)])];
    if (tag.startsWith('object') || tag.startsWith('array') || tag.startsWith('parts')) return [tag, node[1].map(value => ids(value, reverse))];
    if (tag === 'encoded-json' || tag === 'string-parts') return [...node.slice(0, 3), ids(node[3], reverse)];
    return node; // Literal text/scalars/source SHA/origin are never rewritten.
  }
  function literals(node) {
    if (typeof node === 'string') { lineStats(literalValues, node, 128); return; }
    if (!Array.isArray(node)) return;
    const tag = node[0];
    if (tag === 'text') { lineStats(literalValues, node[1], 128); return; }
    if (tag === 'object') { for (const [, value] of node[1]) literals(value); return; }
    if (tag.startsWith('object') || tag.startsWith('array') || tag.startsWith('parts')) { for (const child of node[1]) literals(child); return; }
    if (tag === 'encoded-json' || tag === 'string-parts') literals(node[3]);
  }
  let units = 0, total = 0, remaining = 0, textCharacters = 0, binaryCharacters = 0, payloadNodeCharacters = 0;
  const lineStats = (map, value, min) => { if (value.length >= min) { const key = digest(value); const prior = map.get(key); if (prior) { assert.equal(prior.text, value); prior.count++; } else map.set(key, { text: value, count: 1 }); } };
  function category(row, file) {
    const loc = row.firstLocation ?? row.location ?? {}, pointer = (loc.sourcePointer ?? '') + (loc.decodedPointer ?? '');
    const tag = Array.isArray(row.node) ? row.node[0] : typeof row.node;
    const fileKind = file.Path === 'todograph.json' ? 'task' : file.Path.endsWith('/transcript.json') ? 'transcript' : 'other';
    const imageField = /\/files\/\d+\/data$/.test(pointer);
    return { key: `${fileKind}/${imageField ? 'attachment-data' : /\/messages\/\d+\/text/.test(pointer) ? 'message-text' : 'other-fields'}/${tag}`, tag, pointer, imageField };
  }
  for (const file of files) {
    const text = await fs.readFile(path.join(cache, `v3-${file.FileId}-${file.Sha256}.jsonl`), 'utf8');
    assert.equal(digest(text), file.ProjectionSha256); assert.equal(text.length, file.ProjectionCharacters);
    let offset = 0;
    for (const line of text.split('\n').filter(Boolean)) {
      const length = line.length + 1, row = JSON.parse(line), c = category(row, file), pending = offset >= file.AnalysisThrough;
      literals(row.node);
      const shortened = { ...row, ...(row.kind === 'block' ? { id: shortId(row.id) } : {}), node: ids(row.node) };
      const restored = { ...shortened, ...(row.kind === 'block' ? { id: restoreId(shortened.id) } : {}), node: ids(shortened.node, true) };
      assert.equal(JSON.stringify(restored), JSON.stringify(row), 'All row data, literal strings, source/occurrence metadata roundtrip.');
      canonicalRowCharacters += JSON.stringify(row).length + 1; shortIdRowCharacters += JSON.stringify(shortened).length + 1;
      assert.ok(offset >= file.AnalysisThrough || offset + length <= file.AnalysisThrough, 'Coverage ends only at whole units.');
      const stats = categories.get(c.key) ?? { category: c.key, units: 0, characters: 0, pendingCharacters: 0, nodeCharacters: 0 };
      stats.units++; stats.characters += length; stats.pendingCharacters += pending ? length : 0; stats.nodeCharacters += JSON.stringify(row.node).length; categories.set(c.key, stats);
      const nodeLength = JSON.stringify(row.node).length; payloadNodeCharacters += nodeLength;
      if (c.tag === 'text' && typeof row.node[1] === 'string') {
        const value = row.node[1]; textCharacters += value.length;
        const binary = c.imageField && value.length >= 512 && /^[A-Za-z0-9+/=\r\n]+$/.test(value);
        if (binary) binaryCharacters += value.length;
        else {
          for (const line of value.split('\n')) lineStats(lines, line, 80);
          for (const paragraph of value.split('\n\n')) lineStats(paragraphs, paragraph, 256);
        }
      }
      units++; total += length; remaining += pending ? length : 0; offset += length;
    }
    assert.equal(offset, text.length);
  }
  const duplicateStats = map => ({ eligibleCharacters: [...map.values()].reduce((s, x) => s + x.text.length * x.count, 0),
    duplicateCharactersBeforeReferenceOverhead: [...map.values()].reduce((s, x) => s + x.text.length * (x.count - 1), 0),
    repeatedValues: [...map.values()].filter(x => x.count > 1).length,
    mostRepeated: [...map.values()].filter(x => x.count > 1).sort((a, b) => b.text.length * (b.count - 1) - a.text.length * (a.count - 1)).slice(0, 10)
      .map(x => ({ sha256: digest(x.text), characters: x.text.length, occurrences: x.count })) });
  const frontier = passes.filter(p => p.Status === 'Completed' && p.ParentPassId == null);
  function synthesis(cap, futureReviews, futureLength, outputLength, maxNotes = 12) {
    const queue = frontier.map(p => ({ length: p.Conclusion.length, leaves: ['saved-' + p.Id], depth: 0 }))
      .concat(Array.from({ length: futureReviews }, (_, i) => ({ length: futureLength, leaves: ['future-' + i], depth: 0 })));
    const expected = queue.flatMap(n => n.leaves); let calls = 0, inputChars = 0, maxGroup = 0, maxInput = 0;
    while (queue.length > 1) {
      const group = []; let size = 0;
      while (queue.length && group.length < maxNotes && (!group.length || size + queue[0].length <= cap)) { const n = queue.shift(); group.push(n); size += n.length; }
      assert.ok(group.length > 1, 'Synthesis must shrink.'); inputChars += size; maxGroup = Math.max(maxGroup, group.length); maxInput = Math.max(maxInput, size);
      queue.push({ length: outputLength, leaves: group.flatMap(n => n.leaves), depth: 1 + Math.max(...group.map(n => n.depth)) }); calls++;
    }
    assert.equal(queue[0].leaves.length, expected.length); assert.equal(new Set(queue[0].leaves).size, expected.length);
    return { cap, maxNotes, futureReviews, futureLength, outputLength, calls, inputChars, maxGroup, maxInput, maxDepth: queue[0].depth, preservedLeaves: expected.length };
  }
  const completed = passes.filter(p => p.Status === 'Completed' && p.Kind === 'Review');
  const recent = completed.slice(-12), packetChars = recent.map(p => JSON.parse(p.SourcesJson).reduce((s, x) => s + x.end - x.offset, 0));
  const average = values => values.length ? values.reduce((s, x) => s + x, 0) / values.length : null;
  const remainingByVolume = Math.ceil(remaining / average(packetChars));
  const synthesisScenarios = [];
  for (const future of [remainingByVolume, Math.max(0, 510 - completed.length)])
  for (const cap of [24000, 48000, 96000])
  for (const outputLength of [2000, 4500, 8000]) synthesisScenarios.push(synthesis(cap, future, Math.round(average(recent.map(p => p.Conclusion.length))), outputLength));
  const get = async target => { const r = await fetch(target, { cache: 'no-store', signal: AbortSignal.timeout(20000) }); assert.equal(r.status, 200); return r.json(); };
  const native = [];
  for (const pass of completed.slice(-12)) {
    for (const [role, chat] of [['review', pass.ChatId], ['repair', pass.OutputRepairChatId]]) {
    if (!chat) continue;
    const messages = await get(`http://127.0.0.1:5207/api/chats/${chat}/messages?limit=100`);
    const requestInputs = messages.messages.filter(m => m.type === 'user').map(m => {
      let packet; try { packet = JSON.parse(m.text); } catch { }
      return { id: m.id, mode: packet?.mode, evidenceCharacters: packet?.content?.evidence?.reduce((s, x) => s + x.text.length, 0),
        canonicalContextCharacters: packet?.content?.sharedContext?.reduce((s, x) => s + x.conclusion.length, 0), inputBytes: Buffer.byteLength(m.text ?? '') };
    });
    for (const m of messages.messages.filter(m => m.type === 'assistant' && m.time?.completed)) {
      let answer; try { answer = JSON.parse((m.content ?? []).filter(x => x.type === 'text').map(x => x.text).join('')); } catch { }
      native.push({ passId: pass.Id, role, passCreatedAt: pass.CreatedAt, passCompletedAt: pass.CompletedAt, processingMilliseconds: pass.ProcessingMilliseconds,
        cycleStartedAt: pass.CycleStartedAt, repaired: !!pass.OriginalAnswer, messageId: m.id, created: m.time.created, completed: m.time.completed,
        seconds: (m.time.completed - m.time.created) / 1000, tokens: m.tokens, conclusionCharacters: answer?.conclusion?.length, input: requestInputs });
    }
    }
  }
  const timed = native.filter(n => n.role === 'review' && !n.repaired && n.conclusionCharacters <= 8000).sort((a, b) => a.created - b.created);
  const allCalls = [...native].sort((a, b) => a.created - b.created);
  const gapDetails = allCalls.slice(1).map((n, i) => n.cycleStartedAt && n.cycleStartedAt === allCalls[i].cycleStartedAt ?
    { previous: { passId: allCalls[i].passId, role: allCalls[i].role, completed: allCalls[i].completed }, next: { passId: n.passId, role: n.role,
      created: n.created, passCreatedAt: n.passCreatedAt, processingMilliseconds: n.processingMilliseconds }, seconds: (n.created - allCalls[i].completed) / 1000 } : null).filter(Boolean);
  const gaps = gapDetails.map(x => x.seconds);
  const noteDuplicates = new Map();
  for (const p of frontier) { const h = digest(p.Conclusion); const v = noteDuplicates.get(h) ?? { count: 0, length: p.Conclusion.length }; v.count++; noteDuplicates.set(h, v); }
  const result = { status: 'PASS', capturedAt: new Date().toISOString(), analysis,
    corpus: { files: files.length, units, characters: total, pendingCharacters: remaining, nodeCharacters: payloadNodeCharacters,
      rowEnvelopeAndWhitespaceCharacters: total - payloadNodeCharacters, textChunkCharacters: textCharacters, attachmentBase64AlphabetCharacters: binaryCharacters,
      categories: [...categories.values()].sort((a, b) => b.characters - a.characters), exactLineDuplicates: duplicateStats(lines), exactParagraphDuplicates: duplicateStats(paragraphs),
      exactLiteralDuplicates: duplicateStats(literalValues) },
    opaqueIdExperiment: { fullCanonicalRowCharacters: canonicalRowCharacters, shortIdRowCharacters,
      dictionaryCharacters: JSON.stringify(registry).length, amortizedCharacters: shortIdRowCharacters + JSON.stringify(registry).length,
      distinctOpaqueBlockIds: registry.length, hostReferenceOccurrences, allRowsRoundtrip: true,
      limitation: 'Hypothetical wire representation, not supported by production. Global dictionary paid once: optimistic bound, not a packet plan or latency/agent-context proof. Source/citation SHA and literal IDs untouched.' },
    conclusions: { frontier: frontier.length, historical: frontier.filter(p => p.Kind === 'Historical').length, historicalCharacters: frontier.filter(p => p.Kind === 'Historical').reduce((s, p) => s + p.Conclusion.length, 0),
      exactDuplicateNotes: [...noteDuplicates.values()].reduce((s, x) => s + x.count - 1, 0), averageRecentReviewCharacters: average(recent.map(p => p.Conclusion.length)) },
    planner: { measuredAveragePacketCharacters: average(packetChars), remainingByVolume, olderFullProductionReplayReviewPackets: 510,
      completedReviews: completed.length, synthesisScenarios },
    native: { samples: timed.length, meanModelSeconds: average(timed.map(n => n.seconds)), meanIntercallGapSeconds: average(gaps), gaps,
      gapDetails, medianIntercallGapSeconds: [...gaps].sort((a, b) => a - b)[Math.floor(gaps.length / 2)],
      meanOutputTokens: average(timed.map(n => n.tokens?.output ?? 0)), meanReasoningTokens: average(timed.map(n => n.tokens?.reasoning ?? 0)), calls: native },
    modelStarts: 0, controlPosts: 0, sourceWrites: 0,
    limitations: ['Synthetic output lengths are workload scenarios, NOT real summaries or semantic quality checks.',
      'Attachment-data classification proves base64-shaped chunks at file-data paths, not image format or proposed permission to exclude.',
      'Exact line/paragraph duplicate character counts are separate overlapping upper bounds before reference/provenance overhead; do not add them.',
      'Older510 plan used synthetic4900-char contexts, not a prediction of future model findings;400-volume estimate may miss packing dependencies.',
      'Fewer calls do NOT imply proportional latency or preserved summary fidelity. Native timings are observational, not causal.'] };
  await fs.writeFile(path.join(output, 'speed-levers-result.json'), JSON.stringify(result, null, 2), { flag: 'wx' });
  console.log(JSON.stringify({ status: result.status, corpus: { characters: total, pending: remaining, base64AlphabetCharacters: binaryCharacters },
    conclusions: result.conclusions, planner: result.planner, native: { samples: timed.length, meanModelSeconds: result.native.meanModelSeconds, meanIntercallGapSeconds: result.native.meanIntercallGapSeconds,
      meanOutputTokens: result.native.meanOutputTokens, meanReasoningTokens: result.native.meanReasoningTokens }, modelStarts: 0, sourceWrites: 0 }));
})().catch(e => { console.error(e); process.exitCode = 1; });
