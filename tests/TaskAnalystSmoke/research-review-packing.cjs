// Offline parameterized mirror of shared-packet grouping, calibrated against the saved production replay.
// Research only: read-only DB/cache; no model, source writes, or supported new wire representation.
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const crypto = require('node:crypto');
const { DatabaseSync } = require('node:sqlite');
(async () => {
  if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
  const [output, exportFlag] = process.argv.slice(2); assert.ok(output);
  assert.ok(exportFlag == null || exportFlag === '--export-prototype-plan');
  let exportedPlan;
  const cache = path.join(process.env.LOCALAPPDATA, 'todo-graph-v2', 'analysis-projections', '7');
  const db = new DatabaseSync(path.join(process.env.LOCALAPPDATA, 'todo-graph-v2', 'todo-graph.db'), { readOnly: true });
  let metadata;
  try { metadata = new Map(db.prepare('SELECT FileId, SnapshotId, Path, Sha256, ProjectionSha256 FROM task_analysis_files WHERE AnalysisId=7').all().map(f => [f.FileId, f])); } finally { db.close(); }
  const entries = (await fs.readdir(cache)).map(name => ({ name, match: /^v3-(\d+)-([A-F0-9]{64})\.jsonl$/.exec(name) })).filter(x => x.match).sort((a, b) => Number(a.match[1]) - Number(b.match[1]));
  const source = [];
  for (const entry of entries) {
    const text = await fs.readFile(path.join(cache, entry.name), 'utf8'); let offset = 0;
    const units = text.split('\n').filter(Boolean).map(line => { const row = JSON.parse(line), start = offset; offset += line.length + 1;
      return { start, end: offset, origin: row.kind === 'block' && row.node?.[0] === 'shared-ref' ? row.node[2] : null }; });
    const id = Number(entry.match[1]), file = metadata.get(id), projectionHash = crypto.createHash('sha256').update(text).digest('hex').toUpperCase();
    assert.equal(file.Sha256, entry.match[2]); assert.equal(file.ProjectionSha256, projectionHash);
    source.push({ id, snapshotId: file.SnapshotId, path: file.Path, cacheName: entry.name, text, units, length: text.length, sourceHash: entry.match[2], projectionHash });
  }
  assert.equal(source.length, 832); assert.equal(source.reduce((s, f) => s + f.length, 0), 39602293);
  const simulate = (cap, contextCap, noteLength, maxFiles = 16) => {
    const files = source.map(f => ({ ...f, through: 0, cursor: 0 })), byId = new Map(files.map(f => [f.id, f])), coverage = new Map();
    const previousByFile = new Map(), jobs = [], depth = new Map(), canonicalDepth = new Map();
    let calls = 0, maxContext = 0, totalContext = 0, maxData = 0, totalData = 0, units = 0, smallPackets = 0;
    while (files.some(f => f.through < f.length)) {
      const sorted = files.filter(f => f.through < f.length).sort((a, b) => Math.ceil(a.through / cap) - Math.ceil(b.through / cap) ||
        (a.path === 'todograph.json' ? 0 : a.path.endsWith('/transcript.json') ? 1 : 2) - (b.path === 'todograph.json' ? 0 : b.path.endsWith('/transcript.json') ? 1 : 2) || a.id - b.id);
      const parts = [], contexts = new Map(); let data = 0, contextCharacters = 0;
      for (const file of sorted) {
        const offset = file.through; let end = offset, cursor = file.cursor;
        while (cursor < file.units.length) {
          const unit = file.units[cursor]; if (data + unit.end - offset > cap) break;
          let required;
          if (unit.origin) {
            const o = unit.origin, canonical = byId.get(o.fileId); assert.equal(canonical.sourceHash, o.sourceSha256);
            assert.ok(o.fileId < file.id && o.offset >= 0 && o.end > o.offset && o.end <= canonical.length);
            const covers = slice => slice.fileId === o.fileId && slice.offset <= o.offset && slice.end >= o.end;
            if (!parts.some(covers)) {
              required = (coverage.get(o.fileId) ?? []).find(n => covers(n.slice));
              if (!required) break;
              if (!contexts.has(required.id) && contextCharacters + required.length > contextCap) break;
            }
          }
          if (required && !contexts.has(required.id)) { contexts.set(required.id, required); contextCharacters += required.length; }
          end = unit.end; cursor++;
        }
        if (end === offset) continue;
        parts.push({ fileId: file.id, offset, end, nextCursor: cursor }); data += end - offset;
        if (cap - data < 2 || parts.length === maxFiles) break;
      }
      assert.ok(parts.length, 'No dependency deadlock.'); calls++;
      const dependencies = [...new Set([...contexts.keys(), ...parts.map(p => previousByFile.get(p.fileId)).filter(Boolean)])];
      assert.ok(dependencies.every(id => id < calls));
      depth.set(calls, 1 + Math.max(0, ...dependencies.map(id => depth.get(id))));
      canonicalDepth.set(calls, 1 + Math.max(0, ...[...contexts.keys()].map(id => canonicalDepth.get(id))));
      jobs.push({ id: calls, dependencies, canonicalDependencies: [...contexts.keys()], ranges: parts.map(p => ({ fileId: p.fileId, offset: p.offset, end: p.end })) });
      const length = noteLength === 'production-fixture' ? `OFFLINE_SIMULATED_COVERAGE_${calls}: not model findings; dependency-cost fixture.\n`.length + 4900 : noteLength;
      for (const slice of parts) {
        const file = byId.get(slice.fileId); assert.equal(file.through, slice.offset);
        units += slice.nextCursor - file.cursor; file.through = slice.end; file.cursor = slice.nextCursor;
        const list = coverage.get(file.id) ?? []; list.push({ id: calls, slice, length }); coverage.set(file.id, list);
        previousByFile.set(file.id, calls);
      }
      maxContext = Math.max(maxContext, contextCharacters); totalContext += contextCharacters; maxData = Math.max(maxData, data); totalData += data;
      if (data < cap / 2) smallPackets++;
    }
    assert.equal(units, source.reduce((s, f) => s + f.units.length, 0)); assert.equal(totalData, 39602293);
    const schedule = (slots, dependencyKey = 'dependencies') => {
      const finished = new Set(); let time = 0;
      while (finished.size < jobs.length) {
        const available = jobs.filter(j => !finished.has(j.id) && j[dependencyKey].every(id => finished.has(id))).slice(0, slots);
        assert.ok(available.length); for (const j of available) finished.add(j.id); time++;
      }
      return time;
    };
    if (cap === 96000 && contextCap === 24000 && noteLength === 7230 && maxFiles === 16) exportedPlan = {
      format: 'isolated-range-prototype-v1', sourceAnalysisId: 7, packetCharacters: cap, contextCharacters: contextCap, syntheticConclusionCharacters: noteLength,
      files: source.map(f => ({ id: f.id, snapshotId: f.snapshotId, path: f.path, sourceSha256: f.sourceHash, projectionSha256: f.projectionHash,
        characters: f.length, projectionFile: 'projections/' + f.cacheName })),
      jobs: jobs.map(j => ({ id: j.id, dependencies: j.canonicalDependencies, ranges: j.ranges })) };
    return { cap, contextCap, maxFiles, syntheticNoteLength: noteLength, calls, units, totalData, totalContext, maxContext, maxData, smallPackets,
      unlimitedParallelCriticalPath: Math.max(...depth.values()), equalDurationSchedule: { slots1: schedule(1), slots2: schedule(2), slots4: schedule(4) },
      hypotheticalRangeReceipts: { criticalPath: Math.max(...canonicalDepth.values()), slots2: schedule(2, 'canonicalDependencies'),
        slots4: schedule(4, 'canonicalDependencies'), slots8: schedule(8, 'canonicalDependencies'),
        limitation: 'Drops current contiguous-per-file commit dependency, NOT canonical context dependencies. Requires NEW durable range receipts, complete dispatch prerequisites and consumer verification; not runnable in current host.' } };
  };
  // Actual pinned FileId/path/SHA metadata, not an assumed export order. Baseline detects divergence from the production replay.
  const baseline = simulate(96000, 24000, 'production-fixture');
  assert.equal(baseline.calls, 510, 'Mirror must match prior actual production planner510 calls, otherwise do NOT use its forecasts.');
  const results = [baseline];
  for (const chars of [96000, 144000, 192000]) for (const context of [24000, 48000]) results.push(simulate(chars, context, 7230));
  for (const maxFiles of [32, 64]) results.push(simulate(96000, 24000, 7230, maxFiles));
  await fs.mkdir(output, { recursive: true });
  const result = { status: 'PASS', baselineCalibration: 'Matches510 saved .NET production calls with the same fixture note lengths.', results,
    modelCalls: 0, sourceWrites: 0, limitation: 'No model/token-budget/latency/quality proof. New caps are RESEARCH ONLY. Synthetic canonical notes simulate length, not meaning. ALL units covered once in each scenario. Parallel schedules use equal-duration jobs and canonical+per-file dependencies only; NOT real throughput/provider/lease/budget feasibility.' };
  await fs.writeFile(path.join(output, 'review-packing-result.json'), JSON.stringify(result, null, 2), { flag: 'wx' }); console.log(JSON.stringify(result));
  if (exportFlag) {
    assert.ok(exportedPlan); await fs.mkdir(path.join(output, 'projections'), { recursive: true });
    for (const file of exportedPlan.files) await fs.copyFile(path.join(cache, path.basename(file.projectionFile)), path.join(output, file.projectionFile), require('node:fs').constants.COPYFILE_EXCL);
    await fs.writeFile(path.join(output, 'range-prototype-plan.json'), JSON.stringify(exportedPlan), { flag: 'wx' });
    console.log(JSON.stringify({ exportedPrototypePlan: path.join(output, 'range-prototype-plan.json'), files: exportedPlan.files.length, jobs: exportedPlan.jobs.length,
      sourceWrites: 0, modelCalls: 0, limitation: 'Private projection copies/synthetic context-length plan for an isolated controlled prototype, not a production upgrade.' }));
  }
})().catch(e => { console.error(e); process.exitCode = 1; });
