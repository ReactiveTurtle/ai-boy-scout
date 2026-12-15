import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchChrome } from '../ProjectContentSmoke/chrome.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const output = resolve(process.env.COMPACT_OUTPUT ?? `artifacts/worktree-compact/installed-frame-profile-${Date.now()}`);
await mkdir(output, { recursive: true });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs')));
process.env.PROJECT_CONTENT_CHROME_MODE = 'normal';
const disableGpu = process.argv.includes('--disable-gpu');
const owned = await launchChrome(chromium, output, { disableGpu });
const result = { graphicsMode: disableGpu ? 'disable-gpu' : 'default', blockedWrites: [], errors: [], console: [], assets: [], network: [] };
let page, cdp, profiling = false, tracing = false, traceSession, traceComplete;
async function frameProbe() {
  return page.evaluate(async () => {
    let active = true; const frames = [];
    const ready = new Promise(done => { const tick = time => { if (!active) return; frames.push(time); if (frames.length === 5) done('five frames'); else requestAnimationFrame(tick); }; requestAnimationFrame(tick); });
    const outcome = await Promise.race([ready, new Promise(done => setTimeout(() => done('no five frames within 2s'), 2000))]); active = false;
    return { frames, outcome, visible: document.visibilityState, focused: document.hasFocus(), width: innerWidth, height: innerHeight };
  });
}
try {
  const context = await owned.browser.newContext({ viewport: null }); page = await context.newPage(); page.setDefaultTimeout(15000);
  const starts = new WeakMap();
  page.on('pageerror', error => result.errors.push(error.message));
  page.on('console', message => { if (['error', 'warning'].includes(message.type()) && result.console.length < 50) result.console.push({ type: message.type(), text: message.text().slice(0, 500) }); });
  page.on('request', request => {
    starts.set(request, Date.now()); const url = new URL(request.url());
    if (url.pathname.startsWith('/api/plugins/') && url.pathname.includes('/assets/')) result.assets.push({ path: url.pathname, version: url.searchParams.get('v') });
  });
  page.on('response', response => { const request = response.request(); if (result.network.length < 1000) result.network.push({ path: new URL(request.url()).pathname, status: response.status(), milliseconds: Date.now() - (starts.get(request) ?? Date.now()) }); });
  page.on('requestfailed', request => { if (result.network.length < 1000) result.network.push({ path: new URL(request.url()).pathname, error: request.failure()?.errorText, milliseconds: Date.now() - (starts.get(request) ?? Date.now()) }); });
  await page.route('**/api/**', route => {
    if (['GET', 'HEAD', 'OPTIONS'].includes(route.request().method())) return route.continue();
    result.blockedWrites.push(new URL(route.request().url()).pathname); return route.abort();
  });
  cdp = await context.newCDPSession(page); const { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  result.window = await cdp.send('Browser.getWindowBounds', { windowId });
  const browserControl = await owned.browser.newBrowserCDPSession(); result.browser = await browserControl.send('Browser.getVersion');
  const system = await browserControl.send('SystemInfo.getInfo'); result.gpu = { devices: system.gpu.devices, featureStatus: system.gpu.featureStatus };
  if (process.env.COMPACT_COMPOSITOR_TRACE) {
    traceSession = browserControl;
    traceComplete = new Promise(done => traceSession.once('Tracing.tracingComplete', done));
    await traceSession.send('Tracing.start', { categories: 'toplevel,cc,viz,ui,views,renderer.scheduler,devtools.timeline,disabled-by-default-cc.debug,disabled-by-default-viz.debug,disabled-by-default-renderer.scheduler', transferMode: 'ReturnAsStream' }); tracing = true;
  }
  const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207', projectId = process.env.COMPACT_PROJECT ?? '37db93da-0111-4b8f-ba22-db7b003d91bb';
  await page.goto(`${base}/projects/${encodeURIComponent(projectId)}`); await page.bringToFront();
  // Timer polling is diagnostic only: no clicks, readiness PASS or application
  // behavior is inferred from this wait when rAF scheduling itself is in question.
  await page.waitForFunction(() => !!document.querySelector('tg-worktree-catalog')?.shadowRoot, null, { polling: 100 });
  await page.evaluate(() => {
    const data = { startedAt: performance.now(), changes: {}, observedRoots: 0, longTasks: [] }, observed = new WeakSet(), observers = [];
    const owner = target => target.getRootNode()?.host?.localName ?? 'document';
    const walk = node => {
      const root = node.nodeType === Node.DOCUMENT_NODE ? node.documentElement : node;
      if (!root || root.nodeType !== Node.ELEMENT_NODE) return;
      if (root.shadowRoot) observe(root.shadowRoot);
      for (const child of root.children) walk(child);
    };
    const observe = root => {
      if (observed.has(root)) return; observed.add(root); data.observedRoots++;
      const observer = new MutationObserver(records => {
        for (const record of records) {
          const key = owner(record.target) + '/' + record.type + (record.attributeName ? ':' + record.attributeName : '');
          data.changes[key] = (data.changes[key] ?? 0) + 1;
          for (const added of record.addedNodes) walk(added);
        }
      }); observer.observe(root, { subtree: true, childList: true, characterData: true, attributes: true }); observers.push(observer);
      for (const node of root.querySelectorAll('*')) if (node.shadowRoot) observe(node.shadowRoot);
    };
    observe(document.documentElement);
    const longTasks = new PerformanceObserver(list => { for (const entry of list.getEntries()) if (data.longTasks.length < 100) data.longTasks.push({ at: entry.startTime, milliseconds: entry.duration }); });
    longTasks.observe({ type: 'longtask', buffered: false });
    window.__frameProfileRead = () => ({ ...data, elapsed: performance.now() - data.startedAt });
    window.__frameProfileStop = () => { for (const observer of observers) observer.disconnect(); longTasks.disconnect(); };
  });
  result.beforeFrames = await frameProbe();
  const beforeProcesses = await browserControl.send('SystemInfo.getProcessInfo');
  await cdp.send('Performance.enable');
  const before = await cdp.send('Performance.getMetrics');
  await cdp.send('Profiler.enable'); await cdp.send('Profiler.setSamplingInterval', { interval: 1000 });
  await cdp.send('Profiler.start'); profiling = true;
  await new Promise(done => setTimeout(done, 15000));
  const { profile } = await cdp.send('Profiler.stop'); profiling = false;
  const after = await cdp.send('Performance.getMetrics');
  const afterProcesses = await browserControl.send('SystemInfo.getProcessInfo');
  const processTimes = new Map(beforeProcesses.processInfo.map(p => [p.id, p.cpuTime]));
  result.processCpu = afterProcesses.processInfo.map(p => ({ id: p.id, type: p.type, cpuSeconds: p.cpuTime - (processTimes.get(p.id) ?? p.cpuTime) }));
  await writeFile(join(output, 'renderer.cpuprofile'), JSON.stringify(profile));
  const beforeMetrics = Object.fromEntries(before.metrics.map(m => [m.name, m.value]));
  result.metrics = after.metrics.map(m => ({ name: m.name, before: beforeMetrics[m.name], after: m.value, delta: m.value - (beforeMetrics[m.name] ?? 0) }));
  const nodes = new Map(profile.nodes.map(n => [n.id, n.callFrame])), functions = new Map(), scripts = new Map();
  for (let i = 0; i < (profile.samples?.length ?? 0); i++) {
    const frame = nodes.get(profile.samples[i]); if (!frame) continue;
    const ms = (profile.timeDeltas?.[i] ?? 0) / 1000, key = `${frame.url}:${frame.lineNumber}:${frame.columnNumber}:${frame.functionName}`;
    const entry = functions.get(key) ?? { function: frame.functionName, url: frame.url, line: frame.lineNumber + 1, milliseconds: 0 }; entry.milliseconds += ms; functions.set(key, entry);
    const script = frame.url || `[${frame.functionName}]`; scripts.set(script, (scripts.get(script) ?? 0) + ms);
  }
  result.cpuFunctions = [...functions.values()].sort((a, b) => b.milliseconds - a.milliseconds).slice(0, 30);
  result.cpuScripts = [...scripts].map(([url, milliseconds]) => ({ url, milliseconds })).sort((a, b) => b.milliseconds - a.milliseconds).slice(0, 20);
  result.dom = await page.evaluate(() => { const data = window.__frameProfileRead(); window.__frameProfileStop(); return { ...data, changes: Object.entries(data.changes).sort((a, b) => b[1] - a[1]), body: document.title }; });
  result.afterFrames = await frameProbe();
  try { await page.screenshot({ path: join(output, 'baseline.png'), timeout: 5000 }); result.screenshot = true; }
  catch (error) { result.screenshotError = error.message; }
} catch (error) { result.failure = error.stack; }
finally {
  if (profiling) await cdp.send('Profiler.stop').catch(() => {});
  if (tracing) {
    try {
      await traceSession.send('Tracing.end');
      const completed = await Promise.race([traceComplete, new Promise(done => setTimeout(() => done(null), 15000))]);
      if (!completed?.stream) throw new Error('Owned Chrome did not complete its diagnostic trace.');
      const chunks = []; let chunk;
      do { chunk = await traceSession.send('IO.read', { handle: completed.stream }); chunks.push(Buffer.from(chunk.data, chunk.base64Encoded ? 'base64' : 'utf8')); } while (!chunk.eof);
      await traceSession.send('IO.close', { handle: completed.stream });
      const content = Buffer.concat(chunks).toString('utf8'); await writeFile(join(output, 'compositor-trace.json'), content);
      const trace = JSON.parse(content), counts = new Map();
      const selected = trace.traceEvents.filter(e => /Occlu|Visible|Hidden|Visibility|Suspend|Throttl|Defer|Pause|BeginMainFrame|BeginFrame|DrawAndSwap|SwapBuffers|SubmitCompositorFrame|PaintHolding/i.test(e.name));
      for (const event of selected) counts.set(event.name, (counts.get(event.name) ?? 0) + 1);
      result.compositor = { eventCount: trace.traceEvents.length, counts: [...counts].sort((a, b) => b[1] - a[1]), states: selected.filter(e => /Occlu|Visible|Hidden|Visibility|Suspend|Throttl|Defer|Pause|PaintHolding/i.test(e.name)).slice(-40).map(e => ({ name: e.name, pid: e.pid, tid: e.tid, ts: e.ts, args: JSON.stringify(e.args ?? {}).slice(0, 1000) })) };
    } catch (error) { result.compositorFailure = error.message; }
  }
  await writeFile(join(output, 'result.json'), JSON.stringify(result, null, 2)); await owned.close();
}
console.log(JSON.stringify({ output, failure: result.failure, beforeFrames: result.beforeFrames, afterFrames: result.afterFrames, processCpu: result.processCpu, cpuScripts: result.cpuScripts, metrics: result.metrics?.filter(m => /Duration|Count|Nodes|Frames/.test(m.name)), changes: result.dom?.changes.slice(0, 15), compositor: result.compositor, compositorFailure: result.compositorFailure, blockedWrites: result.blockedWrites, screenshot: result.screenshot, screenshotError: result.screenshotError }, null, 2));
