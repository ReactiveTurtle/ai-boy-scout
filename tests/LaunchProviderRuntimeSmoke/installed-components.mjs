import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { mkdir, readFile, writeFile, readdir } from 'node:fs/promises';
import { join, resolve, relative } from 'node:path';
import { DatabaseSync } from 'node:sqlite';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.BOY_SCOUT_UPDATE_SESSION) throw new Error('Use deployment then verification locks.');
const [mode, evidence, packageRoot] = process.argv.slice(2);
assert(['--capture', '--check'].includes(mode) && evidence && packageRoot);
const output = resolve(evidence), base = 'http://127.0.0.1:5207', projectId = '37db93da-0111-4b8f-ba22-db7b003d91bb';
const directory = 'C:\\projects\\service-management\\.worktrees\\feature-TRAVELLINE-34757-edit-weekday-schedule-prices';
const expected = { 'application-launch': '1.2.2', 'service-management-launch': '1.0.2' };
const sha = bytes => createHash('sha256').update(bytes).digest('hex');
const get = async path => { const r = await fetch(base + path); assert(r.ok, `${path}: ${r.status}`); return r.json(); };
async function inventory(root) {
  const result = {};
  async function walk(path) { for (const entry of await readdir(path, { withFileTypes: true })) { const child = join(path, entry.name); assert(!entry.isSymbolicLink()); if (entry.isDirectory()) await walk(child); else result[relative(root, child)] = sha(await readFile(child)); } }
  await walk(root); return result;
}
const catalog = await get('/api/plugins'), installedRoot = resolve('artifacts/todo-graph/plugins');
const snapshot = { projects: [], ownership: {}, attempts: [], packages: catalog.plugins.map(({ id, version, ownerProjectId }) => ({ id, version, ownerProjectId })) };
for (const project of await get('/api/projects')) {
  const application = await get(`/api/projects/${project.id}/application`);
  for (const task of application.tasks) {
    const state = await get(task.statusUrl); assert(!state.canStop && state.services.every(service => service.processIds.length === 0), 'A live managed launch prevents this restart.');
  }
  const selection = await get(`/api/projects/${project.id}/application-launch-provider`), preferences = await get(`/api/plugins/projects/${project.id}`);
  snapshot.projects.push({ id: project.id, profile: application.profile, panel: await get(`/api/projects/${project.id}/application-panel`),
    selection: { pluginId: selection.pluginId, revision: selection.revision },
    preferences: preferences.plugins.map(x => ({ id: x.id, configuredEnabled: x.configuredEnabled })).sort((a, b) => a.id.localeCompare(b.id)) });
}
snapshot.projects.sort((a, b) => a.id.localeCompare(b.id));
const live = await get(`/api/projects/${projectId}/worktree/application?${new URLSearchParams({ directory })}`);
assert(!live.canStop && live.services.every(service => service.processIds.length === 0), 'The selected worktree still has live managed handles.');
const db = new DatabaseSync(join(process.env.LOCALAPPDATA, 'todo-graph-v2/todo-graph.db'), { readOnly: true });
try { snapshot.attempts = db.prepare('SELECT * FROM application_launch_attempts ORDER BY Id').all(); }
finally { db.close(); }
const seen = new Set();
for (const attempt of snapshot.attempts.filter(row => !['Completed', 'Cancelled'].includes(row.State))) {
  const key = attempt.ProjectId + ':' + attempt.WorktreePath.toLowerCase(); if (seen.has(key)) continue; seen.add(key);
  const status = await get(`/api/projects/${attempt.ProjectId}/worktree/application?${new URLSearchParams({ directory: attempt.WorktreePath })}`);
  assert(!status.canStop && status.services.every(service => service.processIds.length === 0), 'A live taskless managed instance prevents host restart.');
}
for (const id of Object.keys(expected)) {
  snapshot.ownership[id] = await readFile(join(installedRoot, id, '.todograph-installation.json'), 'utf8');
  assert.equal(JSON.parse(snapshot.ownership[id]).projectId, projectId);
}
if (mode === '--capture') {
  await mkdir(output);
  for (const id of Object.keys(expected)) {
    const original = resolve('artifacts/launch-isolated-migration-82a4d1f6', id);
    for (const [path, hash] of Object.entries(await inventory(original))) assert.equal(sha(await readFile(join(installedRoot, id, path))), hash, 'Original mismatch: ' + id + '/' + path);
  }
  await writeFile(join(output, 'before.json'), JSON.stringify(snapshot, null, 2), { flag: 'wx' });
  await writeFile(join(output, 'worktree-before.json'), JSON.stringify(live, null, 2), { flag: 'wx' });
  console.log('PASS separate preservation baseline/original package identity: ' + output);
} else {
  const before = JSON.parse(await readFile(join(output, 'before.json'), 'utf8'));
  assert.deepEqual(snapshot.projects, before.projects, 'Profile/panel/settings/binding changed; never restore over user data.');
  // The explicitly approved component migration adds only the legacy empty discriminator.
  const attemptsWithComponentKey = rows => rows.map(row => ({ ComponentKey: '', ...row }));
  assert.deepEqual(attemptsWithComponentKey(snapshot.attempts), attemptsWithComponentKey(before.attempts), 'Old journal/intent changed during rollout.');
  assert.deepEqual(snapshot.ownership, before.ownership, 'Package ownership changed.');
  for (const [id, version] of Object.entries(expected)) {
    assert.equal(catalog.plugins.find(x => x.id === id)?.version, version);
    for (const [path, hash] of Object.entries(await inventory(resolve(packageRoot, id)))) assert.equal(sha(await readFile(join(installedRoot, id, path))), hash, 'Installed candidate mismatch: ' + id + '/' + path);
  }
  const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/sidebar-concept-browser-82d47/node_modules/playwright/index.mjs')));
  const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] }); const errors = [], writes = [];
  try {
    const context = await browser.newContext({ viewport: null, reducedMotion: 'reduce' });
    await context.route('**/*', route => { const req = route.request(), url = new URL(req.url()); if (url.origin !== base) return route.abort(); if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(req.method())) { writes.push(url.pathname); return route.abort(); } return route.continue(); });
    const page = await context.newPage(); page.on('pageerror', error => errors.push(error.message));
    await page.goto(`${base}/projects/${projectId}/worktree?${new URLSearchParams({ directory, tab: 'plugin:application-launch:tg-application-launch' })}`, { waitUntil: 'domcontentloaded' });
    const widget = page.locator('tg-application-launch');
    await widget.getByRole('button', { name: 'Проверить восстановление', exact: true }).waitFor();
    await page.screenshot({ path: join(output, 'installed-wide.png'), fullPage: true });
    const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } }); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 950 } });
    await page.waitForFunction(() => innerWidth < 700); await widget.scrollIntoViewIfNeeded();
    await page.screenshot({ path: join(output, 'installed-narrow.png'), fullPage: true });
    assert.equal(await widget.evaluate(node => node.scrollWidth > node.clientWidth + 1), false); assert.deepEqual(errors, []);
    // Existing decision widget may attempt its idempotent question publication; block it in read-only proof.
    assert(writes.every(path => path.endsWith('/decision/request')), 'Unexpected command attempted by read-only UI');
  } finally { await browser.close(); }
  await writeFile(join(output, 'after.json'), JSON.stringify(snapshot, null, 2), { flag: 'wx' });
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, exactPackages: expected, oldJournalPreserved: true, profileUnchanged: true, realServiceManagementStarted: false, errors, blockedWrites: writes }, null, 2), { flag: 'wx' });
  console.log('PASS installed final packages/preservation/read-only Chrome: ' + output);
}
