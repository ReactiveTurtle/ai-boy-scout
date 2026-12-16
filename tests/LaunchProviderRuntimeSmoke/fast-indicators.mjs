import assert from 'node:assert/strict';
import {join} from 'node:path';
import {pathToFileURL} from 'node:url';
if(!process.env.BOY_SCOUT_VERIFY_SESSION)throw Error('Use invoke-verify');
const [origin,project,directory,out]=process.argv.slice(2);
const url=`${origin}/api/projects/${project}/worktree/application`;
const {chromium}=await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE??join(process.env.LOCALAPPDATA,'npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs')));
const chrome=await chromium.launchPersistentContext(join(out,'profile'),{channel:'chrome',headless:false,viewport:null,args:['--start-maximized']});
const page=chrome.pages()[0],errors=[],writes=[];
let details=0,reads=0,active=0,maxActive=0;
const slow=Promise.withResolvers(),panel=Promise.withResolvers();
try{
  page.on('pageerror',err=>errors.push(err.message));
  await chrome.route('**/*',async r=>{
    const request=r.request(),u=new URL(request.url());
    if(u.origin!==origin||request.method()!=='GET'){writes.push(u.pathname);return r.abort()}
    if(u.pathname==='/fixture/dots')return r.fulfill({contentType:'text/html',body:`<!DOCTYPE html><meta charset="utf-8"><style>body{font-family:Arial,sans-serif}</style><h2>Проверка запуска · тестовые копии</h2>`});
    if(request.url().startsWith(url+'/indicators?')){
      reads++;active++;maxActive=Math.max(maxActive,active);
      try {if(reads===1)await slow.promise;await r.fulfill({response:await r.fetch()});}finally{active--}return;
    }
    if(request.url().startsWith(url+'?')){details++;await panel.promise;}
    await r.continue();
  });
  await page.goto(origin+'/fixture/dots');
  const start=Date.now();
  await page.evaluate(async({project,directory})=>{
    await import('/api/plugins/application-launch/assets/ui/main.js');
    for(let i=0;i<9;i++){
      const el=document.createElement('tg-application-launch-summary');
      const path=i?`${directory}-${i}`:directory;
      el.context={projectId:project,directory:path,tree:{path,available:true,exists:true}};
      const row=document.createElement('p');row.append(`Копия ${i+1} `,el);document.body.append(row);
    }
  },{project,directory});
  const widgets=page.locator('tg-application-launch-summary');
  await widgets.nth(1).locator('.service-dot').nth(4).waitFor({timeout:10000});
  const firstMs=Date.now()-start;
  assert.equal(await widgets.first().locator('.service-dot').count(),0);assert.equal(details,0);
  slow.resolve();await widgets.locator('.service-dot').nth(44).waitFor();
  const allMs=Date.now()-start;
  assert.equal(new Set(await widgets.evaluateAll(els=>els.map(w=>w.indicators.directory))).size,9);
  assert.equal(details,0);assert(maxActive<=3);
  await widgets.first().locator('.indicator-group').press('Enter');
  await page.getByText('Проверяем доступные действия…').waitFor();
  assert.equal(await widgets.locator('.service-dot').count(),45);
  panel.resolve();await page.waitForFunction(()=>!!document.querySelector('tg-application-launch-summary').state);
  assert.equal(details,1);await page.keyboard.press('Escape');
  const state=await (await page.request.get(origin+'/fixture/state')).json();assert.equal(state.callbacks,0);assert.equal(state.workspaces,0);
  assert.deepEqual(errors,[]);assert.deepEqual(writes,[]);
  console.log({firstMs,allMs,reads,maxActive,details,output:out});
}finally{slow.resolve();panel.resolve();await chrome.close()}
