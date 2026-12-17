import { Plugin } from '@opencode/plugin/tui';
import { watch } from 'node:fs';
import { readFile, writeFile } from 'node:fs/promises';
import { join } from 'node:path';

// Test-only adapter for an explicitly launched, visible real CLI. It drives public
// UI commands and records the actual rendered frame, not provider/session files.
export default Plugin.define({ id: 'wishes-tui-proof', setup(ctx) {
  const root = process.env.BOY_SCOUT_WISHES_TUI_PROOF;
  if (!root) return;
  let text = '', styles = [], geometry, frameWaiter, lastId, busy = false, disposed = false;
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
    fullscreen: 'fullscreen', close: 'close', filter: 'filter', retry: 'retry-session' };
  const read = async () => {
    if (busy || disposed) return;
    busy = true;
    try {
      const request = JSON.parse(await readFile(join(root, 'request.json'), 'utf8'));
      if (request.id === lastId) return;
      if (typeof request.id !== 'string' || (!['snapshot','return','home'].includes(request.action) && !commands[request.action])) throw new Error('Unsupported test UI action');
      lastId = request.id;
      if (request.action === 'return') {
        const client = JSON.parse(await readFile(join(root, 'client.json'), 'utf8'));
        if (!ctx.ui.tabs.focus(client.session)) ctx.ui.router.navigate({ type: 'session', sessionID: client.session });
      } else if (request.action === 'home') ctx.ui.router.navigate({ type: 'home' });
      else if (request.action !== 'snapshot') ctx.keymap.dispatch(`boy-scout-wishes.${commands[request.action]}`);
      await frame();
      const result = { id: request.id, text, styles, geometry,
        theme: { info: ctx.theme.text.feedback.info.base.toInts(), warning: ctx.theme.text.feedback.warning.base.toInts(), muted: ctx.theme.text.muted.toInts() },
        route: ctx.ui.router.current(), panel: ctx.ui.panel.current(),
        commands: ctx.keymap.commands().filter(item => item.id?.startsWith('boy-scout-wishes.')).map(item => ({ id: item.id, title: item.title })) };
      if (!disposed) await writeFile(join(root, 'response.json'), JSON.stringify(result));
    } catch (error) {
      if (!disposed) await writeFile(join(root, 'driver-error.txt'), error.message);
    } finally { busy = false; }
  };
  const watcher = watch(root, (event, name) => { if (name === 'request.json') void read(); });
  return () => { disposed = true; watcher.close(); ctx.renderer.removePostProcessFn(record); frameWaiter?.(); };
} });
