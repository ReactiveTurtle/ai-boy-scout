import assert from 'node:assert/strict';
import {mkdir,writeFile} from 'node:fs/promises';
import {join,resolve} from 'node:path';
import {pathToFileURL} from 'node:url';
if(!process.env.BOY_SCOUT_VERIFY_SESSION)throw new Error('Use invoke-verify.ps1. Installed GET-only UI, no Start/Stop/build/recovery reply.');
const out=resolve(process.argv[2]);await mkdir(out,{recursive:false});
const base='http://127.0.0.1:5207',project='37db93da-0111-4b8f-ba22-db7b003d91bb';
const plugins=await (await fetch(base+'/api/plugins')).json();
assert.equal(plugins.plugins.find(row=>row.id==='service-management-launch')?.version,'2.0.0');
assert(!plugins.plugins.some(row=>row.id==='application-launch'));
const {chromium}=await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE??join(process.env.LOCALAPPDATA,'npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs')));
const browser=await chromium.launch({channel:'chrome',headless:false,args:['--start-maximized']});
const context=await browser.newContext({viewport:null});const page=await context.newPage();
const writes=[],errors=[],checks=[];let current;
try{
  await context.route('**/api/**',route=>{if(!['GET','HEAD','OPTIONS'].includes(route.request().method())){writes.push(route.request().url());return route.abort();}return route.continue();});
  page.on('pageerror',error=>errors.push(error.message));
  await page.goto(`${base}/projects/${project}`,{waitUntil:'domcontentloaded',timeout:60000});
  const catalog=page.locator('tg-worktree-catalog'),search=catalog.getByRole('searchbox',{name:'Поиск worktree'});
  for(const [query,ids] of [['34756',['591eb65a-68bf-4dec-a8d1-3a88af00d58c']],['34846',['e549a401-04bf-4442-823d-dac94ae63cc1','c5d9280b-9e0b-493c-9f48-c71a5fb67ef7']],['35154',['160ff0ba-ac7a-4f17-8caf-356c7ae8f452']]]){
    await search.fill(query);
    current=catalog.locator('.worktree-card[data-tree]').filter({hasText:query}).first().locator('tg-service-management-launch-summary');
    await current.waitFor({timeout:60000});
    const group=current.locator('.indicator-group');await group.waitFor();await group.scrollIntoViewIfNeeded();
    await group.focus();await page.keyboard.press('Space');
    const panel=current.locator('.launch-popover');await panel.waitFor();
    await page.waitForFunction(({node,ids})=>ids.every(id=>node.recovery.entries.some(entry=>entry.operationId===id&&entry.recovery?.state==='Completed'&&entry.recovery.choice==='close')),{node:await current.elementHandle(),ids},{timeout:30000});
    for(const id of ids)await panel.getByText('Исходная попытка: '+id,{exact:true}).waitFor();
    assert.equal(await panel.getByRole('button',{name:'Завершить учёт старой попытки',exact:true}).count(),0);
    if(query==='34756'){
      await page.waitForFunction(node=>node.native?.descriptor?.launchCommands||node.native?.commands||node.state?.services.some(row=>row.native),await current.elementHandle(),{timeout:30000});
      await page.waitForFunction(node=>node.state?.services.length===5&&node.state.services.every(row=>row.native&&row.canStart&&row.state==='NotStarted'),await current.elementHandle(),{timeout:60000});
      assert.deepEqual(await current.locator('.service-dot').evaluateAll(nodes=>nodes.map(node=>node.dataset.component)),['ExtranetApi','ExtranetWeb','InternalApi','PublicApi','nginx']);
      await panel.getByRole('button',{name:'Пересобрать UI',exact:true}).waitFor();
      for(const component of ['ExtranetApi','ExtranetWeb','InternalApi','PublicApi','nginx'])assert((await panel.innerText()).includes(component));
    }
    await page.waitForFunction(node=>{const box=node.getBoundingClientRect();return box.left>=0&&box.top>=0&&box.right<=innerWidth+1&&box.bottom<=innerHeight+1;},await panel.elementHandle(),{timeout:5000});
    await page.screenshot({path:join(out,query+'-command-owner-history.png'),fullPage:false});
    checks.push({query,history:ids,completed:true});await page.keyboard.press('Escape');await panel.waitFor({state:'hidden'});
    assert(await group.evaluate(node=>node.getRootNode().activeElement===node));
  }
  assert.equal(await page.locator('tg-application-launch-summary').count(),0);
  assert.equal(page.viewportSize(),null);assert.deepEqual(writes,[]);assert.deepEqual(errors,[]);
  await writeFile(join(out,'result.json'),JSON.stringify({passed:true,installed:true,ownerVersion:'2.0.0',oldEngineAbsent:true,canonicalControlsVisible:true,originalCompletedHistory:checks,keyboardFocus:true,viewport:null,writes,errors,realServiceManagementStartStopBuild:false},null,2));
  console.log('PASS installed command-only owner / original4history / five indicators / GET-only maximized Chrome: '+out);
}catch(error){
  await page.screenshot({path:join(out,'failure.png'),fullPage:false}).catch(()=>{});
  const detail=await current?.evaluate(node=>({text:node.shadowRoot?.textContent,state:node.state?.services?.map(service=>({name:service.name,state:service.state,native:service.native})),native:node.native?{descriptor:!!node.native.descriptor,commands:!!node.native.commands}:null,recoveryError:node.recovery?.error})).catch(()=>null);
  await writeFile(join(out,'failure.json'),JSON.stringify({error:error.stack,writes,errors,checks,detail},null,2));throw error;
}finally{await browser.close()}
