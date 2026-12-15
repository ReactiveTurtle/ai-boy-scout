import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Run through scripts/invoke-verify.ps1.');
const { chromium } = await import(pathToFileURL(resolve(process.argv[2], 'index.mjs')));
const output = resolve(process.argv[3] ?? 'artifacts/task-materials-installed');
await mkdir(output, { recursive: true });
const base = 'http://127.0.0.1:5207';
const task = '/api/projects/37db93da-0111-4b8f-ba22-db7b003d91bb/tasks/b10316b4-1c55-4b35-b726-ccfc10630d2f';
async function get(path) {
  const response = await fetch(base + path, { signal: AbortSignal.timeout(90000) });
  assert.equal(response.status, 200, `${path}: ${response.status}`);
  assert.match(response.headers.get('content-type') ?? '', /application\/json/);
  return response.json();
}
const health = await get('/api/health');
assert.equal(health.status, 'ok');
const manifest = await get(task + '/materials');
assert(manifest.counts.runs >= 6);
assert(manifest.counts.sessions >= 116);
const page = await get(task + '/materials/sessions/ses_e45bfa45fffemTtfvnjRqKhGnj/messages?pageSize=2');
assert.equal(page.data.length, 2);
const artifacts = await get(task + '/materials/artifacts');
assert(artifacts.length >= 77);
assert(artifacts.every(a => !('content' in a) || a.content === null));
const edition = await get(task + '/materials/artifacts/' + artifacts[0].id);
assert.equal(typeof edition.artifact.content, 'string');
assert(Array.isArray(edition.comments));
const snapshots = await get(task + '/material-snapshots');
let browser;
let ui;
try {
  browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  const page = await browser.newPage({ viewport: null });
  const errors = [];
  page.on('pageerror', e => errors.push(e.message));
  await page.goto(base + '/settings');
  await page.waitForURL(base + '/');
  await page.getByRole('heading', { name: 'Проекты', exact: true }).waitFor();
  assert.equal(await page.locator('app-materials-settings,app-settings-page,a[href="/settings"]').count(), 0);
  ui = await page.evaluate(() => ({
    width: window.innerWidth,
    overflow: document.documentElement.scrollWidth > window.innerWidth,
  }));
  assert(ui.width > 700);
  assert(!ui.overflow);
  assert.deepEqual(errors, []);
  await page.screenshot({ path: resolve(output, 'settings-removed-installed.png'), fullPage: true });
} finally { await browser?.close(); }
const result = { checkedAt: new Date().toISOString(), health, counts: manifest.counts,
  gaps: manifest.gaps, nativeMessagePage: page.data.length, artifactDetail: true, snapshots: snapshots.length, ui,
  writesPerformed: false };
await writeFile(resolve(output, 'result.json'), JSON.stringify(result, null, 2));
console.log('PASS INSTALLED: health, materials catalog, bounded native message page, artifact metadata/detail, snapshots list and removed settings UI. No task writes.');
console.log(JSON.stringify({ counts: manifest.counts, ui }, null, 2));
