import assert from 'node:assert/strict';
import { pathToFileURL } from 'node:url';
import { resolve } from 'node:path';

const { chromium } = await import(pathToFileURL(resolve(process.argv[2], 'index.mjs')));
const base = process.argv[3];
async function get(url) {
  let response;
  try { response = await fetch(url, { signal: AbortSignal.timeout(8000) }); }
  catch (error) { throw new Error(`Live GET failed: ${url}`, { cause: error }); }
  assert(response.ok, `${response.status}: ${url}`);
  assert.match(response.headers.get('content-type') ?? '', /application\/json/, 'A fallback HTML page is not API verification');
  return response.json();
}
assert.equal((await get(base + '/api/health')).status, 'ok');
assert.equal((await get('http://127.0.0.1:4096/global/health')).healthy, true);
const projects = await get(base + '/api/projects');
assert(Array.isArray(projects));
let checkedChats = 0;
for (const project of projects) {
  const tasks = await get(`${base}/api/projects/${project.id}/tasks`);
  assert(Array.isArray(tasks));
  for (const task of tasks) {
    const response = await fetch(`${base}/api/projects/${project.id}/tasks/${task.id}/process-run`, { signal: AbortSignal.timeout(8000) });
    if (response.status === 404) continue;
    assert(response.ok);
    const run = await response.json();
    assert(run?.id && Array.isArray(run.stageExecutions), 'Expected an actual run, not a fallback document');
    if (['Completed', 'Stopped', 'Superseded'].includes(run.status)) continue;
    const execution = run.stageExecutions.find(item => item.executionId === run.currentStageExecutionId);
    if (!execution?.chatUrl) continue;
    const session = new URL(execution.chatUrl).pathname.split('/').at(-1);
    assert.match(session, /^ses_/);
    const directory = run.workingDirectory || task.worktreePath || project.fullPath;
    const query = '?directory=' + encodeURIComponent(directory);
    const details = await get(`http://127.0.0.1:4096/session/${session}${query}`);
    assert.equal(details.id, session);
    const messages = await get(`http://127.0.0.1:4096/session/${session}/message${query}&limit=1`);
    assert(Array.isArray(messages));
    checkedChats++;
    console.log(`Readable current chat: run=${run.id}, execution=${execution.executionId}, session=${session}, status=${run.status}`);
  }
}
const browser = await chromium.launch({ channel: 'msedge', headless: true });
try {
  const page = await browser.newPage({ viewport: { width: 1440, height: 1000 } });
  const errors = [];
  const writes = [];
  page.on('pageerror', error => errors.push(error.message));
  page.on('request', request => {
    if (request.method() === 'POST' && !request.url().includes('/hubs/')) writes.push(request.url());
  });
  await page.goto(base + '/inbox');
  await page.getByRole('heading', { name: 'Входящие', exact: true }).waitFor();
  await page.getByRole('button', { name: /^Требуют внимания/ }).waitFor();
  await page.getByRole('button', { name: 'Обновить', exact: true }).waitFor();
  assert.equal(await page.locator('.breadcrumbs strong').innerText(), 'Входящие');
  await page.getByRole('button', { name: 'Все', exact: true }).click();
  await page.getByRole('searchbox', { name: 'Поиск по задачам' }).fill('');
  for (const width of [1440, 390]) {
    await page.setViewportSize({ width, height: 1000 });
    assert(await page.locator('.page-host').evaluate(element => element.scrollWidth <= element.clientWidth), `Published Inbox overflow at ${width}`);
  }
  await page.setViewportSize({ width: 1440, height: 1000 });
  await page.screenshot({ path: 'artifacts/itr153-inbox-live.png', fullPage: true });
  assert.deepEqual(errors, []);
  assert.deepEqual(writes, []);
  console.log(`PASS: published API/OpenCode health; ${checkedChats} current chats readable; actual Edge Inbox, filters, breadcrumb and 1440/390px layout; no model/business POSTs or browser errors.`);
} finally { await browser.close(); }
