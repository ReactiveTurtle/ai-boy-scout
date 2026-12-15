import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { readFile, mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { randomUUID } from 'node:crypto';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const output = resolve(process.env.CONTRIBUTION_SCOPE_OUTPUT ?? `artifacts/worktree-loading/sdk-scope-${randomUUID()}`); await mkdir(output, { recursive: true });
const sdk = await readFile('src/Plugins/UI/contributions.mjs', 'utf8');
const fileGate = Promise.withResolvers(), fileStarted = Promise.withResolvers(), slowGate = Promise.withResolvers();
const state = { fail: false, disabled: false, requests: [], imports: [], errors: [], writes: [], checks: [] };
const summary = (id, slot, extra = {}) => ({ id, name: id, available: true, contributionSlots: [slot], ...extra });
const html = `<!doctype html><meta charset="utf-8"><title>Contribution scope SDK fixture</title>
<style>body{font:100%/1.5 system-ui;padding:24px;max-width:70rem}section{border:1px solid #ccc;padding:16px;margin:12px 0}button,input{font:inherit;margin:4px}p{color:#555}</style>
<h1>Owned SDK fixture — not the installed worktree UI</h1>
<section><h2>Project toolbar</h2><p id="project-status" role="status"></p><div id="project"></div></section>
<section><h2>Selected file actions</h2><p id="file-status" role="status"></p><div id="file"></div></section>
<script type="module">
import {ContributionSlotController} from '/contributions.mjs';
window.createdScopes=[];
const make=(slot,id)=>new ContributionSlotController({slot,containerFor(record){let root=document.querySelector('[data-record="'+id+record.pluginId+'"]');if(!root){root=document.createElement('div');root.dataset.record=id+record.pluginId;document.getElementById(id).append(root)}return root},onChange(records,state){document.getElementById(id+'-status').textContent=state.error||records.map(r=>r.state).join(', ')}});
window.projectController=make('repository.toolbar','project');window.fileController=make('fixture.file-actions','file');
window.tree={projectId:'owned-project',directory:'C:/owned-tree',epoch:1,active:true};
window.selectFile=(version,path='file.txt',comparison='Unstaged')=>fileController.setContext({...tree,file:{id:'opaque-file',path,comparison,version:{id:version,kind:'ContentFingerprint'}}});
projectController.setContext({projectId:'owned-project',epoch:1,active:true});
</script>`;
const server = createServer(async (req, res) => {
  try {
    const url = new URL(req.url, 'http://127.0.0.1'); state.requests.push(url.pathname);
    const send = (type, text, status = 200) => { res.writeHead(status, { 'Content-Type': type, 'Cache-Control': 'no-store' }); res.end(text); };
    if (req.method !== 'GET') { state.writes.push(req.url); return send('text/plain', 'No fixture writes', 405); }
    if (url.pathname === '/') return send('text/html', html);
    if (url.pathname === '/contributions.mjs') return send('text/javascript', sdk);
    if (url.pathname === '/api/plugin-catalog') {
      assert.equal(url.searchParams.get('projectId'), 'owned-project');
      if (state.fail) return send('application/json', '{}', 503);
      return send('application/json', JSON.stringify({
        slots: [{ id: 'repository.toolbar', context: 'project' }, { id: 'fixture.file-actions', context: 'worktree', requiredContextFields: ['projectId', 'directory', 'file'] }],
        plugins: [summary('scope-project', 'repository.toolbar', { available: !state.disabled }), summary('scope-slow', 'repository.toolbar'),
          summary('scope-foreign', 'repository.toolbar', { ownerProjectId: 'another-project' }), summary('scope-file', 'fixture.file-actions')] }));
    }
    if (url.pathname.startsWith('/api/plugin-catalog/')) {
      const id = url.pathname.split('/').at(-1); assert(['scope-project', 'scope-slow', 'scope-file'].includes(id));
      if (id === 'scope-slow') await slowGate.promise;
      const slot = id === 'scope-file' ? 'fixture.file-actions' : 'repository.toolbar';
      return send('application/json', JSON.stringify({ ...summary(id, slot, { available: id !== 'scope-project' || !state.disabled }),
        contributions: [{ slot, element: 'tg-' + id, order: 10, entry: '/api/plugins/' + id + '/assets/main.mjs' }] }));
    }
    if (/^\/api\/plugins\/(scope-project|scope-slow|scope-file)\/assets\/main.mjs$/.test(url.pathname)) {
      const id = url.pathname.split('/')[3]; state.imports.push(id);
      if (id === 'scope-file') { fileStarted.resolve(); await fileGate.promise; }
      return send('text/javascript', `customElements.define('tg-${id}',class extends HTMLElement{
        set context(value){this.scope=value;this.render()}get context(){return this.scope}
        connectedCallback(){window.createdScopes.push({id:${JSON.stringify(id)},context:JSON.parse(JSON.stringify(this.scope))});this.render()}
        render(){if(!this.querySelector('button')){this.innerHTML='<button></button><input aria-label="Extension draft" placeholder="Draft" />'}
          this.querySelector('button').textContent=${JSON.stringify(id)}+(this.scope?.file?': '+this.scope.file.path+' @'+this.scope.file.version.id:'');this.querySelector('button').disabled=this.scope?.active===false}
      });`);
    }
    return send('text/plain', 'Not found', 404);
  } catch (error) { state.errors.push(String(error)); if (!res.headersSent) res.writeHead(500); res.end(); }
});
await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/sidebar-concept-browser-82d47/node_modules/playwright/index.mjs')));
let browser;
try {
  browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(15000);
  page.on('pageerror', error => state.errors.push(error.message));
  await page.goto(`http://127.0.0.1:${server.address().port}/`);
  await page.getByRole('button', { name: 'scope-project', exact: true }).waitFor();
  assert.equal(await page.locator('tg-scope-slow').count(), 0, 'Slow description must not block ready project toolbar');
  assert.equal(await page.evaluate(() => projectController.context.directory), undefined);
  state.checks.push('Actual project-scope HTTP/ESM mount without fake directory; slow neighbour independent');
  slowGate.resolve(); await page.getByRole('button', { name: 'scope-slow', exact: true }).waitFor();
  const draft = page.locator('tg-scope-project input'); await draft.fill('keep this draft');
  await page.evaluate(async () => { window.originalProject=document.querySelector('tg-scope-project');await projectController.refresh(); });
  assert(await page.evaluate(() => document.querySelector('tg-scope-project') === originalProject)); assert.equal(await draft.inputValue(), 'keep this draft');
  state.fail = true; await page.evaluate(() => projectController.refresh());
  assert(await page.locator('#project-status').innerText()); assert.equal(await draft.inputValue(), 'keep this draft');
  state.fail = false;
  await page.evaluate(() => fileController.setContext(tree));
  await page.waitForFunction(() => fileController.discovery.error);
  assert.equal(state.imports.includes('scope-file'), false, 'Missing file must not import');
  await page.evaluate(() => selectFile('v1')); await fileStarted.promise;
  await page.evaluate(() => selectFile('v2')); fileGate.resolve();
  await page.getByRole('button', { name: 'scope-file: file.txt @v2', exact: true }).waitFor();
  assert.deepEqual(await page.evaluate(() => createdScopes.filter(s => s.id === 'scope-file').map(s => s.context.file.version.id)), ['v2']);
  await page.evaluate(() => { window.oldFile=document.querySelector('tg-scope-file');selectFile('v3','renamed.txt','Staged'); });
  await page.getByRole('button', { name: 'scope-file: renamed.txt @v3', exact: true }).waitFor();
  assert.equal(await page.evaluate(() => oldFile.isConnected), false);
  state.checks.push('Required file scope, real late native module import fenced; version/path/comparison remount');
  state.disabled = true; await page.evaluate(() => projectController.refresh());
  await page.waitForFunction(() => !document.querySelector('tg-scope-project'));
  assert.equal(await page.locator('tg-scope-slow').count(), 1);
  state.disabled = false; await page.evaluate(() => projectController.retry('scope-project'));
  await page.getByRole('button', { name: 'scope-project', exact: true }).waitFor();
  await page.evaluate(() => projectController.setContext({projectId:'owned-project',epoch:1,active:false}));
  assert.equal(await page.getByRole('button', { name: 'scope-project', exact: true }).isEnabled(), false);
  state.checks.push('Read-error retains draft/DOM, confirmed disable removes only target, addressed retry and inactive context');
  await page.screenshot({ path: join(output, 'sdk-fixture.png'), fullPage: true });
  await page.evaluate(() => {projectController.dispose();fileController.dispose()});
  assert.equal(await page.locator('tg-scope-project,tg-scope-slow,tg-scope-file').count(), 0);
  assert(!state.imports.includes('scope-foreign')); assert.deepEqual(state.writes, []); assert.deepEqual(state.errors, []);
  state.passed = true;
  console.log('PASS actual Chrome/HTTP/native-ESM contribution SDK fixture (not installed plugin/business/background proof): ' + output);
} catch (error) { state.failure = String(error); throw error; }
finally { fileGate.resolve(); slowGate.resolve(); await browser?.close(); server.closeAllConnections(); await new Promise(resolve => server.close(resolve)); await writeFile(join(output, 'result.json'), JSON.stringify(state, null, 2)); }
