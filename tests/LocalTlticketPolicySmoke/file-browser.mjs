import assert from 'node:assert/strict';
import { mkdtemp, mkdir, readFile, writeFile, readdir, rm } from 'node:fs/promises';
import { createServer } from 'node:http';
import { spawn } from 'node:child_process';
import { join, resolve } from 'node:path';
import { homedir } from 'node:os';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1');
const helper = join(homedir(), '.config/opencode/skills/service-management-ui/scripts/local-tlticket.mjs');
const { readTicket, saveTicket, initializeTicket, applyTicket } = await import(pathToFileURL(helper));
const { chromium } = await import(pathToFileURL(resolve(process.argv[2], 'index.mjs')));
await mkdir('artifacts', { recursive: true });
const root = await mkdtemp(resolve('artifacts/local-tlticket-file-'));
const file = join(root, 'opencode/service-management/tlticket.json');
const cli = (action, input = '') => new Promise((resolve, reject) => {
  const child = spawn(process.execPath, [helper, action], { env: { ...process.env, LOCALAPPDATA: root }, stdio: ['pipe', 'pipe', 'pipe'] });
  let stdout = ''; let stderr = '';
  child.stdout.on('data', chunk => stdout += chunk); child.stderr.on('data', chunk => stderr += chunk);
  child.on('error', reject); child.on('close', code => resolve({ code, stdout, stderr })); child.stdin.end(input);
});
const noLeaks = result => assert(!/fixture-(old|new)/.test(result.stdout + result.stderr), 'Ticket leaked in CLI output');
let browser;
let expected = 'fixture-old';
const server = createServer((request, response) => {
  const actual = request.headers.cookie?.split(';').map(part => part.trim()).find(part => part.startsWith('_TLTICKET='))?.slice(10);
  response.writeHead(actual === expected ? 200 : 401, { 'content-type': 'text/html', 'cache-control': 'no-store' });
  response.end(actual === expected ? '<h1>Authenticated</h1>' : '<h1>Login required</h1>');
});
try {
  assert.equal(await readTicket(file), null);
  assert.equal((await initializeTicket(file)).configured, false);
  const saved = await cli('save', 'fixture-old'); assert.equal(saved.code, 0); noLeaks(saved);
  assert.equal((await readTicket(file)).value, 'fixture-old');
  assert.equal((await initializeTicket(file)).configured, true, 'Init overwrote existing cookie');
  for (const invalid of ['', '_TLTICKET=fixture-new', 'bad;cookie', 'bad\ncookie']) {
    await assert.rejects(saveTicket(invalid, file), /Expected only/);
    assert.equal((await readTicket(file)).value, 'fixture-old', 'Invalid input changed saved value');
  }
  const status = await cli('status'); assert.equal(status.code, 0); noLeaks(status);
  assert.equal(JSON.parse(status.stdout).configured, true);
  await assert.rejects(applyTicket({ addCookies() { throw new Error('must not run'); } }, 'https://example.org/', file), /Refusing/);
  const malformed = join(root, 'malformed.json'); await writeFile(malformed, '{"value":"fixture-new');
  await assert.rejects(readTicket(malformed), error => !error.message.includes('fixture-new') && error.message.includes('invalid'));
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
  const appUrl = `http://travelline:${server.address().port}/auth`;
  browser = await chromium.launch({ channel: 'chrome', headless: false,
    args: ['--start-maximized', '--host-resolver-rules=MAP travelline 127.0.0.1'] });
  const context = await browser.newContext({ viewport: null }); const page = await context.newPage();
  const errors = []; page.on('pageerror', error => errors.push(error.message));
  const absent = join(root, 'absent.json'); assert.equal(await applyTicket(context, appUrl, absent), false);
  assert.equal(await applyTicket(context, appUrl, file), true);
  assert.equal((await page.goto(appUrl)).status(), 200); await page.getByRole('heading', { name: 'Authenticated', exact: true }).waitFor();
  expected = 'fixture-new'; assert.equal((await page.reload()).status(), 401);
  const replaced = await cli('save', 'fixture-new'); assert.equal(replaced.code, 0); noLeaks(replaced);
  assert.equal(await applyTicket(context, appUrl, file), true);
  assert.equal((await page.reload()).status(), 200);
  await page.getByRole('heading', { name: 'Authenticated', exact: true }).waitFor();
  const writes = [];
  await applyTicket({ async addCookies(cookies) { writes.push(cookies); } }, 'http://travelline:32123/app/ServiceManagement/', file);
  assert.equal(writes[0][0].url, 'http://travelline:32123', 'Port change used a fixed origin');
  assert.equal(writes[0][0].value, 'fixture-new', 'Fresh read did not observe replacement');
  assert.deepEqual(errors, []);
  assert(!(await readdir(join(root, 'opencode/service-management'))).some(name => name.endsWith('.tmp')));
  await page.screenshot({ path: join(root, 'authenticated.png'), fullPage: true });
  console.log('PASS: local file init/read/save via stdin, no CLI leaks, invalid input preservation, malformed JSON sanitization, host guard, visible maximized Chrome login/rejection/replacement/fresh login and dynamic port. Synthetic target only.');
  console.log('Evidence: ' + root);
} finally {
  if (browser) await browser.close();
  await new Promise(resolve => server.close(resolve));
  await rm(file, { force: true });
}
