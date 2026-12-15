import assert from 'node:assert/strict';
import {createServer} from 'node:http';
import {mkdir,readFile,writeFile} from 'node:fs/promises';
import {join,resolve} from 'node:path';
import {pathToFileURL} from 'node:url';
import {createHash} from 'node:crypto';
if(!process.env.BOY_SCOUT_VERIFY_SESSION)throw new Error('Use invoke-verify.ps1');
const out=resolve(process.argv[2]),pkg=resolve(process.argv[3]);await mkdir(out);
const bundle=await readFile(join(pkg,'ui/main.js'));
const font=await readFile('src/TodoGraph.WebApp/public/fonts/material-symbols-rounded-10ecc147.woff2');
const installed=process.argv.includes('--installed');
const project=installed?'37db93da-0111-4b8f-ba22-db7b003d91bb':'11111111-2222-4333-8444-555555555555';
let directory='D:/fixture/worktree',head='a'.repeat(40),branch='feature/example';
let mode='empty',postResponse,payload;const writes=[],gets=[],held=[];let active=0,maxActive=0;
function send(res){res.setHeader('content-type','application/json');if(mode==='error'){res.writeHead(503);res.end(JSON.stringify({message:'Fixture connection unavailable'}));return;}
  const items=mode==='waiting'?[{requestId:payload.requestId,directory,branch,head,state:'Waiting',position:1,permanent:true,deleteBranch:true,archiveOnly:false,archiveWorktree:false}]:[];
  res.end(JSON.stringify({items}));}
