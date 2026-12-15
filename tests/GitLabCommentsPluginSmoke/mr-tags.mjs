import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1');
const [base, projectId, output, catalog] = process.argv.slice(2);
const dirs = JSON.parse(await readFile(join(output,'search-targets.json'),'utf8'));
const {chromium} = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ??
  resolve(process.env.LOCALAPPDATA, 'npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs')));
const ownerApi = `${base}/api/plugins/gitlab-mr-search/`;
const tagsUrl = `${ownerApi}projects/${projectId}/tags`;
const browser = await chromium.launch({channel:'chrome',headless:false,args:['--start-maximized']});
try {
  const page = await browser.newPage({viewport:null});
  page.on('pageerror', e=>console.error(e.message));
  const posts = [];
  page.on('request', request => {
    if (request.method() === 'POST' && request.url().startsWith(ownerApi)) posts.push(request.url());
  });
  await page.route(`${base}/tags`, r => r.fulfill({ contentType:'text/html',body:'<!doctype html><meta charset=utf-8><body style="font-family:Segoe UI;margin:32px">' }));
  await page.goto(base+'/tags');
  await page.addScriptTag({path:resolve(catalog),type:'module'});
  await page.route('**/icons.woff2',r=>r.fulfill({path:'src/TodoGraph.WebApp/public/fonts/material-symbols-rounded-10ecc147.woff2',contentType:'font/woff2'}));
  await page.addStyleTag({content:'@font-face{font-family:"Material Symbols Rounded";src:url(/icons.woff2)}'});
  const initialRead = page.waitForResponse(r => r.url() === tagsUrl && r.request().method() === 'GET');
  void initialRead.catch(() => {});
  await page.evaluate(async ({projectId,dirs})=>{
    await customElements.whenDefined('tg-worktree-catalog');
    // Render real catalog rows and discover the contribution through the running host.
    class Rows extends customElements.get('tg-worktree-catalog') {
      updated(){} startPoll(){} watchQueue(){} load(){} loadSizes(){}
      render(){return ['multiple','other','empty'].map(name=>{
        const branch='feature/'+name;
        return this.renderRow({branch,branchLabel:branch,path:dirs[name],available:true,exists:true,badges:[],savedArchives:[]});
      });}
    }
    customElements.define('fixture-rows',Rows);
    const rows = new Rows();rows.context={projectId};rows.inventory={repositoryPath:dirs.unique,canOpenFolder:true};document.body.append(rows);
  },{projectId,dirs});
  const initial = await initialRead;
  assert.ok(initial.ok(), `Initial tags GET: ${initial.status()}`);
  const pristine = await initial.json();
  assert.equal(pristine.updating, false);
  assert.deepEqual(pristine.snapshot.rows, [], 'New catalog starts with no saved tag results');

  const tag = name => page.getByRole('group', {name: `Статусы worktree feature/${name}`, exact:true}).locator('tg-gitlab-mr-tag');
  const button = name => tag(name).getByRole('button', {name: `Обновить MR: feature/${name}, ${dirs[name]}`, exact:true});
  for (const name of ['multiple', 'other', 'empty']) await tag(name).locator('button:enabled').waitFor();
  assert.deepEqual(posts, [], 'Mounting pristine rows must not POST');
  assert.equal(await page.locator('fixture-rows tg-gitlab-mr-tag a').count(), 0);

  // Two distinct rows are needed for the badges. Await each admission and its UI result before the next click.
  for (const [name, labels] of [['multiple', ['Draft', 'Code Review']], ['other', ['Merged']]]) {
    const admitted = page.waitForResponse(r => r.request().method() === 'POST' && r.url().startsWith(`${tagsUrl}/refresh?`));
    void admitted.catch(() => {});
    await button(name).click();
    const response = await admitted;
    assert.equal(response.status(), 202, `Addressed refresh HTTP ${response.status()} for ${name}`);
    const ack = await response.json();
    assert.equal(ack.path, dirs[name]);
    assert.equal(ack.branch, `feature/${name}`);
    for (const label of labels) {
      const a = tag(name).getByRole('link', {name: new RegExp(`· ${label}$`)});
      await a.waitFor({timeout:15000});
      assert.match(await a.getAttribute('href'),/\/merge_requests\/\d+$/);
      assert.equal(await a.getAttribute('target'),'_blank');
      assert.ok(await a.evaluate(el=>el.clientWidth>=el.scrollWidth && parseFloat(getComputedStyle(el).fontSize)>=14));
    }
  }
  assert.equal(await tag('empty').getByRole('link').count(), 0);
  const last = await page.request.get(tagsUrl);
  assert.ok(last.ok(), `Final tags GET: ${last.status()}`);
  const view = await last.json();
  assert.equal(view.updating, false);
  assert.deepEqual(view.snapshot.rows.map(({branch, state}) => [branch, state]).sort(),
    [['feature/multiple', 'Ready'], ['feature/other', 'Ready']]);
  assert.deepEqual(posts.map(url => [new URL(url).pathname, Object.fromEntries(new URL(url).searchParams)]),
    ['multiple', 'other'].map(name => [new URL(`${tagsUrl}/refresh`).pathname, {directory: dirs[name], branch: `feature/${name}`}]));
  await page.evaluate(()=>document.fonts.ready);
  await page.locator('fixture-rows').screenshot({path:join(output,'mr-tags.png')});
  console.log('Chrome MR tags:',output);
} finally { await browser.close(); }
