import assert from 'node:assert/strict';
import {mkdir,writeFile} from 'node:fs/promises';
import {resolve,join} from 'node:path';
import {pathToFileURL} from 'node:url';

if(!process.env.BOY_SCOUT_VERIFY_SESSION)throw new Error('Use invoke-verify.ps1. Installed read-only proof; no tasks, sessions, decisions or settings are changed.');
if(!process.argv[2])throw new Error('Supply a NEW output directory.');
const out=resolve(process.argv[2]);await mkdir(out,{recursive:false});
const version=process.argv[3]??'1.0.2';
const restoreOnly=process.argv[4]==='--restore-only';
const base='http://127.0.0.1:5207',project='58fdc758-a4ff-41f7-b9c0-dae4ed019fc1',foreign='37db93da-0111-4b8f-ba22-db7b003d91bb';
const endpoint=`/api/plugins/wishes/projects/${project}/queue`;
const get=async path=>{const response=await fetch(base+path,{signal:AbortSignal.timeout(30000)});assert(response.ok,`${response.status} ${path}`);return response.json();};
const tasks=view=>view.tasks.toSorted((a,b)=>a.id-b.id);
const before=await get(endpoint),catalog=await get('/api/plugins');
const owner=catalog.plugins.find(row=>row.id==='wishes');assert.equal(owner?.version,version);assert.equal(owner.ownerProjectId,project);
assert.equal(before.contract,'wish-queue-status-v1');assert.equal(before.processor.state,'Running');
const foreignResponse=await fetch(base+`/api/plugins/wishes/projects/${foreign}/queue`);
assert(!foreignResponse.ok&&foreignResponse.status!==503,'Foreign project should be denied, not read another queue');
const {chromium}=await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE??join(process.env.LOCALAPPDATA,'npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs')));
const browser=await chromium.launch({channel:'chrome',headless:false,args:['--start-maximized']});
const context=await browser.newContext({viewport:null}),page=await context.newPage();
const writes=[],errors=[],checks=[],network=[];let widget,failQueue=false,held=false,release,arrive;
const delayed=before.tasks.find(row=>row.id===4&&row.session&&row.worktree)??before.tasks.find(row=>row.session&&row.worktree);
assert(delayed,'This proof requires one existing session with a worktree; it never creates one.');
const gate=new Promise(resolve=>{release=resolve;});
const requested=new Promise(resolve=>{arrive=resolve;});
try{
  await context.route('**/api/**',route=>{
    if(!['GET','HEAD','OPTIONS'].includes(route.request().method())){writes.push(route.request().url());return route.abort();}
    return route.continue();
  });
  await context.route(`**/queue/${delayed.id}/session`,async route=>{if(!held){held=true;arrive();await gate;}await route.continue();});
  await context.route('**/queue?*',route=>failQueue?route.fulfill({status:503,contentType:'application/problem+json',body:JSON.stringify({detail:'Контролируемый сбой чтения только в этом браузере'})}):route.continue());
  page.on('pageerror',error=>errors.push(error.message));page.setDefaultTimeout(30000);
  page.on('requestfailed',request=>{if(network.length<64)network.push({path:new URL(request.url()).pathname,error:request.failure()?.errorText});});
  page.on('response',response=>{if(response.status()>=400&&network.length<64)network.push({path:new URL(response.url()).pathname,status:response.status()});});
  await page.goto(`${base}/projects/${project}`,{waitUntil:'domcontentloaded'});
  const tab=page.getByRole('navigation',{name:'Разделы проекта'}).getByRole('link',{name:'Пожелания',exact:true});
  await tab.waitFor();await tab.click();
  widget=page.locator('tg-wishes');await widget.locator('tbody tr').first().waitFor();
  assert.equal(await widget.locator('tbody tr').count(),before.tasks.length);
  await widget.locator('.processor > .state.Running').filter({hasText:'Обработчик работает'}).waitFor();
  await widget.getByText('Автовосстановление включено',{exact:true}).waitFor();
  assert.equal(await widget.locator('.slots > div').count(),3);
  assert.deepEqual(await widget.locator('tr[data-task-id] .task > strong').allTextContents(),before.tasks.map(row=>`№${row.id} · ${row.title}`));
  await page.waitForFunction(({node,id})=>Object.entries(node.sessions).some(([key,value])=>Number(key)!==id&&!value.busy&&(value.state||value.error)),{node:await widget.elementHandle(),id:delayed.id});
  await requested;assert(held);assert.equal(await widget.locator(`tr[data-task-id="${delayed.id}"] .native > .state`).count(),0);
  checks.push('Ready queue and other session outcomes appear before delayed session');release();
  await waitSessions();
  const native=await widget.evaluate(node=>structuredClone(node.sessions));
  for(const row of before.tasks.filter(row=>row.session&&row.worktree)){
    const state=native[row.id];assert(state&&!state.busy&&(state.state||state.error));
    if(state.error)assert.equal(await widget.locator(`tr[data-task-id="${row.id}"]`).getByRole('button',{name:'Повторить чтение сессии',exact:true}).count(),1);
  }
  await widget.locator('.heading').scrollIntoViewIfNeeded();await shot('wishes-installed.png');
  failQueue=true;
  // Let an already admitted successful poll finish before fixing last-good time.
  // Later requests are intercepted above; this avoids racing the real 15s refresh.
  await page.waitForFunction(node=>!node.loading,await widget.elementHandle());
  const stamp=await widget.locator('.toolbar time').textContent();
  await widget.getByRole('button',{name:'Обновить',exact:true}).click();await widget.locator('tg-alert').waitFor();
  assert.equal(await widget.locator('tbody tr').count(),before.tasks.length);assert.equal(await widget.locator('.toolbar time').textContent(),stamp);
  await shot('wishes-read-error-retains-data.png');failQueue=false;
  await widget.locator('tg-alert').getByRole('button',{name:'Повторить чтение очереди',exact:true}).click();await widget.locator('tg-alert').waitFor({state:'detached'});
  const filter=widget.getByRole('combobox');await filter.selectOption('active');
  if(before.counts.active===0)await widget.getByText('Задач с таким статусом нет.',{exact:true}).waitFor();
  await shot('wishes-filter.png');await filter.selectOption('');await widget.locator('tbody tr').first().waitFor();await waitSessions();
  await widget.getByRole('button',{name:'Обновить',exact:true}).focus();await page.keyboard.press('Enter');
  await page.waitForFunction(node=>!node.loading,await widget.elementHandle());await waitSessions();
  for(const row of before.tasks.filter(row=>row.worktree))assert.equal(await widget.locator(`tr[data-task-id="${row.id}"]`).getByRole('link',{name:'Открыть worktree'}).getAttribute('href'),`/projects/${project}/worktree?directory=${encodeURIComponent(row.worktree)}`);
  const sizes=await widget.evaluate(node=>{const label=node.shadowRoot.querySelector('.toolbar label');const range=document.createRange();range.selectNodeContents(label.firstChild);return {body:parseFloat(getComputedStyle(node).fontSize),button:parseFloat(getComputedStyle(node.shadowRoot.querySelector('button')).fontSize),select:parseFloat(getComputedStyle(node.shadowRoot.querySelector('select')).fontSize),filterLabelLines:range.getClientRects().length,overflow:document.documentElement.scrollWidth>innerWidth+1};});
  assert(sizes.body>=16&&sizes.button>=14&&sizes.select>=16&&!sizes.overflow);assert.equal(page.viewportSize(),null);
  if(version!=='1.0.0')assert.equal(sizes.filterLabelLines,1,'The filter label must not break inside its word');
  await widget.locator('tbody tr').last().scrollIntoViewIfNeeded();await shot('wishes-history.png');
  await widget.locator('.heading').scrollIntoViewIfNeeded();await shot('wishes-final.png');
  const after=await get(endpoint);assert.deepEqual(tasks(after),tasks(before));assert.equal(after.processor.pid,before.processor.pid);assert.equal(after.processor.state,'Running');
  if(!restoreOnly){
    await page.goto(`${base}/projects/${foreign}/extensions/wishes/tg-wishes`,{waitUntil:'domcontentloaded'});
    await page.getByText('Раздел не установлен или недоступен для этого проекта. Проверьте принадлежность пакета и настройки плагинов.',{exact:true}).waitFor();
    assert.equal(await page.locator('tg-wishes').count(),0);assert.equal(await page.getByRole('navigation',{name:'Разделы проекта'}).getByRole('link',{name:'Пожелания',exact:true}).count(),0);
  }
  assert.deepEqual(writes,[]);assert.deepEqual(errors,[]);
  await writeFile(join(out,'result.json'),JSON.stringify({passed:true,installed:true,version,project,foreignStatus:foreignResponse.status,foreignUiDenied:restoreOnly?null:true,restoreOnly,realQueue:before,realSessionOutcomes:native,queueProjectionUnchanged:true,dispatcherPidUnchanged:true,partialLoading:true,localReadRecovery:true,filter:true,keyboard:true,viewport:null,sizes,checks,writes,errors,network},null,2));
  console.log('PASS installed wishes'+version+' / real queue+SessionManagement outcomes / ownership / maximized GET-only Chrome: '+out);
}catch(error){
  release();await page.screenshot({path:join(out,'failure.png'),fullPage:false}).catch(()=>{});
  const detail=await widget?.evaluate(node=>({text:node.shadowRoot?.textContent,data:node.data,sessions:node.sessions})).catch(()=>null);
  await writeFile(join(out,'failure.json'),JSON.stringify({error:error.stack,writes,errors,checks,network,body:await page.locator('body').innerText().catch(()=>null),detail},null,2));throw error;
}finally{release();await browser.close()}
async function waitSessions(){await page.waitForFunction(node=>!node.readingSessions&&!Object.values(node.sessions).some(row=>row.busy),await widget.elementHandle(),{timeout:60000});}
async function shot(name){await page.screenshot({path:join(out,name),fullPage:false});}