const server=createServer(async(req,res)=>{
  if(req.url==='/main.js'){res.setHeader('content-type','text/javascript');res.end(bundle);return;}
  if(req.url==='/icons.woff2'){res.setHeader('content-type','font/woff2');res.end(font);return;}
  if(req.url==='/'){res.setHeader('content-type','text/html; charset=utf-8');res.end(`<!doctype html><html lang="ru"><title>Проверка статуса удаления</title><style>@font-face{font-family:'Material Symbols Rounded';src:url('/icons.woff2')}html{font-size:100%}body{font-family:Arial,sans-serif;background:#f4faf6;margin:0;padding:24px;color:#21352a}h1{font-size:1.5rem}</style><h1>Изолированная проверка диалога</h1><p>Только тестовые ответы. Файлы, ветки и процессы не изменяются.</p><script type="module">import '/main.js';const widget=document.createElement('tg-worktree-remove');widget.context=${JSON.stringify({projectId:project,tree:{path:directory,branch,head,exists:true,available:true,main:false,locked:false}})};document.body.append(widget);</script></html>`);return;}
  if(req.url===`/api/plugins/git-worktrees/projects/${project}/removal-queue`){
    if(req.method==='POST'){let body='';for await(const part of req)body+=part;payload=JSON.parse(body);writes.push({method:req.method,body:payload});postResponse=res;return;}
    assert.equal(req.method,'GET');gets.push(req.url);active++;maxActive=Math.max(maxActive,active);res.once('close',()=>active--);
    if(mode==='held'){held.push(res);return;}send(res);return;
  }
  res.writeHead(404);res.end();
});
await new Promise(r=>server.listen(0,'127.0.0.1',r));const base=`http://127.0.0.1:${server.address().port}`;
const {chromium}=await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE??join(process.env.LOCALAPPDATA,'npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs')));
const browser=await chromium.launchPersistentContext(join(out,'profile'),{channel:'chrome',headless:false,viewport:null,args:['--start-maximized']});
const page=browser.pages()[0],errors=[],blockedWrites=[];page.on('pageerror',e=>errors.push(e.message));
try{
  if(installed){
    const asset=await page.request.get('http://127.0.0.1:5207/api/plugins/git-worktrees/assets/ui/main.js');assert(asset.ok());
    assert.equal(createHash('sha256').update(await asset.body()).digest('hex'),createHash('sha256').update(bundle).digest('hex'),'Installed asset differs from prepared UI');
    await browser.route('**/api/**',async route=>{
      const request=route.request(),url=new URL(request.url());
      if(url.pathname===`/api/plugins/git-worktrees/projects/${project}/removal-queue`){
        // Only this browser profile receives controlled responses. Every command
        // goes to the isolated fixture server, NEVER the running TodoGraph API.
        const response=await route.fetch({url:base+url.pathname,timeout:60000});return route.fulfill({response});
      }
      if(!['GET','HEAD'].includes(request.method())){blockedWrites.push({method:request.method(),path:url.pathname});return route.abort();}
      return route.continue();
    });
  }
  await page.goto(installed?`http://127.0.0.1:5207/projects/${project}`:base,{waitUntil:'domcontentloaded'});
  let widget=installed?page.locator('tg-worktree-remove').filter({has:page.getByRole('button',{name:'Удалить worktree…',exact:true})}).first():page.locator('tg-worktree-remove');
  await widget.getByRole('button',{name:'Удалить worktree…',exact:true}).waitFor();
  if(installed){const tree=await widget.evaluate(w=>w.context.tree);directory=tree.path;head=tree.head;branch=tree.branch;
    const index=await page.locator('tg-worktree-remove').evaluateAll((nodes,path)=>nodes.findIndex(w=>w.context.tree?.path===path),directory);assert(index>=0);widget=page.locator('tg-worktree-remove').nth(index);}
  await widget.getByRole('button',{name:'Удалить worktree…',exact:true}).click();
  const modal=widget.locator('dialog');await modal.getByLabel('Удалить локальную ветку',{exact:true}).check();
  await modal.getByRole('button',{name:'Удалить worktree',exact:true}).click();
  await modal.getByRole('button',{name:'Добавляем в очередь…',exact:true}).waitFor();
  assert.equal(await modal.getByRole('button',{name:'Проверить исходный запрос',exact:true}).count(),0);
  assert.equal(await modal.getByRole('button',{name:'Узнать статус удаления',exact:true}).count(),0);
  await page.screenshot({path:join(out,'sending.png')});
  assert(postResponse);postResponse.writeHead(504,{'content-type':'application/json'});postResponse.end(JSON.stringify({message:'Fixture gateway did not receive confirmation'}));
  const status=modal.getByRole('button',{name:'Узнать статус удаления',exact:true});await status.waitFor();
  assert(!(await modal.innerText()).includes('RequestId'));
  assert(!(await modal.innerText()).includes('Исход не подтверждён'));
  const saved=await widget.evaluate(w=>({key:w.key,value:sessionStorage.getItem(w.key),context:w.context}));
  await page.screenshot({path:join(out,'lost-response.png')});
  await status.press('Enter');await modal.getByText('Команда пока не найдена в очереди.',{exact:false}).waitFor();
  assert(await widget.evaluate(w=>!!w.pending));
  mode='error';await status.press('Space');await modal.getByText('Не удалось прочитать очередь.',{exact:false}).waitFor();
  assert(await widget.evaluate(w=>!!w.pending));
  mode='held';await status.click();await modal.getByRole('button',{name:'Узнаём статус…',exact:true}).waitFor();
  assert(await modal.getByRole('button',{name:'Узнаём статус…',exact:true}).isDisabled());
  const id=payload.requestId;assert(payload.deleteBranch&&payload.permanent);
  // Poll/context refresh may restore the same durable intent as a new JS object.
  await widget.evaluate(w=>{w.pending=JSON.parse(JSON.stringify(w.pending));});
  mode='waiting';for(const res of held.splice(0))send(res);
  await modal.getByText('Удаление в очереди.',{exact:true}).waitFor();
  assert.equal(await widget.evaluate(w=>w.pending),null);
  assert.equal(writes.length,1,'Status checks must never replay the deletion POST');assert.equal(writes[0].body.requestId,id);
  assert.equal(maxActive,1,'Status checking must use the shared single-flight GET queue');
  assert.deepEqual(errors,[]);
  await page.screenshot({path:join(out,'accepted.png')});
  if(!installed){
  // Restore only this fixture's original browser intent, then navigate during a
  // delayed status read. The old response must not resolve another worktree.
  await page.evaluate(saved=>sessionStorage.setItem(saved.key,saved.value),saved);await page.reload();
  const restoredStatus=widget.getByRole('button',{name:'Узнать статус удаления',exact:true});await restoredStatus.waitFor();
  mode='held';await restoredStatus.click();await widget.getByRole('button',{name:'Узнаём статус…',exact:true}).waitFor();
  await widget.evaluate(w=>{w.context={...w.context,tree:{...w.context.tree,path:'D:/fixture/other',branch:'other',head:'b'.repeat(40)}};});
  await page.waitForFunction(()=>document.querySelector('tg-worktree-remove').pending===null);
  mode='waiting';for(const res of held.splice(0))send(res);
  assert.equal(await page.evaluate(saved=>sessionStorage.getItem(saved.key),saved),saved.value);
  await widget.evaluate((w,context)=>{w.context=context;},saved.context);
  await restoredStatus.waitFor();await restoredStatus.click();
  await page.waitForFunction(()=>document.querySelector('tg-worktree-remove').pending===null);
  assert.equal(writes.length,1);assert.deepEqual(errors,[]);
  }
  assert.deepEqual(blockedWrites,[]);
  await writeFile(join(out,'result.json'),JSON.stringify({passed:true,fixtureResponses:true,installed,realDeletions:false,writes,blockedWrites,gets:gets.length,maxActive,errors,checks:['sending hides recovery button','lost response readable','missing retains intent','GET failure retains intent','Enter/Space','duplicate guard','same intent restored as new object','matching queued result clears intent',...(!installed?['reload restores original intent','navigation ignores late status and preserves old intent']:[]),'one fixture initial POST/no replay']},null,2));
  console.log(`PASS ${installed?'installed application/verified served UI asset':'isolated prepared UI'} in visible Chrome; one fixture POST, status GET-only/max1, pending preserved on missing/error, matched receipt. NO real deletion. `+out);
}catch(error){await writeFile(join(out,'failure.json'),JSON.stringify({error:error.stack,writes,gets:gets.length,maxActive,errors},null,2));await page.screenshot({path:join(out,'failure.png')});throw error;}
finally{postResponse?.destroy();for(const res of held)res.destroy();await browser.close();server.closeAllConnections();await new Promise(r=>server.close(r));}
