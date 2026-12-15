// OBSERVATION ONLY: visible Chrome + GETs against an already user-started real analysis. No fixture/model adapter or writes.
const fs = require('node:fs/promises');
const path = require('node:path');
const crypto = require('node:crypto');
const { chromium } = require(process.env.TODOGRAPH_PLAYWRIGHT ?? path.join(process.env.USERPROFILE, '.config/opencode/node_modules/playwright'));

(async () => {
  if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
  const [taskUrl, idText, output] = process.argv.slice(2), id = Number(idText), url = new URL(taskUrl);
  if (url.hostname !== '127.0.0.1' || !Number.isSafeInteger(id) || !output) throw new Error('watch-real-analysis.cjs <loopback task-url> <existing analysis-id> <new output-directory>');
  await fs.mkdir(output, { recursive: true });
  const api = url.origin + '/api' + url.pathname + '/analyses', snapshots = [], notes = new Map(), native = new Map(), writes = [], errors = [];
  let cursor = null, cursorMode = null, baselineReviews = null, page, previous = '', reason = 'observation-window-ended';
  const started = Date.now();
  async function get(target) {
    const r = await fetch(target, { cache: 'no-store', signal: AbortSignal.timeout(20000) });
    if (!r.ok) throw new Error(`GET ${target}: ${r.status}`); return r.json();
  }
  const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  try {
    const context = await browser.newContext({ viewport: null }); page = await context.newPage();
    page.on('pageerror', error => errors.push(error.message));
    await page.route('**/api/**', route => {
      if (!['GET', 'HEAD'].includes(route.request().method())) { writes.push({ method: route.request().method(), url: route.request().url() }); return route.abort(); }
      return route.continue();
    });
    await page.goto(taskUrl); await page.getByRole('tab', { name: 'Анализ', exact: true }).click();
    await page.locator('app-task-analysis').getByRole('heading', { name: `Анализ #${id}`, exact: true }).waitFor({ timeout: 20000 });
    await page.locator('app-task-analysis .detail-heading').scrollIntoViewIfNeeded();
    await page.screenshot({ path: path.join(output, 'real-analysis-start.png') });
    do {
      const detail = await get(`${api}/${id}`);
      const completionOrder = detail.analysis.executionVersion === 2;
      if (cursorMode !== completionOrder) { cursor = null; notes.clear(); cursorMode = completionOrder; }
      let after = cursor;
      do {
        const query = completionOrder ? '?afterCompletion=' + (after ?? 0) : after == null ? '' : '?after=' + after;
        const packet = await get(`${api}/${id}/notes${query}`);
        for (const note of packet.items) { notes.set(note.id, note); cursor = Math.max(cursor ?? 0, completionOrder ? note.completionSequence : note.id); }
        const next = completionOrder ? packet.nextCompletionCursor : packet.nextCursor;
        if (next != null && next === after) throw new Error('Notes cursor did not advance.');
        after = next;
      } while (after != null);
      const reviews = [...notes.values()].filter(note => note.kind === 'Review').sort((a, b) => (a.completionSequence ?? a.id) - (b.completionSequence ?? b.id));
      baselineReviews ??= reviews.length;
      for (const note of reviews.filter(note => !native.has(note.id) && note.chatUrl).slice(-6)) {
        const chatId = note.chatUrl.match(/\/chats\/([a-f0-9-]+)/)?.[1];
        if (!chatId) continue;
        const messages = await get(`${url.origin}/api/chats/${chatId}/messages?limit=100`);
        native.set(note.id, messages.messages.filter(message => message.type === 'assistant' && message.time?.completed).map(message => {
          const text = (message.content ?? []).filter(part => part.type === 'text').map(part => part.text).join('');
          let conclusionCharacters = null, parseError = false;
          try { conclusionCharacters = JSON.parse(text).conclusion?.length ?? null; } catch { parseError = true; }
          return { id: message.id, durationSeconds: (message.time.completed - message.time.created) / 1000,
            created: message.time.created, completed: message.time.completed, finish: message.finish,
            inputTokens: message.tokens?.input, cachedInputTokens: message.tokens?.cache?.read, outputTokens: message.tokens?.output,
            reasoningTokens: message.tokens?.reasoning, conclusionCharacters, exceedsHostLimit: conclusionCharacters > 8000, parseError };
        }));
      }
      const progress = detail.progress;
      const snapshot = { at: new Date().toISOString(), id, status: detail.analysis.status, revision: detail.analysis.revision,
        pauseReason: detail.analysis.pauseReason, error: detail.analysis.error, projectionVersion: detail.analysis.projectionVersion,
        executionVersion: detail.analysis.executionVersion, activeCalls: detail.progress.activeCalls,
        activeOperations: detail.progress.activeOperations, contiguousCharacters: detail.progress.contiguousCharacters,
        freshReviews: reviews.length, historical: [...notes.values()].filter(note => note.kind === 'Historical').length,
        savedConclusions: progress.savedConclusions, processedCharacters: progress.processedCharacters, knownCharacters: progress.knownCharacters,
        processedFiles: progress.processedFiles, totalFiles: progress.totalFiles, budgetPasses: progress.budgetPasses,
        currentFileId: progress.currentFileId, currentFile: detail.files.find(file => file.fileId === progress.currentFileId)?.path,
        estimate: progress.estimate,
        latestNotes: reviews.slice(-2).map(note => ({ id: note.id, characters: note.conclusion.length, blockedReason: note.blockedReason,
          sha256: crypto.createHash('sha256').update(note.conclusion).digest('hex'), heading: note.conclusion.split('\n').find(line => line.startsWith('#')) })) };
      snapshots.push(snapshot);
      const state = JSON.stringify([snapshot.status, snapshot.revision, snapshot.processedCharacters]);
      if (state !== previous) { previous = state; console.log(JSON.stringify(snapshot)); }
      await fs.writeFile(path.join(output, 'real-analysis-observation.json'), JSON.stringify({ taskUrl, id, startedAt: new Date(started).toISOString(), snapshots,
        nativeResponses: [...native].map(([noteId, responses]) => ({ noteId, responses })), writes, errors, reason, liveModelStartedByObserver: false }, null, 2));
      if (['Paused', 'Partial', 'Completed', 'Failed'].includes(snapshot.status)) { reason = 'real-analysis-' + snapshot.status.toLowerCase(); break; }
      if (reviews.length >= baselineReviews + 5 && Date.now() - started >= 120000) { reason = 'five-new-real-review-notes-observed'; break; }
      if (Date.now() - started > 8 * 60000) break;
      await new Promise(resolve => setTimeout(resolve, 15000)); // User-requested live monitoring, not polling a background tool job.
    } while (true);
    await page.locator('app-task-analysis .detail-heading').scrollIntoViewIfNeeded();
    await page.screenshot({ path: path.join(output, 'real-analysis-end.png') });
    await fs.writeFile(path.join(output, 'real-analysis-observation.json'), JSON.stringify({ taskUrl, id, startedAt: new Date(started).toISOString(), snapshots,
      nativeResponses: [...native].map(([noteId, responses]) => ({ noteId, responses })), writes, errors, reason, liveModelStartedByObserver: false }, null, 2));
    console.log(JSON.stringify({ observedRealAnalysis: id, reason, last: snapshots.at(-1), writes: writes.length, browserErrors: errors }));
  } catch (error) {
    if (page) await page.screenshot({ path: path.join(output, 'real-observation-error.png') }); throw error;
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
