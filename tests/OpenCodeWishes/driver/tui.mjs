import { Plugin } from '@opencode/plugin/tui';
import { watch } from 'node:fs';
import { readFile, writeFile } from 'node:fs/promises';
import { join } from 'node:path';
import { pathToFileURL } from 'node:url';

// Test-only adapter for an explicitly launched, visible real CLI. It drives public
// UI commands and records the actual rendered frame, not provider/session files.
export default Plugin.define({ id: 'wishes-tui-proof', async setup(ctx) {
  const root = process.env.BOY_SCOUT_WISHES_TUI_PROOF;
  if (!root) return;
  let fixtureCleanup, fixtureOwner;
  const operationCalls = [], decisions = new Map();
  const fixture = await readFile(join(root, 'fixture.json'), 'utf8').then(JSON.parse).catch(error => {
    if (error.code === 'ENOENT') return null;
    throw error;
  });
  if (fixture) {
    const { setupQueueUi } = await import(fixture.packagePath ? pathToFileURL(join(fixture.packagePath, 'src/tui.tsx')).href : '../../../opencode/plugins/wishes/src/tui.tsx');
    const { makeOwner } = await import('../../../opencode/plugins/wishes/src/owner.mjs');
    if (fixture.mode !== 'projection') fixtureOwner = makeOwner(fixture.repositoryRoot);
    const controlled = async (method, input) => {
      const control = await readFile(join(root, 'control.json'), 'utf8').then(JSON.parse).catch(error => { if (error.code === 'ENOENT') return {}; throw error; });
      if (control[method === 'status' ? 'failStatus' : 'failDetail']) throw new Error(`Own controlled ${method} read failure; retry`);
      if (method === 'status' && control.failStatusOffset === input.offset) throw new Error('Own controlled history page failure; retry');
      await new Promise(resolve => setTimeout(resolve, Math.max(0, Math.min(5000, control[`${method}Delay`] ?? 0))));
      const snapshot = JSON.parse(await readFile(join(root, 'projection.json'), 'utf8'));
      // Only the explicit owned projection fixture uses a moving source clock.
      // It can deliberately age native evidence without waiting a real minute.
      if (fixture.freshTimestamps) {
        snapshot.status.observedAt = new Date().toISOString();
        if (snapshot.details[input.taskId]) snapshot.details[input.taskId].observedAt =
          new Date(Date.now() - (control.staleDetail ? 60000 : 0)).toISOString();
      }
      if (method === 'detail') return snapshot.details[input.taskId];
      if (method === 'answerTime') {
        if (control.failAnswer) throw new Error('Own controlled answer read failure; retry');
        return { sessionID: snapshot.details[input.taskId]?.sessionID, observedAt: new Date().toISOString(), lastAnswerAt: snapshot.answers?.[input.taskId] ?? null };
      }
      const offset = input.offset ?? 0;
      return { ...snapshot.status, tasks: snapshot.status.tasks.slice(offset, offset + 20), total: snapshot.status.tasks.length,
        nextOffset: offset + 20 < snapshot.status.tasks.length ? offset + 20 : null };
    };
    // Test only: production renderer + actual own CLI/Git/native GET owner.
    // The global production plugin is hidden in this different Git project.
    const client = new Proxy({}, { get(target, key) {
      if (key === 'rpc') return () => ({ status: async input => {
        const control = await readFile(join(root, 'control.json'), 'utf8').then(JSON.parse).catch(error => { if (error.code === 'ENOENT') return {}; throw error; });
        if (control.failStatus) throw new Error('Own controlled queue read failure; retry');
        return fixture.mode === 'projection' ? controlled('status', input) : fixtureOwner.status(input);
      }, detail: input => fixture.mode === 'projection' ? controlled('detail', input) : fixtureOwner.detail(input),
      answerTime: input => fixture.mode === 'projection' ? controlled('answerTime', input) : fixtureOwner.answerTime(input),
      ...(fixture.operations === true ? Object.fromEntries(['inspectOperation', 'resolveInterrupted'].map(method => [method, async input => {
        // Explicit owned renderer fixture only. This is NOT a host RPC validator.
        const snapshot = JSON.parse(await readFile(join(root, 'projection.json'), 'utf8'));
        const control = JSON.parse(await readFile(join(root, 'control.json'), 'utf8'));
        const proof = snapshot.operationProof;
        if (input.directory !== fixture.repositoryRoot || input.taskId !== proof.taskId || input.requestId !== proof.requestId) throw new Error('Own operation target mismatch');
        operationCalls.push({ method, input });
        await writeFile(join(root, 'operation-calls.json'), JSON.stringify(operationCalls, null, 2));
        if (method === 'inspectOperation') {
          if (control.failOperationRead) throw new Error('Own operation read failure; retry original ID');
          const decision = decisions.get(input.requestId);
          return { ...proof, canResolve: !decision, lastResolution: decision ?? null,
            transitionAllowed: !!decision, transitionBasis: decision ? 'OwnerResolution' : 'None' };
        }
        if (input.confirmed !== true || input.acceptUnknownScope !== true || !input.reason?.trim() || input.expectedRevision !== proof.revision) throw new Error('Own confirmation/revision mismatch');
        if (decisions.has(input.requestId)) throw new Error('Own duplicate resolution write');
        const resolution = { requestId: input.requestId, resolvedAt: new Date().toISOString(), warning: 'Прервано; исход неизвестен; закрыто владельцем. Историческая полнота scope не доказана.', decision: 'InterruptedUnknown', outcome: 'Unknown', historicalScopeProven: false };
        decisions.set(input.requestId, resolution);
        return control.loseWriteResponse ? { state: 'unconfirmed', resolution: null } : { state: 'confirmed', resolution };
      }])) : {}) });
      return Reflect.get(ctx.client, key);
    } });
    const context = new Proxy({}, { get(target, key) {
      if (key === 'client') return client;
      if (key === 'options') return { ...ctx.options, repositoryRoot: fixture.repositoryRoot };
      return Reflect.get(ctx, key);
    } });
    fixtureCleanup = setupQueueUi(context);
  }
  let text = '', styles = [], geometry, frameWaiter, lastId, busy = false, pendingRead = false, disposed = false;
  const record = buffer => {
    if (!frameWaiter) return;
    text = new TextDecoder().decode(buffer.getRealCharBytes(true));
    styles = buffer.getSpanLines().map(line => ({ spans: line.spans.map(span => ({ text: span.text, fg: span.fg.toInts(), bg: span.bg.toInts(), attributes: span.attributes, width: span.width })) }));
    geometry = { columns: ctx.renderer.terminalWidth, rows: ctx.renderer.terminalHeight };
    if (frameWaiter) { const resolve = frameWaiter; frameWaiter = undefined; resolve(); }
  };
  ctx.renderer.addPostProcessFn(record);
  const frame = () => new Promise(resolve => {
    const timer = setTimeout(() => { frameWaiter = undefined; resolve(); }, 1000);
    frameWaiter = () => { clearTimeout(timer); resolve(); };
    ctx.renderer.requestRender();
  });
  const commands = { open: 'open', down: 'down', up: 'up', enter: 'enter', refresh: 'refresh',
    fullscreen: 'fullscreen', close: 'close', filter: 'filter', retry: 'retry-session', next: 'next', previous: 'previous', session: 'open-session',
    inspect: 'inspect-operation', reason: 'operation-reason', resolve: 'resolve-interrupted' };
  const read = async () => {
    if (disposed) return;
    if (busy) { pendingRead = true; return; }
    pendingRead = false;
    busy = true;
    try {
      const request = await readFile(join(root, 'request.json'), 'utf8').then(JSON.parse).catch(error => { if (error.code === 'ENOENT') return null; throw error; });
      if (!request) return;
      if (request.id === lastId) return;
      if (typeof request.id !== 'string' || (!['snapshot','return','home','sidebar'].includes(request.action) && !commands[request.action])) throw new Error('Unsupported test UI action');
      lastId = request.id;
      if (request.action === 'return') {
        const client = JSON.parse(await readFile(join(root, 'client.json'), 'utf8'));
        if (!ctx.ui.tabs.focus(client.session)) ctx.ui.router.navigate({ type: 'session', sessionID: client.session });
      } else if (request.action === 'home') ctx.ui.router.navigate({ type: 'home' });
      else if (request.action === 'sidebar') ctx.keymap.dispatch('session.sidebar.toggle');
      else if (request.action !== 'snapshot') ctx.keymap.dispatch(`boy-scout-wishes.${commands[request.action]}`);
      await frame();
      const result = { id: request.id, text, styles, geometry,
        theme: { info: ctx.theme.text.feedback.info.base.toInts(), error: ctx.theme.text.feedback.error.base.toInts(), warning: ctx.theme.text.feedback.warning.base.toInts(), muted: ctx.theme.text.muted.toInts() },
        route: ctx.ui.router.current(), panel: ctx.ui.panel.current(),
        commands: ctx.keymap.commands().filter(item => item.id?.startsWith('boy-scout-wishes.')).map(item => ({ id: item.id, title: item.title })) };
      if (!disposed) await writeFile(join(root, 'response.json'), JSON.stringify(result));
    } catch (error) {
      if (!disposed) await writeFile(join(root, 'driver-error.txt'), error.message);
    } finally { busy = false; if (pendingRead && !disposed) void read(); }
  };
  const watcher = watch(root, (event, name) => { if (name === 'request.json') void read(); });
  // The initial request may predate plugin startup in a long existing session.
  // Watching only future events would lose it permanently.
  void read();
  await writeFile(join(root, 'driver-ready.json'), JSON.stringify({ ready: true }));
  return () => { disposed = true; watcher.close(); ctx.renderer.removePostProcessFn(record); frameWaiter?.(); fixtureCleanup?.(); fixtureOwner?.close(); };
} });
