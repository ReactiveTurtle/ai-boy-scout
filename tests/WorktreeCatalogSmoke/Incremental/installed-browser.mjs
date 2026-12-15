import assert from 'node:assert/strict';
import {mkdir,writeFile} from 'node:fs/promises';
import {join,resolve} from 'node:path';
import {pathToFileURL} from 'node:url';
if(!process.env.BOY_SCOUT_VERIFY_SESSION)throw new Error('Use invoke-verify.ps1');
const out=resolve(process.argv[2]);await mkdir(out);
const {chromium}=await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE??join(process.env.LOCALAPPDATA,'npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs')));
const browser=await chromium.launchPersistentContext(join(out,'profile'),{channel:'chrome',headless:false,viewport:null,args:['--start-maximized']});
const page=browser.pages()[0],writes=[],errors=[],samples=[];
page.on('pageerror',e=>errors.push(e.message));
const base='http://127.0.0.1:5207',project='37db93da-0111-4b8f-ba22-db7b003d91bb';
try{
  await browser.route('**/api/**',route=>{if(route.request().method()==='GET')return route.continue();writes.push({method:route.request().method(),url:route.request().url()});return route.abort();});
  await page.goto(`${base}/projects/${project}`,{waitUntil:'domcontentloaded'});
  const widget=page.locator('tg-worktree-catalog'),cards=widget.locator('.worktree-list > article');
  await cards.first().waitFor({timeout:45000});
  assert.equal(await cards.count(),10);
  const search=widget.getByRole('searchbox');
  const hidden=await widget.evaluate(w=>w.inventory.worktrees.find(t=>t.branch&&![...w.shadowRoot.querySelectorAll('[data-tree]')].some(n=>n.dataset.tree===t.path))?.branch);
  assert(hidden);await search.fill(hidden);await cards.filter({hasText:hidden}).first().waitFor();
  const deadline=Date.now()+100000;let progress=false,queuedScreenshot=false,first;
  while(Date.now()<deadline){
    const response=await page.request.get(`${base}/api/plugins/git-worktrees/projects/${project}/catalog`);
    assert(response.ok());const view=await response.json();assert.equal(view.snapshot.incrementalGit,true);assert.equal(view.error,null);
    const rows=view.snapshot.worktrees;
    const sample={time:new Date().toISOString(),active:view.activePath,pending:rows.filter(r=>r.gitPending).length,ready:rows.filter(r=>r.summary?.state==='Ready').length,errors:rows.filter(r=>r.gitError).map(r=>({path:r.path,error:r.gitError})),observedAt:view.observedAt,rows:rows.map(r=>({path:r.path,pending:r.gitPending,time:r.summary?.state==='Ready'?r.summary.observedAt:null}))};
    samples.push(sample);first??=sample;
    // At least one real row finishes while siblings are still queued.
    if(sample.pending>0&&sample.pending<rows.length&&samples.some(before=>sample.rows.some(r=>!r.pending&&before.rows.some(old=>old.path===r.path&&old.pending))))progress=true;
    const ui=await widget.evaluate(w=>({active:w.activeGitPath,pending:w.inventory.worktrees.filter(r=>r.gitPending).length}));
    if(ui.pending>0&&!queuedScreenshot){await search.fill('');await page.screenshot({path:join(out,'queued.png')});queuedScreenshot=true;await search.fill(hidden);}
    assert.equal(await search.inputValue(),hidden,'Background read reset search input');
    if(progress&&queuedScreenshot)break;
    await page.waitForTimeout(500);
  }
  assert(progress,'No per-row completion while siblings pending observed within100s');
  await search.fill('');
  const more=widget.getByRole('button',{name:'Загрузить ещё',exact:true});await more.press('Enter');
  await cards.nth(10).waitFor();assert.equal(await cards.count(),20);
  assert(await cards.nth(10).evaluate(el=>el===el.getRootNode().activeElement));
  await cards.first().scrollIntoViewIfNeeded();
  await page.screenshot({path:join(out,'installed.png')});
  const dimensions=await widget.locator('.worktree-git-progress').first().evaluate(el=>({font:getComputedStyle(el).fontSize,overflow:el.scrollWidth>el.clientWidth}));
  assert.equal(dimensions.overflow,false);assert.deepEqual(writes,[]);assert.deepEqual(errors,[]);
  await writeFile(join(out,'result.json'),JSON.stringify({passed:true,progress,queuedScreenshot,writes,errors,dimensions,samples},null,2));
  console.log('PASS installed real catalog: per-row completion before pass end, pending/active, search survives background updates, hidden search,10→20/focus, GET-only. '+out);
}catch(error){await writeFile(join(out,'failure.json'),JSON.stringify({error:error.message,writes,errors,samples},null,2));await page.screenshot({path:join(out,'failure.png')});throw error;}finally{await browser.close();}
