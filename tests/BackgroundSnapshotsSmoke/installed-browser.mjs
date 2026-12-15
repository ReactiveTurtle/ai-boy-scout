import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
if(!process.env.BOY_SCOUT_VERIFY_SESSION)throw new Error('Use invoke-verify.ps1');
if(!process.env.PLAYWRIGHT_MODULE)throw new Error('Set PLAYWRIGHT_MODULE to an existing Playwright installation.');
const {chromium}=await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
const base=process.env.TODOGRAPH_URL??'http://127.0.0.1:5207';
const output=resolve(process.env.WORKTREE_PROFILE_OUTPUT??'artifacts/worktree-loading/installed-background');await mkdir(output,{recursive:true});
const browser=await chromium.launch({channel:'chrome',headless:false,args:['--start-maximized']});
const context=await browser.newContext({viewport:null});const page=await context.newPage();page.setDefaultTimeout(30000);
const result={checks:[],errors:[],blockedWrites:[],layouts:[],warmPaintMs:[],schedules:[],refreshRequests:[]};let catalogMode='native',localMode='native',capacity=false,capacityFreed=false;
const shots=async name=>page.screenshot({path:join(output,name+'.png'),fullPage:true,timeout:60000});
page.on('pageerror',e=>result.errors.push(e.message));
await context.route('**/api/**',route=>{
  if(['GET','HEAD','OPTIONS'].includes(route.request().method())||/\/(catalog|snapshots)\/refresh(?:\?|$)/.test(route.request().url()))return route.continue();
  result.blockedWrites.push(route.request().url());return route.abort();
});
await context.addInitScript(()=>{
  const paint=()=>{const catalog=document.querySelector('tg-worktree-catalog');if(catalog?.shadowRoot?.querySelector('.worktree-card'))window.catalogFirstPaint??=performance.now();else requestAnimationFrame(paint);};requestAnimationFrame(paint);
});
let project,localAddress,localGood;
async function json(path){const response=await page.request.get(base+path,{timeout:120000});assert(response.ok(),`${response.status()} ${path}`);return response.json();}
async function until(read,predicate,message,timeout=120000){const end=Date.now()+timeout;for(;;){const value=await read();if(predicate(value))return value;if(Date.now()>end)throw new Error(message);await page.waitForTimeout(300);}}
await context.route('**/api/plugins/**/refresh',async route=>{
  result.refreshRequests.push({url:route.request().url(),body:route.request().postDataJSON()});
  await page.waitForTimeout(700);return route.continue();
});
async function forceAndCheck(widget,button,sources){
  const before=await Promise.all(sources.map(async path=>until(()=>json(path),v=>!v.updating&&!!v.nextRefreshAt,'No server schedule before forced refresh')));
  await page.waitForTimeout(1200);const count=result.refreshRequests.length;
  await button.click();await until(()=>button.isDisabled(),Boolean,'Refresh submission did not disable duplicate clicks');
  await button.evaluate(e=>{e.click();e.click();});
  const search=widget.getByRole('searchbox').first();await search.fill('schedule-test');assert.equal(await search.inputValue(),'schedule-test');await search.fill('');
  const after=await Promise.all(sources.map((path,index)=>until(()=>json(path),v=>!v.updating&&Date.parse(v.nextRefreshAt)>Date.parse(before[index].nextRefreshAt),'Forced refresh did not move next due')));
  await until(()=>widget.locator('time[data-next-refresh]').evaluateAll(nodes=>nodes.map(e=>e.dateTime)),times=>after.every(value=>times.includes(value.nextRefreshAt)),'UI did not show server-confirmed next due');
  assert.equal(result.refreshRequests.length-count,sources.length,'Duplicate forced reads were submitted');
  result.schedules.push({sources,before:before.map(v=>({observedAt:v.observedAt,nextRefreshAt:v.nextRefreshAt})),after:after.map(v=>({observedAt:v.observedAt,nextRefreshAt:v.nextRefreshAt}))});
  assert.equal(await widget.locator('tg-background-watches').count(),0);assert.equal(await widget.getByRole('button',{name:/Фоновое наблюдение|Возобновить/}).count(),0);
}
async function layout(name){
  const value=await page.evaluate(()=>{
    const catalog=document.querySelector('tg-worktree-catalog'),changes=document.querySelector('tg-git-changes');
    const root=catalog?.shadowRoot??changes?.shadowRoot;
    const fonts=[...root.querySelectorAll('input,textarea,select')].filter(e=>e.type!=='checkbox').map(e=>({tag:e.tagName,size:getComputedStyle(e).fontSize}));
    return{width:innerWidth,overflow:document.documentElement.scrollWidth>innerWidth+1,fonts,metadata:[...root.querySelectorAll('.commit-meta code')].map(e=>getComputedStyle(e).fontSize)};
  });assert(!value.overflow,`${name}: page overflow`);assert(value.fonts.every(e=>e.size==='16px'),`${name}: semantic input typography`);assert(value.metadata.every(e=>e==='12px'));
  result.layouts.push({name,...value});await shots(name);
}
try{
  const projects=await json('/api/projects');project=projects.find(p=>p.id===process.env.WORKTREE_PROFILE_PROJECT)??projects.find(p=>/service.management/i.test(p.name))??projects[0];assert(project);result.project=project;
  for(const [id,operation]of [['git-worktrees','catalog.read'],['git-changes','snapshots.read']]){
     const description=await json(`/api/plugin-catalog/${id}?projectId=${project.id}`);const declared=description.api.operations.find(op=>op.id===operation);assert(declared?.responseSchema?.properties?.observedAt);assert(declared?.responseSchema?.properties?.nextRefreshAt);result.checks.push(`installed public discovery ${id}/${operation}`);
  }
  const catalogPath=`/api/plugins/git-worktrees/projects/${project.id}/catalog`;
  await context.route(`**${catalogPath}`,async route=>{
    if(catalogMode==='fail')return route.fulfill({status:503,json:{error:'Fixture: снимок временно недоступен'}});
     if(catalogMode==='delay')await page.waitForTimeout(4000);
     if(capacity){const response=await route.fetch(),value=await response.json();value.contextLimitReached=!capacityFreed;return route.fulfill({response,json:value});}
    return route.continue();
  });
  const catalog=await until(()=>json(catalogPath),v=>v.loaded,'Native catalog snapshot was not prepared');
   const catalogElement=page.locator('tg-worktree-catalog'),cards=catalogElement.locator('.worktree-card'),time=catalogElement.locator('.freshness time[data-observed]');
  await page.goto(`${base}/projects/${project.id}`);await cards.first().waitFor();assert.equal(await cards.count(),catalog.snapshot.worktrees.length);
  await catalogElement.getByRole('button',{name:'Создать worktree',exact:true}).waitFor();
  assert(await catalogElement.locator('header tg-contribution-slot[slot-name="repository.toolbar"]').count());
  assert(await catalogElement.locator('tg-contribution-slot[slot-name="repository.row-actions"]').count());
   await layout('catalog-wide');result.checks.push('native plugin-owned list and nested visible actions');
   await forceAndCheck(catalogElement,catalogElement.locator('.freshness button').first(),[catalogPath]);result.checks.push('catalog: automatic-only UI, forced refresh resets server/UI next due, duplicate protection and usable search');
   await context.route(`**/api/plugins/git-worktrees/projects/${project.id}/background*`,route=>{
     if(route.request().method()==='DELETE'){capacityFreed=true;return route.fulfill({json:{}});}
     return route.fulfill({json:{items:capacityFreed?[]:[{directory:'',part:'catalog',updatedAt:catalog.observedAt}]}});
   });capacity=true;
   const recovery=catalogElement.locator('tg-background-watches');await recovery.getByRole('button',{name:'Освободить контекст',exact:true}).waitFor();
   assert.equal(await recovery.getByRole('button',{name:'Фоновое наблюдение',exact:true}).count(),0);await recovery.getByRole('button',{name:'Освободить контекст',exact:true}).click();await recovery.waitFor({state:'detached'});capacity=false;
   await context.unroute(`**/api/plugins/git-worktrees/projects/${project.id}/background*`);result.checks.push('controlled full-capacity recovery is open only on limit, uses existing owner API, no real contexts removed');
  const folderFixture=`**/api/plugins/git-worktrees/projects/${project.id}/open-folder`;
  await context.route(folderFixture,route=>route.fulfill({status:503,json:{error:'Fixture: запрос открытия папки отклонён'}}));
  await cards.first().getByRole('button',{name:'Открыть папку',exact:true}).click();await catalogElement.getByRole('alert').filter({hasText:'запрос открытия папки'}).waitFor();await page.waitForTimeout(3000);assert(await catalogElement.getByRole('alert').filter({hasText:'запрос открытия папки'}).isVisible());await context.unroute(folderFixture);
  await context.route(folderFixture,route=>route.fulfill({json:{started:true}}));await cards.first().getByRole('button',{name:'Открыть папку',exact:true}).click();assert.equal(await catalogElement.getByRole('alert').filter({hasText:'запрос открытия папки'}).count(),0);await context.unroute(folderFixture);
  result.checks.push('background reads preserve a contextual command failure');
  const firstLinked=catalog.snapshot.worktrees.find(t=>!t.isMainWorktree&&t.exists&&!t.locked);
  if(firstLinked){const card=cards.filter({has:page.locator(`tg-contribution-slot[slot-name="repository.row-actions"]`)}).filter({hasText:firstLinked.path});
    const action=card.getByRole('button',{name:'Удалить…',exact:true});if(await action.count()){await action.click();await card.getByRole('dialog',{name:'Удаление worktree',exact:true}).getByRole('button',{name:'Закрыть',exact:true}).click();result.checks.push('row deletion preflight dialog discoverable; no delete command sent');}}
  for(let i=0;i<3;i++){catalogMode='delay';await page.reload();await cards.first().waitFor();result.warmPaintMs.push(await page.evaluate(()=>window.catalogFirstPaint));await catalogElement.getByRole('searchbox').fill('snapshot-filter');assert.equal(await catalogElement.getByRole('searchbox').inputValue(),'snapshot-filter');await catalogElement.getByRole('searchbox').fill('');catalogMode='native';}
  await page.waitForTimeout(4500); // Let the deliberately delayed native success finish before testing failure/time retention.
  const beforeFail=await time.getAttribute('datetime');catalogMode='fail';await catalogElement.getByRole('alert').filter({hasText:'Fixture:'}).waitFor();assert.equal(await time.getAttribute('datetime'),beforeFail);assert(await cards.count()>0);await shots('catalog-error');catalogMode='native';
   await catalogElement.getByRole('button',{name:'Обновить',exact:true}).click();await until(()=>catalogElement.getByRole('alert').count(),n=>n===0,'Catalog retry did not recover');result.checks.push('warm immediate paint, usable filters, failure retains data/time, retry');
  const cdp=await context.newCDPSession(page),{windowId}=await cdp.send('Browser.getWindowForTarget');await cdp.send('Browser.setWindowBounds',{windowId,bounds:{windowState:'normal'}});await cdp.send('Browser.setWindowBounds',{windowId,bounds:{width:520,height:1000}});await page.waitForTimeout(400);await layout('catalog-narrow');
  await cdp.send('Browser.setWindowBounds',{windowId,bounds:{windowState:'maximized'}});
  const directory=process.env.WORKTREE_PROFILE_DIRECTORY??catalog.snapshot.worktrees.find(t=>t.isMainWorktree&&t.exists)?.path;assert(directory);result.directory=directory;
  localAddress=`/api/plugins/git-changes/projects/${project.id}/snapshots?${new URLSearchParams({directory,part:'local'})}`;
  const parentAddress=`/api/plugins/git-changes/projects/${project.id}/snapshots?${new URLSearchParams({directory,part:'parent'})}`;
  localGood=await until(()=>json(localAddress),v=>v.loaded,'Native local Diff snapshot was not prepared');
  await json(parentAddress);
  await context.route(`**/api/plugins/git-changes/projects/${project.id}/snapshots?*`,async route=>{
    if(new URL(route.request().url()).searchParams.get('part')!=='local')return route.continue();
    if(localMode==='fail')return route.fulfill({status:503,json:{error:'Fixture: локальный Diff временно недоступен'}});
    if(localMode==='changed'){const response=await route.fetch();const value=await response.json();for(const group of ['staged','unstaged'])for(const file of value.snapshot?.[group]?.files??[])if(file.version)file.version.id+=':fixture-changed';return route.fulfill({response,json:value});}
    return route.continue();
  });
  await page.goto(`${base}/projects/${project.id}/worktree?${new URLSearchParams({directory,tab:'changes'})}`);
  const changes=page.locator('tg-git-changes');await changes.locator('.background-toolbar time').first().waitFor();
   assert.equal(await changes.getByRole('button',{name:'Обновить',exact:true}).count(),1);
  assert.equal(await page.locator('app-git-diff').count(),0);
   await layout('changes-wide');result.checks.push('native plugin-owned Diff and timestamp; no legacy fallback');
   await forceAndCheck(changes,changes.locator('.background-toolbar .actions > button').first(),[localAddress,parentAddress]);result.checks.push('Diff: one forced button resets both independent schedules, automatic-only UI, duplicate protection and usable search');
   const oldTime=await changes.locator('.background-toolbar time[data-observed]').first().getAttribute('datetime');localMode='fail';await changes.getByRole('alert').filter({hasText:'Fixture:'}).waitFor();assert.equal(await changes.locator('.background-toolbar time[data-observed]').first().getAttribute('datetime'),oldTime);await shots('changes-error');localMode='native';
   await changes.getByRole('button',{name:'Обновить',exact:true}).click();await until(()=>changes.evaluate(e=>e.stale),v=>v===false,'Diff retry did not recover');
  await page.evaluate(()=>{window.originalClipboard=navigator.clipboard;Object.defineProperty(navigator,'clipboard',{configurable:true,value:{writeText:async()=>{throw new Error('Fixture clipboard denial');}}});});
  const copyDiff=changes.getByRole('button',{name:'Скопировать Diff',exact:true});if(await copyDiff.count()&&await copyDiff.isEnabled()){await copyDiff.click();await changes.getByRole('alert').filter({hasText:'Не удалось скопировать Diff'}).waitFor();await page.waitForTimeout(3000);assert(await changes.getByRole('alert').filter({hasText:'Не удалось скопировать Diff'}).isVisible());result.checks.push('Diff background reads preserve explicit action failure');}
  await page.evaluate(()=>Object.defineProperty(navigator,'clipboard',{configurable:true,value:{writeText:async()=>{}}}));if(await copyDiff.count()&&await copyDiff.isEnabled()){await copyDiff.click();assert.equal(await changes.getByRole('alert').filter({hasText:'Не удалось скопировать Diff'}).count(),0);}await page.evaluate(()=>Object.defineProperty(navigator,'clipboard',{configurable:true,value:window.originalClipboard}));
  const trigger=changes.locator('.line-comment-trigger:not([disabled])').first();
  if(await trigger.count()){
    await trigger.click();const editor=changes.locator('.composer textarea');await editor.fill('Проверочный черновик — не отправлять');
    localMode='changed';await changes.getByRole('button',{name:'Выбрать новый диапазон, сохранив текст',exact:true}).waitFor();assert.equal(await editor.inputValue(),'Проверочный черновик — не отправлять');
    await shots('changes-draft-stale');await changes.getByRole('button',{name:'Выбрать новый диапазон, сохранив текст',exact:true}).click();await trigger.click();assert.equal(await editor.inputValue(),'Проверочный черновик — не отправлять');
    await changes.getByRole('button',{name:'Отмена',exact:true}).click();localMode='native';result.checks.push('draft text preserved on background version change and explicit re-anchoring; no comment write');
  }else result.checks.push('No commentable line in this installed worktree; draft runtime path not exercised');
  await cdp.send('Browser.setWindowBounds',{windowId,bounds:{windowState:'normal'}});await cdp.send('Browser.setWindowBounds',{windowId,bounds:{width:520,height:1000}});await page.waitForTimeout(400);await layout('changes-narrow');await cdp.send('Browser.setWindowBounds',{windowId,bounds:{windowState:'maximized'}});
  const beforeCatalog=(await json(catalogPath)).observedAt,beforeLocal=(await json(localAddress)).observedAt;
  await page.goto(base+'/');await changes.waitFor({state:'detached'});
  // Watch-list reads never Observe/refresh a snapshot: only inspect server worker progress.
  await until(async()=>{await page.waitForTimeout(1000);return {catalog:await json(`/api/plugins/git-worktrees/projects/${project.id}/background`),local:await json(`/api/plugins/git-changes/projects/${project.id}/background`)};},v=>v.catalog.items.some(i=>Date.parse(i.updatedAt)>Date.parse(beforeCatalog))&&v.local.items.some(i=>i.part==='local'&&i.directory.toLowerCase()===directory.toLowerCase()&&Date.parse(i.updatedAt)>Date.parse(beforeLocal)),'Server workers did not refresh with both screens closed',180000);
  const afterCatalog=await json(catalogPath),afterLocal=await json(localAddress);result.closedScreen={beforeCatalog,afterCatalog:afterCatalog.observedAt,beforeLocal,afterLocal:afterLocal.observedAt};assert(Date.parse(afterCatalog.observedAt)>Date.parse(beforeCatalog));assert(Date.parse(afterLocal.observedAt)>Date.parse(beforeLocal));
  result.closedScreen={beforeCatalog,afterCatalog:afterCatalog.observedAt,beforeLocal,afterLocal:afterLocal.observedAt};result.checks.push('installed server refreshed catalog and local Diff with both screens closed');
  await page.goto(`${base}/projects/${project.id}`);await cards.first().waitFor();await layout('final-catalog-live');
  await page.goto(`${base}/projects/${project.id}/worktree?${new URLSearchParams({directory,tab:'changes'})}`);await changes.locator('.background-toolbar time').first().waitFor();await layout('final-changes-live');
  assert.deepEqual(result.errors,[]);assert.deepEqual(result.blockedWrites,[]);result.passed=true;
}catch(error){result.failure=error.stack;try{await shots('failure');result.dom=await page.locator('body').innerText();}catch{}throw error;}
finally{await writeFile(join(output,'result.json'),JSON.stringify(result,null,2));await browser.close();}
console.log(JSON.stringify({passed:result.passed,checks:result.checks,warmPaintMs:result.warmPaintMs,output},null,2));
