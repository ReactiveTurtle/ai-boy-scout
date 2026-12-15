// Offline paired audit ONLY. Does not submit prompts, repair output or contact live analysis7.
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const { createHash } = require('node:crypto');
const digest = text => createHash('sha256').update(text).digest('hex').toUpperCase();
const identifiers = text => [...new Set(text.match(/\bses_[A-Za-z0-9]+\b|\bmsg_[A-Za-z0-9_]+\b|\b[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\b|\b[A-Fa-f0-9]{64}\b/g) ?? [])];
(async () => {
  assert.ok(process.env.BOY_SCOUT_VERIFY_SESSION, 'Use invoke-verify.ps1.');
  const [directory, mode] = process.argv.slice(2); const root = path.resolve(directory);
  const read = async file => JSON.parse(await fs.readFile(path.join(root, file), 'utf8'));
  if (mode === '--source-anchors') {
    // Read only the exact model inputs, not an expanded corpus or post-answer external evidence.
    const anchors = { 1: ['Нужны доработки', 'повторный ON', '565312c19b7da0f91a17fe9efb47c62fc581ac3c'],
      2: ['requiresApproval', 'ProcessRefreshed', '6289518E2389ACA7FB8F4EB0BB6D18AA0CD806D132C581CCFE95048F8505A04D'],
      58: ['27 passed', 'до коммита', 'Закоммитить как есть'],
      154: ['20 blobs', '3e5a3af0f117', '851dda1ef578', 'PASS_SCOPE', 'exitCode'],
      169: ['/artifacts/872/content', '5F4439E86A078A44B4BAFAB1C92A6EB90FF334FDB76D80660E0AE90F55FBA1CE'],
      407: ['Подтверждаю', 'Expected a valid JSON body', 'MODULE_NOT_FOUND', '823f5254a189', '61D34516DDE9A0DE83701E4BB5EB4BD607DAC4F74376567ED1563BFCFB23B0C9'],
      418: ['Этап не допускает системное ожидание', 'waitForFeedbackIds', 'NotStarted', 'A8E0F224F239B91C7B2B1C6E659124671BF4139F4E3F20BFD88EC9EC1F0A52EE'],
      515: ['PARTIAL', '100–150 RUB', '401', '17', 'RUB', 'node --check'] };
    const excerpts = []; const summary = [];
    for (const [id, terms] of Object.entries(anchors)) {
      const packet = await read(`input-${id}.json`), findings = [];
      for (const term of terms) {
        const hit = packet.content.evidence.find(e => e.text.includes(term));
        findings.push({ term, found: Boolean(hit) });
        if (hit) {
          const start = hit.text.indexOf(term);
          excerpts.push(`## Packet ${id}: ${term}\n\nSource: ${JSON.stringify(hit.source)}\n\n${hit.text.slice(Math.max(0, start - 500), Math.min(hit.text.length, start + term.length + 1000))}\n`);
        }
      }
      summary.push({ jobId: Number(id), findings });
    }
    await fs.writeFile(path.join(root, 'source-review-anchors.json'), JSON.stringify(summary, null, 2), { flag: 'wx' });
    await fs.writeFile(path.join(root, 'source-review-excerpts.md'), excerpts.join('\n'), { flag: 'wx' });
    console.log(JSON.stringify({ summary, limitation: 'Literal source anchors aid manual review, not proof of complete semantic equivalence.' })); return;
  }
  assert.equal(mode, undefined);
  const manifest = await read('manifest.json'); const benchmark = await read('benchmark-result.json');
  assert.equal(benchmark.status, 'COMPLETED_REQUIRES_QUALITY_REVIEW');
  assert.equal(benchmark.callsReserved, 16); assert.equal(benchmark.completed, 16);
  assert.equal(benchmark.retriesByHarness, 0); assert.equal(benchmark.liveAnalysisWrites, 0);
  assert.equal((await read('cleanup.json')).ownSessionsInactive, true);
  const pairs = []; const review = [];
  for (const item of manifest.items) {
    const inputText = await fs.readFile(path.join(root, item.file), 'utf8'), input = JSON.parse(inputText);
    assert.equal(digest(inputText), item.sha256); assert.equal(Buffer.byteLength(inputText), item.inputBytes);
    const sides = [];
    for (const phase of ['serial', 'parallel']) {
      const prefix = `${phase}-${item.jobId}`; const result = await read(prefix + '-result.json');
      const messages = (await read(prefix + '-messages.json')).data;
      const users = messages.filter(m => m.type === 'user'), assistants = messages.filter(m => m.type === 'assistant');
      assert.equal(users.length, 1); assert.equal(users[0].text, inputText); assert.equal(assistants.length, 1);
      const answer = assistants[0]; assert.deepEqual(answer.model, { providerID: 'openai', id: 'gpt-6.1-sol', variant: 'high' });
      assert.equal(answer.error, undefined); assert.equal(answer.retry, undefined); assert.equal(answer.finish, 'stop');
      assert.equal(answer.content.filter(p => p.type === 'tool').length, 0);
      assert.equal(messages.filter(m => m.type === 'compaction').length, 0);
      const raw = await fs.readFile(path.join(root, prefix + '-answer.txt'), 'utf8'); assert.equal(digest(raw), result.answerSha256);
      const parsed = JSON.parse(raw); assert.deepEqual(Object.keys(parsed).sort(), ['blockedReason', 'conclusion']);
      assert.equal(typeof parsed.conclusion, 'string');
      // Oversize/blocked outputs remain data, NOT an automatic repair/retry or a false successful quality gate.
      const unknownIdentifiers = identifiers(parsed.conclusion).filter(id => !inputText.includes(id));
      const citedSources = input.content.evidence.filter(e => parsed.conclusion.includes(e.source.path)).map(e => e.source.path);
      const side = { phase, milliseconds: result.milliseconds, nativeMilliseconds: result.nativeMilliseconds,
        conclusionCharacters: parsed.conclusion.length, validLength: parsed.conclusion.length <= 8000,
        blockedReason: parsed.blockedReason, validation: result.validation, tokens: result.tokens, cost: result.cost,
        identifiers: identifiers(parsed.conclusion), unknownIdentifiers, citedSources };
      sides.push(side);
      review.push(`## Packet ${item.jobId} / ${phase}\n\n${parsed.conclusion}\n\nBlockedReason: ${JSON.stringify(parsed.blockedReason)}\n`);
    }
    pairs.push({ jobId: item.jobId, sameNativeInputBytes: true, evidenceCharacters: item.evidenceCharacters, sides,
      identifierIntersection: sides[0].identifiers.filter(id => sides[1].identifiers.includes(id)),
      serialOnlyIdentifiers: sides[0].identifiers.filter(id => !sides[1].identifiers.includes(id)),
      parallelOnlyIdentifiers: sides[1].identifiers.filter(id => !sides[0].identifiers.includes(id)) });
  }
  const serial = await read('serial-summary.json'), parallel = await read('parallel-summary.json');
  assert.equal(serial.maximumInFlight, 1); assert.equal(parallel.maximumInFlight, 4);
  const totals = phase => pairs.reduce((total, pair) => {
    const side = pair.sides.find(side => side.phase === phase);
    total.nativeMilliseconds += side.nativeMilliseconds; total.input += side.tokens?.input ?? 0;
    total.output += side.tokens?.output ?? 0; total.reasoning += side.tokens?.reasoning ?? 0;
    total.cacheRead += side.tokens?.cache?.read ?? 0; total.cacheWrite += side.tokens?.cache?.write ?? 0;
    total.invalidLength += Number(!side.validLength); total.blocked += Number(side.blockedReason !== null);
    total.unknownIdentifiers += side.unknownIdentifiers.length; return total;
  }, { nativeMilliseconds: 0, input: 0, output: 0, reasoning: 0, cacheRead: 0, cacheWrite: 0, invalidLength: 0, blocked: 0, unknownIdentifiers: 0 });
  const result = { status: 'MECHANICAL_AUDIT_PASS_SEMANTIC_REVIEW_REQUIRED', serial, parallel,
    observedWallRatio: serial.milliseconds / parallel.milliseconds, serialTotals: totals('serial'), parallelTotals: totals('parallel'), pairs,
    limitation: 'Identifier/source matching and valid JSON do NOT prove semantic equivalence or full-corpus quality. Serial-first/cache/load/stochastic-output confounds remain.' };
  await fs.writeFile(path.join(root, 'paired-audit.json'), JSON.stringify(result, null, 2), { flag: 'wx' });
  await fs.writeFile(path.join(root, 'paired-conclusions.md'), review.join('\n'), { flag: 'wx' });
  console.log(JSON.stringify({ ...result, pairs: pairs.map(p => ({ jobId: p.jobId, sides: p.sides.map(s => ({ ...s, identifiers: undefined })) })) }));
})().catch(error => { console.error(error); process.exitCode = 1; });
