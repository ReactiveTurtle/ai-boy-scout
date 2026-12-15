import assert from 'node:assert/strict';
import {mkdir,readFile,writeFile} from 'node:fs/promises';
import {resolve,join} from 'node:path';
import {pathToFileURL} from 'node:url';
if(!process.env.BOY_SCOUT_VERIFY_SESSION||!process.env.PLAYWRIGHT_MODULE)throw new Error('Use invoke-verify.ps1 and PLAYWRIGHT_MODULE.');
const {chromium}=await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
const base=process.env.TODOGRAPH_URL??'http://127.0.0.1:5207',output=resolve(process.env.WORKTREE_PROFILE_OUTPUT??'artifacts/worktree-loading/compact-actions');
await mkdir(output,{recursive:true});
const browser=await chromium.launch({channel:'chrome',headless:false,args:['--start-maximized']});
const context=await browser.newContext({viewport:null});const page=await context.newPage();page.setDefaultTimeout(30000);
const result={errors:[],writes:[],layouts:[],checks:[]};page.on('pageerror',e=>result.errors.push(e.message));
await context.route('**/api/**',route=>{if(['GET','HEAD','OPTIONS'].includes(route.request().method()))return route.continue();result.writes.push(route.request().url());return route.abort();});
const list=page.locator('tg-worktree-catalog'),cards=list.locator('.worktree-card');
async function settle(){
  await cards.first().waitFor();await list.getByRole('button',{name:'Создать worktree',exact:true}).waitFor();
  await page.waitForFunction(()=>{
    function all(root,selector){return [...root.querySelectorAll(selector),...[...root.querySelectorAll('*')].filter(e=>e.shadowRoot).flatMap(e=>all(e.shadowRoot,selector))];}
    const widgets=all(document,'tg-worktree-remove');return widgets.length>0&&widgets.every(e=>e.queueItems!==null&&!e.queueLoading);
  });await page.evaluate(()=>document.fonts.ready);
}
const ordinary=()=>cards.filter({has:page.getByRole('button',{name:'Удалить worktree…',exact:true})}).first();
async function inspect(name,compact,wide){
  const measurements=await list.evaluate((element,{compact,wide})=>{
    function all(root,selector){return [...root.querySelectorAll(selector),...[...root.querySelectorAll('*')].filter(e=>e.shadowRoot).flatMap(e=>all(e.shadowRoot,selector))];}
    const root=element.shadowRoot,rows=[...root.querySelectorAll('.worktree-card')];
    const box=e=>{const r=e.getBoundingClientRect();return {x:r.x,y:r.y,width:r.width,height:r.height};};
    return {width:innerWidth,overflow:document.documentElement.scrollWidth>innerWidth+1,rows:rows.map(card=>{
      const tools=card.querySelector('.tree-tools'),buttons=[...tools.querySelectorAll(':scope > button')],remove=all(card,'tg-worktree-remove')[0];
      const trigger=remove?.shadowRoot?.querySelector('button[title="Открыть проверку и условия удаления этого worktree"]');
      const bounds=box(card),controls=all(card,'button,a.button,input').filter(e=>e.getClientRects().length&&getComputedStyle(e).visibility!=='hidden');
      return {path:card.dataset.tree,box:bounds,compactSlot:!!tools.querySelector(':scope > tg-contribution-slot[slot-name="repository.row-actions"]'),
        buttons:buttons.map(e=>({label:e.textContent.trim(),font:getComputedStyle(e).fontSize,icon:e.querySelector('.material-symbols-rounded')?.textContent,hidden:e.querySelector('.material-symbols-rounded')?.getAttribute('aria-hidden'),...box(e)})),
        trigger:trigger?box(trigger):null,clipped:controls.filter(e=>{const r=box(e);return r.x<bounds.x-1||r.x+r.width>bounds.x+bounds.width+1;}).map(e=>e.textContent.trim()),
        panels:all(card,'.removal-section').map(e=>box(e)),wide,compact};
    })};
  },{compact,wide});
  assert(!measurements.overflow,`${name}: page overflow`);
  for(const row of measurements.rows){assert.deepEqual(row.clipped,[],`${name}: clipped controls in ${row.path}`);if(!compact)continue;
    assert(row.compactSlot,`${name}: contextual extension must remain in the visible strip`);
    assert.deepEqual(row.buttons.map(b=>b.icon),['account_tree','tag','folder_open']);assert(row.buttons.every(b=>b.font==='14px'&&b.hidden==='true'));
    if(wide&&row.trigger){const tops=[row.trigger,...row.buttons].map(b=>b.y);assert(Math.max(...tops)-Math.min(...tops)<2,`${name}: normal actions must share one top-aligned line`);}
  }
  result.layouts.push({name,...measurements});await page.screenshot({path:join(output,name+'.png'),fullPage:true});return measurements;
}
try{
  const runtimeResponse=await page.request.get(base+'/api/plugins');assert(runtimeResponse.ok());const runtime=await runtimeResponse.json();result.installedVersion=runtime.plugins.find(p=>p.id==='git-worktrees')?.version;assert(result.installedVersion);if(process.env.EXPECTED_WORKTREE_VERSION)assert.equal(result.installedVersion,process.env.EXPECTED_WORKTREE_VERSION);
  const response=await page.request.get(base+'/api/projects');assert(response.ok());const projects=await response.json();
  const project=projects.find(p=>p.id===process.env.WORKTREE_PROFILE_PROJECT)??projects.find(p=>/service.management/i.test(p.name))??projects[0];assert(project);result.projectId=project.id;
  await page.goto(`${base}/projects/${project.id}`);await settle();let baseline;
  if(process.env.WORKTREE_UI_PACKAGE){
    baseline=await inspect('before-wide',false,true);const source=resolve(process.env.WORKTREE_UI_PACKAGE),manifest=JSON.parse(await readFile(join(source,'plugin.json'),'utf8'));assert.equal(manifest.id,'git-worktrees');
    const bundle=await readFile(join(source,'ui/main.js'),'utf8');await context.route('**/api/plugins/git-worktrees/assets/ui/main.js*',route=>route.fulfill({contentType:'text/javascript; charset=utf-8',body:bundle}));
    result.candidate=source;await page.reload();await settle();
  }
  const wide=await inspect('wide',true,true);
  if(baseline){for(const row of wide.rows.filter(r=>r.trigger)){const before=baseline.rows.find(r=>r.path===row.path);assert(row.box.height<before.box.height,`The agreed compact strip must reduce ordinary row height: ${row.path}`);}result.checks.push('ordinary row height reduced against installed baseline');}
  assert(await ordinary().count());const path=await ordinary().getAttribute('data-tree'),card=list.locator('.worktree-card[data-tree='+JSON.stringify(path)+']');result.ordinaryPath=path;
  await page.evaluate(()=>{window.originalClipboard=navigator.clipboard;window.copied=[];Object.defineProperty(navigator,'clipboard',{configurable:true,value:{writeText:async text=>{window.copied.push(text);}}});});
  for(const label of ['Копировать ветку','Копировать хеш']){const button=card.getByRole('button',{name:label,exact:true});await button.focus();await page.keyboard.press('Enter');}
  assert.equal((await page.evaluate(()=>window.copied)).length,2);
  await page.evaluate(()=>Object.defineProperty(navigator,'clipboard',{configurable:true,value:{writeText:async()=>{throw new Error('Fixture clipboard failure');}}}));
  await card.getByRole('button',{name:'Копировать ветку',exact:true}).click();await list.getByRole('alert').filter({hasText:'Не удалось скопировать.'}).waitFor();await page.waitForTimeout(3000);assert(await list.getByRole('alert').filter({hasText:'Не удалось скопировать.'}).isVisible());
  await page.evaluate(()=>Object.defineProperty(navigator,'clipboard',{configurable:true,value:{writeText:async()=>{}}}));await card.getByRole('button',{name:'Копировать ветку',exact:true}).click();assert.equal(await list.getByRole('alert').filter({hasText:'Не удалось скопировать.'}).count(),0);
  result.checks.push('labelled clipboard actions, keyboard activation, error retained across polling and retry');
  await card.getByRole('button',{name:'Удалить worktree…',exact:true}).click();
  const option=card.getByRole('checkbox',{name:'Включая игнорируемые файлы',exact:true});await option.check();await page.waitForTimeout(3000);assert(await option.isChecked());await inspect('form-wide',true,true);
  await card.getByRole('button',{name:'Закрыть проверку удаления',exact:true}).click();result.checks.push('original removal preflight/options remain visible and survive background reads; no deletion submitted');
  const cdp=await context.newCDPSession(page),{windowId}=await cdp.send('Browser.getWindowForTarget');await cdp.send('Browser.setWindowBounds',{windowId,bounds:{windowState:'normal'}});await cdp.send('Browser.setWindowBounds',{windowId,bounds:{width:520,height:1000}});await page.waitForTimeout(400);
  await inspect('narrow',true,false);await card.getByRole('button',{name:'Удалить worktree…',exact:true}).click();await option.waitFor();assert(!await option.isChecked());await inspect('form-narrow',true,false);await card.getByRole('button',{name:'Закрыть проверку удаления',exact:true}).click();
  const folder=card.getByRole('button',{name:'Открыть папку',exact:true});await folder.focus();await page.keyboard.press('Shift+Tab');
  const focus=await card.getByRole('button',{name:'Копировать хеш',exact:true}).evaluate(e=>({active:e.getRootNode().activeElement===e,outline:getComputedStyle(e).outlineStyle}));assert(focus.active&&focus.outline!=='none');result.checks.push('narrow wrapping and visible keyboard focus');
  await cdp.send('Browser.setWindowBounds',{windowId,bounds:{windowState:'maximized'}});await page.evaluate(()=>Object.defineProperty(navigator,'clipboard',{configurable:true,value:window.originalClipboard}));
  await page.reload();await settle();await inspect('final-live',true,true);assert.deepEqual(result.errors,[]);assert.deepEqual(result.writes,[]);result.passed=true;
}catch(error){result.failure=error.stack;try{await page.screenshot({path:join(output,'failure.png'),fullPage:true});}catch{}throw error;}
finally{await writeFile(join(output,'result.json'),JSON.stringify(result,null,2));await browser.close();}
console.log(JSON.stringify({passed:result.passed,checks:result.checks,output},null,2));
