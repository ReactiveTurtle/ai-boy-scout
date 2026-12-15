// Explicitly user-authorized ONE real #7 resume, followed by GET-only live observation. Never a fixture.
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const crypto = require('node:crypto');
const { chromium } = require(process.env.TODOGRAPH_PLAYWRIGHT ?? path.join(process.env.USERPROFILE, '.config/opencode/node_modules/playwright'));

(async () => {
  if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
  const [taskUrl, output, authorization] = process.argv.slice(2);
  assert.ok(['--authorized-resume-once', '--observe-only'].includes(authorization));
  const isResume = authorization === '--authorized-resume-once';
  const url = new URL(taskUrl); assert.equal(url.origin, 'http://127.0.0.1:5207');
  assert.equal(url.pathname, '/projects/37db93da-0111-4b8f-ba22-db7b003d91bb/tasks/d32863e9-6c0b-4d0e-a73d-8240569cfdaf');
  const api = url.origin + '/api' + url.pathname + '/analyses/7';
  const hash = text => crypto.createHash('sha256').update(text).digest('hex').toUpperCase();
  const expectedOriginalSha = '83E611AE27058329E0BF0D8407B6ED6827179F0485584B726E59B0B7C3F8E2E9';
  async function get(target) {
    const r = await fetch(target.startsWith('/') ? url.origin + target : target, { cache: 'no-store', signal: AbortSignal.timeout(20000) });
    if (!r.ok) throw new Error(`GET ${target}: ${r.status}`); return r.json();
  }
  async function notes() {
    const all = []; let after = null;
    do { const p = await get(api + '/notes' + (after == null ? '' : '?after=' + after)); all.push(...p.items); after = p.nextCursor; } while (after != null);
    return all;
  }
  const before = await get(api), oldNotes = await notes();
  if (isResume) { assert.equal(before.analysis.status, 'Paused'); assert.equal(before.analysis.revision, 9); }
  assert.equal(before.analysis.projectionVersion, 3);
  assert.equal(before.analysis.snapshotId, '176e5046-ed7a-49a6-876c-8bb2e486b9ff'); assert.equal(before.continuationId, null);
  assert.equal(before.progress.passLimit, 100); assert.equal(before.progress.minuteLimit, 30);
  if (isResume) { assert.equal(before.progress.savedConclusions, 199); assert.equal(before.progress.processedCharacters, 191940); }
  const binding = JSON.parse(await fs.readFile('artifacts/task-analysis-output-repair-installed-20261119/packet543-bindings.json', 'utf8'));
  const oldChatMessages = `/api/chats/${binding.ChatId}/messages?limit=100`;
  const nativeBefore = await get(oldChatMessages);
  const firstObservation = isResume ? null : JSON.parse(await fs.readFile('artifacts/task-analysis-real-output-repair/20261119-01/before-resume.json', 'utf8'));
  const oldIds = firstObservation?.oldPacketMessageIds ?? nativeBefore.messages.map(m => m.id);
  const baselineNotes = oldNotes.filter(n => n.id < 543);
  const baselineIds = new Set(baselineNotes.map(n => n.id));
  await fs.mkdir(output, { recursive: true });
  await fs.writeFile(path.join(output, 'before-resume.json'), JSON.stringify({ at: new Date().toISOString(), before,
    oldNotesSha256: hash(JSON.stringify(baselineNotes)), oldPacketMessageIds: oldIds }, null, 2), { flag: 'wx' });
  const snapshots = [], chats = new Map(), originals = new Map(), writes = [], errors = [], blockedWrites = [];
  let page, resumeSent = false, reason = 'observation-window-ended'; const started = Date.now();
  const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  async function save() {
    await fs.writeFile(path.join(output, 'real-output-repair-observation.json'), JSON.stringify({ taskUrl, analysisId: 7,
      startedAt: new Date(started).toISOString(), reason, userAuthorizedSingleResume: isResume, writes, blockedWrites, errors, snapshots,
      nativeChats: [...chats.values()], originals: [...originals.values()], fixture: false }, null, 2));
  }
  async function native(chatUrl, label) {
    const id = chatUrl?.match(/\/chats\/([a-f0-9-]+)/)?.[1]; if (!id) return;
    const prior = chats.get(id); if (prior?.responses.length) return;
    const d = await get(`/api/chats/${id}/messages?limit=100`);
    const requests = d.messages.filter(m => m.type === 'user').map(m => {
      const text = m.text ?? (m.content ?? []).filter(p => p.type === 'text').map(p => p.text).join('');
      let packet;
      try { packet = JSON.parse(text); } catch { }
      return { id: m.id, textCharacters: text.length, inputBytes: Buffer.byteLength(text), mode: packet?.mode,
        representation: packet?.representation, originalAnswerSha256: packet?.originalAnswerSha256,
        sourceBindings: packet?.sourceBindings?.length, originalConclusionCharacters: packet?.originalAnswer?.conclusion?.length,
        hasEvidenceContent: packet ? Object.hasOwn(packet, 'content') || Object.hasOwn(packet, 'evidence') : null };
    });
    const responses = d.messages.filter(m => m.type === 'assistant' && m.time?.completed).map(m => {
      const text = (m.content ?? []).filter(p => p.type === 'text').map(p => p.text).join(''); let parsed;
      try { parsed = JSON.parse(text); } catch { }
      return { id: m.id, finish: m.finish, created: m.time.created, completed: m.time.completed,
        durationSeconds: (m.time.completed - m.time.created) / 1000, model: m.model, tokens: m.tokens,
        conclusionCharacters: parsed?.conclusion?.length, blockedReason: parsed?.blockedReason, validJson: !!parsed, textSha256: hash(text) };
    });
    chats.set(id, { chatId: id, label, requests, responses });
  }
  try {
    const context = await browser.newContext({ viewport: null }); page = await context.newPage(); page.setDefaultTimeout(20000);
    page.on('pageerror', e => errors.push(e.message));
    await page.route('**/api/**', async route => {
      const request = route.request();
      if (['GET', 'HEAD'].includes(request.method())) return route.continue();
      if (isResume && !resumeSent && request.method() === 'POST' && request.url() === api + '/resume' && request.postDataJSON()?.expectedRevision === 9) {
        resumeSent = true; writes.push({ at: new Date().toISOString(), method: request.method(), url: request.url(), body: request.postDataJSON() });
        await save(); return route.continue();
      }
      blockedWrites.push({ method: request.method(), url: request.url() }); return route.abort();
    });
    await page.goto(taskUrl); await page.getByRole('tab', { name: 'Анализ', exact: true }).click();
    const pane = page.locator('app-task-analysis');
    await pane.getByRole('heading', { name: 'Анализ #7', exact: true }).waitFor();
    if (isResume) {
      const accepted = page.waitForResponse(r => r.url() === api + '/resume' && r.request().method() === 'POST');
      await pane.getByRole('button', { name: 'Продолжить накопительный разбор', exact: true }).click();
      assert.equal((await accepted).status(), 202, 'Single real resume accepted; never retry automatically.');
    }
    await pane.locator('.detail-heading').scrollIntoViewIfNeeded();
    await page.screenshot({ path: path.join(output, 'real-resumed.png') });
    do {
      const detail = await get(api), all = await notes(), fresh = all.filter(n => !baselineIds.has(n.id));
      const p = detail.progress;
      if (p.outputRepair?.chatUrl) await native(p.outputRepair.chatUrl, 'active-output-repair');
      for (const note of fresh) {
        if (note.chatUrl) await native(note.chatUrl, `review-${note.id}`);
        if (note.outputRepair) {
          if (note.outputRepair.chatUrl) await native(note.outputRepair.chatUrl, `output-repair-${note.id}`);
          if (!originals.has(note.id)) {
            const original = await get(note.outputRepair.originalAnswerUrl);
            assert.equal(hash(original.answer), original.sha256); assert.equal(original.sha256, note.outputRepair.originalAnswerSha256);
            if (note.id === 543) {
              assert.equal(original.sha256, expectedOriginalSha); assert.equal(JSON.parse(original.answer).conclusion.length, 8460);
              const originalChatId = note.chatUrl.match(/\/chats\/([a-f0-9-]+)/)[1];
              assert.ok(chats.get(originalChatId).responses.some(r => r.textSha256 === original.sha256), 'Stored original matches real native HTTP response bytes.');
            }
            originals.set(note.id, { passId: note.id, originalSha256: original.sha256, originalCharacters: JSON.parse(original.answer).conclusion.length,
              compactCharacters: note.conclusion.length, attempt: original.attempt });
            await fs.writeFile(path.join(output, `pass-${note.id}-original.json`), JSON.stringify(original, null, 2));
            await fs.writeFile(path.join(output, `pass-${note.id}-compact.md`), note.conclusion);
          }
        }
      }
      const snapshot = { at: new Date().toISOString(), status: detail.analysis.status, revision: detail.analysis.revision,
        pauseReason: detail.analysis.pauseReason, error: detail.analysis.error, phase: p.phase, outputRepair: p.outputRepair,
        processedCharacters: p.processedCharacters, knownCharacters: p.knownCharacters, processedFiles: p.processedFiles, totalFiles: p.totalFiles,
        savedConclusions: p.savedConclusions, budgetPasses: p.budgetPasses, estimate: p.estimate,
        newReviews: fresh.filter(n => n.kind === 'Review').length, newNotes: fresh.map(n => ({ id: n.id, kind: n.kind,
          characters: n.conclusion.length, blockedReason: n.blockedReason, outputRepair: n.outputRepair, heading: n.conclusion.split('\n').find(x => x.startsWith('#')) })) };
      const previous = snapshots.at(-1); snapshots.push(snapshot);
      if (!previous || previous.revision !== snapshot.revision || previous.phase !== snapshot.phase) console.log(JSON.stringify(snapshot));
      await save();
      if (p.phase === 'OutputRepair') { await pane.locator('.detail-heading').scrollIntoViewIfNeeded(); await page.screenshot({ path: path.join(output, 'real-output-repair.png') }); }
      if (['Paused', 'Partial', 'Completed', 'Failed'].includes(snapshot.status)) { reason = 'real-analysis-' + snapshot.status.toLowerCase(); break; }
      if (snapshot.newReviews >= 4) { reason = 'four-new-real-reviews-observed'; break; }
      if (Date.now() - started >= 8 * 60000) break;
      await new Promise(resolve => setTimeout(resolve, 15000)); // User-requested runtime observation, not background-tool polling.
    } while (true);
    const afterMessages = await get(oldChatMessages);
    assert.deepEqual(afterMessages.messages.map(m => m.id), oldIds, 'Original packet543 chat must receive NO raw reread/new attempt.');
    assert.equal(writes.length, isResume ? 1 : 0); assert.deepEqual(blockedWrites, []);
    const finalNotes = await notes();
    assert.equal(hash(JSON.stringify(finalNotes.filter(n => n.id < 543))), firstObservation?.oldNotesSha256 ?? hash(JSON.stringify(baselineNotes)), 'All prior199 notes unchanged.');
    for (const note of finalNotes.filter(n => !baselineIds.has(n.id)))
      await fs.writeFile(path.join(output, `note-${note.id}.json`), JSON.stringify(note, null, 2));
    const repaired = pane.locator('.conclusion').filter({ hasText: '#543' }).getByRole('button');
    if (await repaired.count()) await repaired.click();
    await pane.locator('.detail-heading').scrollIntoViewIfNeeded(); await page.screenshot({ path: path.join(output, 'real-analysis-end.png') });
    await save(); console.log(JSON.stringify({ reason, last: snapshots.at(-1), originals: [...originals.values()], resumeRequests: writes.length, rawPacket543MessagesUnchanged: true, errors }));
  } catch (error) {
    reason = 'observer-error'; errors.push(error.stack); await save();
    if (page) await page.screenshot({ path: path.join(output, 'observer-error.png') });
    throw error; // No pause/resume retry or application edit on an unexpected outcome.
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
