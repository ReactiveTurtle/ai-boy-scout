import assert from 'node:assert/strict';
import {mkdir,writeFile} from 'node:fs/promises';
import {resolve,join} from 'node:path';
import {pathToFileURL} from 'node:url';
if(!process.env.BOY_SCOUT_VERIFY_SESSION||!process.env.PLAYWRIGHT_MODULE)throw new Error('Use invoke-verify.ps1 and PLAYWRIGHT_MODULE.');
const {chromium}=await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
const base=process.env.TODOGRAPH_URL??'http://127.0.0.1:5207',output=resolve(process.env.WORKTREE_PROFILE_OUTPUT??'artifacts/worktree-loading/installed-background-final');await mkdir(output,{recursive:true});
const browser=await chromium.launch({channel:'chrome',headless:false,args:['--start-maximized']});const context=await browser.newContext({viewport:null});const page=await context.newPage();page.setDefaultTimeout(90000);
const result={errors:[],writes:[]};page.on('pageerror',e=>result.errors.push(e.message));
await context.route('**/api/**',route=>{if(['GET','HEAD','OPTIONS'].includes(route.request().method()))return route.continue();result.writes.push(route.request().url());return route.abort();});
async function json(path){const r=await page.request.get(base+path);assert(r.ok());return r.json();}
try{
  const projects=await json('/api/projects'),project=projects.find(p=>p.id===process.env.WORKTREE_PROFILE_PROJECT)??projects.find(p=>/service.management/i.test(p.name))??projects[0];assert(project);
  const catalog=await json(`/api/plugins/git-worktrees/projects/${project.id}/catalog`);assert(catalog.loaded);
  const tree=catalog.snapshot.worktrees.find(t=>t.isMainWorktree&&t.exists);assert(tree);
  const plugins=await json('/api/plugins');result.versions=plugins.plugins.filter(p=>['git-worktrees','git-changes'].includes(p.id)).map(p=>({id:p.id,version:p.version}));
  await page.goto(`${base}/projects/${project.id}`);const list=page.locator('tg-worktree-catalog');
  await list.locator('.worktree-card').first().waitFor();await list.getByRole('button',{name:'Создать worktree',exact:true}).waitFor();await page.waitForFunction(()=>document.querySelector('tg-worktree-catalog')?.fromCache===false);await page.evaluate(()=>document.fonts.ready);
  assert.equal(await list.locator('.worktree-card').count(),catalog.snapshot.worktrees.length);
  await page.screenshot({path:join(output,'final-catalog-live.png'),fullPage:true});
  await page.goto(`${base}/projects/${project.id}/worktree?${new URLSearchParams({directory:tree.path,tab:'changes'})}`);
  const changes=page.locator('tg-git-changes');await changes.locator('.background-toolbar time').first().waitFor();
  await page.waitForFunction(()=>{const e=document.querySelector('tg-git-changes');return e?.state&&!e.stale&&!e.loading&&!e.parentLoading&&e.nextRefreshAt&&e.parentNextRefreshAt;});
  await page.locator('.repository-header h1').filter({hasText:tree.branch??'Detached HEAD'}).waitFor();await page.evaluate(()=>document.fonts.ready);
  // Reveal the independent parent's real diagnostic without replacing the selected local Diff.
  await changes.getByRole('button',{name:/^Родительская ветка:/}).click();
  await changes.locator('.parent-summary').waitFor();
  result.parent=await changes.evaluate(e=>({loaded:!!e.parentState,error:e.parentError,observedAt:e.parentObservedAt??null,nextRefreshAt:e.parentNextRefreshAt}));
  result.local=await changes.evaluate(e=>({observedAt:e.observedAt,nextRefreshAt:e.nextRefreshAt,stale:e.stale,staged:e.state.staged.files.length,unstaged:e.state.unstaged.files.length}));
  await page.screenshot({path:join(output,'final-changes-live.png'),fullPage:true});assert.deepEqual(result.errors,[]);assert.deepEqual(result.writes,[]);result.passed=true;
}finally{await writeFile(join(output,'result.json'),JSON.stringify(result,null,2));await browser.close();}
console.log(JSON.stringify({passed:result.passed,versions:result.versions,output},null,2));
