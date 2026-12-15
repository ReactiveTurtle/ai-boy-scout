import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const base = (process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207').replace(/\/+$/, ''), output = resolve('artifacts/ai-worktree-installed');
await mkdir(output, { recursive: true });
async function get(path) { const response = await fetch(base + path); assert(response.ok, `${path}: ${response.status}`); return response.json(); }
const projectId = process.argv[2];
const projects = await get('/api/projects'), project = projects.find(project => projectId ? project.id === projectId : project.fullPath.replaceAll('\\', '/').toLowerCase() === process.cwd().replaceAll('\\', '/').toLowerCase());
assert(project, 'Selected/current repository must already be registered; never register a project implicitly for installed smoke');
const plugins = await get(`/api/plugins/projects/${project.id}`); assert(plugins.plugins.find(plugin => plugin.id === 'git-worktrees')?.enabled, 'Installed worktree package must be explicitly enabled');
const git = (...args) => execFileSync('git', ['--no-pager', '--no-optional-locks', ...args], { cwd: project.fullPath, encoding: 'utf8', windowsHide: true }).trim();
async function fingerprint() {
  const index = join(git('rev-parse', '--absolute-git-dir'), 'index');
  return { head: git('rev-parse', 'HEAD'), index: createHash('sha256').update(await readFile(index)).digest('hex'),
    refs: git('for-each-ref', '--format=%(refname)%00%(objectname)%00%(upstream)'), config: git('config', '--local', '--list'), worktrees: git('worktree', 'list', '--porcelain') };
}
const before = await fingerprint();
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const writes = [], errors = [], checks = [];
try {
  const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(90000);
  page.on('pageerror', error => errors.push(error.message));
  await context.route('**/*', route => {
    const request = route.request(), url = new URL(request.url());
    if (!['127.0.0.1', 'localhost', '[::1]'].includes(url.hostname)) return route.abort();
    if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) { writes.push(url.pathname); return route.abort(); }
    return route.continue();
  });
  await page.goto(`${base}/projects/${project.id}`);
  const widget = page.locator('tg-worktree-create'); await widget.getByRole('button', { name: 'Создать worktree', exact: true }).click();
  const dialog = widget.getByRole('dialog', { name: 'Создание worktree', exact: true }); await dialog.waitFor();
  await page.waitForFunction(() => { const node = document.querySelector('tg-worktree-create'); return node && !node.loading && !node.modelsLoading; });
  await dialog.getByRole('heading', { name: 'Создать worktree с ИИ', exact: true }).waitFor();
  const modelCount = await widget.evaluate(node => node.models.length); assert(modelCount > 0, 'Live model catalogue must load');
  assert(await dialog.getByRole('button', { name: 'Создать с ИИ', exact: true }).isDisabled());
  const description = dialog.getByRole('textbox', { name: 'Задача для нового worktree', exact: true });
  await description.fill('Read-only installed smoke: do not submit. Проверка сохранения длинного русского описания задачи и возможности ручного выбора базы.');
  const model = await widget.evaluate(node => node.models[0].id);
  await dialog.getByRole('combobox', { name: 'Модель создания worktree', exact: true }).selectOption(model);
  assert(await dialog.getByRole('button', { name: 'Создать с ИИ', exact: true }).isDisabled(), 'An unsaved override must not launch a new request');
  assert(await dialog.getByRole('button', { name: 'Сохранить для сценария', exact: true }).isEnabled(), 'The read-only smoke leaves the explicit save to the user');
  await dialog.locator('details.manual > summary').click();
  await dialog.getByRole('textbox', { name: 'Имя новой ветки', exact: true }).waitFor();
  const geometry = await dialog.evaluate(node => {
    const rect = node.getBoundingClientRect(), inputs = [...node.querySelectorAll('input,textarea,select')].filter(node => node.getClientRects().length);
    const buttons = [...node.querySelectorAll('button')].filter(node => node.getClientRects().length);
    return { left: rect.left, right: rect.right, width: innerWidth, overflow: node.scrollWidth > node.clientWidth + 1,
      inputs: inputs.map(node => getComputedStyle(node).fontSize), buttons: buttons.map(node => getComputedStyle(node).fontSize),
      clipped: buttons.filter(node => node.scrollWidth > node.clientWidth + 3).map(node => node.textContent) };
  });
  assert(!geometry.overflow && geometry.left >= 0 && geometry.right <= geometry.width + 1); assert.deepEqual(geometry.clipped, []);
  assert(geometry.inputs.every(size => size === '16px') && geometry.buttons.every(size => parseFloat(size) >= 14)); checks.push(geometry);
  await page.screenshot({ path: join(output, 'installed-worktree-ai.png'), fullPage: true });
  await page.reload();
  await page.waitForFunction(() => { const node = document.querySelector('tg-worktree-create'); return node?.draftAddress === node?.draftKey && !!node?.shadowRoot?.querySelector('dialog'); });
  await widget.evaluate(node => node.updateComplete);
  if (!await dialog.isVisible()) await widget.getByRole('button', { name: 'Создать worktree', exact: true }).click(); await dialog.waitFor();
  assert.match(await description.inputValue(), /Read-only installed smoke/);
  await page.waitForFunction(model => document.querySelector('tg-worktree-create')?.model === model, model);
  await dialog.getByRole('button', { name: 'Закрыть', exact: true }).click(); await dialog.waitFor({ state: 'hidden' });
  assert.deepEqual(writes, []); assert.deepEqual(errors, []); assert.deepEqual(await fingerprint(), before, 'Installed read-only smoke changed native Git');
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, projectId: project.id, modelCount, checks, writes, errors, nativeGitUnchanged: true,
    notChecked: 'Installed mutating creation not run against user repositories; end-to-end creation is verified in isolated HTTP/Git and real-model fixtures.' }, null, 2));
  console.log(`PASS installed AI worktree dialog, live models, manual fallback, draft/profile reload, native Git unchanged; ${output}`);
} finally { await browser.close(); }
