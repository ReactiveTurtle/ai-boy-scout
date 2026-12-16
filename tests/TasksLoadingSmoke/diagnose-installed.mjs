import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.PLAYWRIGHT_MODULE) throw new Error('Use invoke-verify + PLAYWRIGHT_MODULE.');
const output = resolve(process.argv[2]); await mkdir(output, { recursive: false });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const rows = [], responses = [], errors = [];
const discover = process.argv.includes('--discover');
try {
  const context = await browser.newContext({ viewport: null });
  await context.route('**/*', route => {
    const request = route.request(), url = new URL(request.url());
    return url.origin === 'http://127.0.0.1:5207' && (request.method() === 'GET' || discover && request.method() === 'POST' && url.pathname === '/api/plugins/tasks/board/jira/monitor' && request.postDataJSON().action === 'discover') ? route.continue() : route.abort();
  });
  const page = await context.newPage(); page.on('pageerror', error => errors.push(error.message));
  page.on('response', async response => { if (!response.url().includes('/jira/monitor/page?')) return; try { const data = await response.json(); responses.push({ status: response.status(), loading: data.monitor?.loading }); } catch { responses.push({ status: response.status() }); } });
  await page.goto('http://127.0.0.1:5207/extensions/tasks', { waitUntil: 'domcontentloaded' });
  const monitor = page.locator('tg-jira-monitor'); await monitor.waitFor();
  let asyncPredicate;
  try { const result = await page.waitForFunction(async () => false, null, { timeout: 250 }); asyncPredicate = { returned: await result.jsonValue() }; }
  catch (error) { asyncPredicate = { timedOut: error.name === 'TimeoutError' }; }
  console.log('Async predicate probe ' + JSON.stringify(asyncPredicate));
  const expected = await page.evaluate(async () => (await (await fetch('/api/plugins/tasks/board/jira/monitor')).json()).monitor.loading.lastDiscoveryAt);
  const compare = await page.evaluate(({ node, stamp }) => ({ connected: node.isConnected, stamp, actual: node.snapshot?.monitor?.loading?.lastDiscoveryAt,
    equal: node.snapshot?.monitor?.loading?.lastDiscoveryAt === stamp, instantEqual: Date.parse(node.snapshot?.monitor?.loading?.lastDiscoveryAt) === Date.parse(stamp) }), { node: await monitor.elementHandle(), stamp: expected });
  console.log('Initial comparison ' + JSON.stringify(compare));
  const original = await monitor.elementHandle(); await original.evaluate(node => node.__probe = crypto.randomUUID());
  if (discover) await monitor.getByRole('button', { name: 'Найти новые задачи', exact: true }).click();
  for (let n = 0; n < 6; n++) {
    rows.push({ ui: await monitor.evaluate(node => ({ connected: node.isConnected, identity: node.__probe ??= crypto.randomUUID(), loading: node.snapshot?.monitor?.loading,
      reading: node.reading, epoch: node.epoch, scope: node.scope, timer: !!node.timer, pending: !!node.pending, readError: node.readError })),
      original: await original.evaluate(node => ({ connected: node.isConnected, identity: node.__probe, loading: node.snapshot?.monitor?.loading })),
      server: await page.evaluate(async () => (await (await fetch('/api/plugins/tasks/board/jira/monitor')).json()).monitor.loading) });
    await page.waitForTimeout(2000);
  }
  await page.screenshot({ path: join(output, 'diagnostic.png') });
  await writeFile(join(output, 'result.json'), JSON.stringify({ asyncPredicate, compare, rows, responses, errors }, null, 2));
  console.log(JSON.stringify({ rows, responses, errors }, null, 2));
} finally { await browser.close(); }
