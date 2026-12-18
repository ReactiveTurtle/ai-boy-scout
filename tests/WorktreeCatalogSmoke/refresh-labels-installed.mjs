import assert from 'node:assert/strict';
import {mkdir,readFile,writeFile} from 'node:fs/promises';
import {join,resolve} from 'node:path';
import {pathToFileURL} from 'node:url';
import {createHash} from 'node:crypto';
import {refreshInterval} from '../../src/Plugins/GitWorktrees/Web/refresh-interval.mjs';
if(!process.env.BOY_SCOUT_VERIFY_SESSION)throw new Error('Use invoke-verify.ps1.');
const out=resolve(process.argv[2]),pkg=resolve(process.argv[3]);await mkdir(out);
const base='http://127.0.0.1:5207',project='37db93da-0111-4b8f-ba22-db7b003d91bb';
const {chromium}=await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE??join(process.env.LOCALAPPDATA,'npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs')));
const browser=await chromium.launchPersistentContext(join(out,'profile'),{channel:'chrome',headless:false,viewport:null,args:['--start-maximized']});
const page=browser.pages()[0],result={checks:[],blockedWrites:[],errors:[],fixturePosts:0};
page.setDefaultTimeout(60000);
page.on('pageerror',error=>result.errors.push(error.message));
const check=(name)=>{result.checks.push(name);console.log('PASS '+name);};
let release;
try{
  await browser.route('**/api/**',route=>{
    if(['GET','HEAD'].includes(route.request().method()))return route.continue();
    result.blockedWrites.push(new URL(route.request().url()).pathname);return route.abort();
  });
  const asset=await page.request.get(base+'/api/plugins/git-worktrees/assets/ui/main.js');assert(asset.ok());
  const sha=b=>createHash('sha256').update(b).digest('hex');
  assert.equal(sha(await asset.body()),sha(await readFile(join(pkg,'ui/main.js'))));check('installed asset matches prepared package');
  await page.goto(`${base}/projects/${project}`,{waitUntil:'domcontentloaded'});
  const widget=page.locator('tg-worktree-catalog'),refresh=widget.locator('.catalog-refresh');
  await widget.locator('[data-observed]').waitFor();await refresh.waitFor();
  await page.waitForFunction(()=>document.querySelector('tg-worktree-catalog')?.catalogIntervalSeconds===30);
  await widget.getByRole('searchbox').fill('');
  await refresh.scrollIntoViewIfNeeded();
  assert.equal(await widget.locator('.pin-hint').count(),0);
  assert(!(await widget.innerText()).includes('Следующее обновление:'));
  assert.equal(await widget.locator('[data-refresh-interval]').innerText(),'Автообновление списка: 30 с');
  assert.equal(await refresh.locator('.tg-button-spinner').count(),0);
  await page.screenshot({path:join(out,'installed-live.png')});check('live simplified labels, actual 30-second catalog interval, no idle loader');
  if(!process.argv.includes('--live-only')){
    const state=await widget.evaluate(w=>({catalog:{loaded:true,updating:false,observedAt:w.observedAt,intervalSeconds:w.catalogIntervalSeconds,snapshot:w.inventory,error:null,storageError:null,nextRefreshAt:w.nextRefreshAt},sizes:{loaded:true,intervalSeconds:1800,snapshot:w.sizes},selection:w.selected}));
    let response=structuredClone(state.catalog),mode='success',heldResolve,heldStarted;
    const pending=()=>new Promise(r=>heldStarted=r);
    await browser.route(`**/api/plugins/git-worktrees/projects/${project}/catalog{,/refresh}`,async route=>{
      if(route.request().method()==='POST')result.fixturePosts++;
      const currentMode=mode,body=structuredClone(response);
      if(currentMode==='held'||currentMode==='held-error'){await new Promise(r=>{release=r;heldStarted?.();});}
      if(currentMode==='error'||currentMode==='held-error')return route.fulfill({status:503,contentType:'application/json',body:JSON.stringify({error:'Controlled catalog unavailable'})});
      return route.fulfill({contentType:'application/json',body:JSON.stringify(body)});
    });
    await browser.route(`**/api/plugins/git-worktrees/projects/${project}/sizes{,/refresh}`,route=>route.fulfill({contentType:'application/json',body:JSON.stringify(state.sizes)}));
    const time=()=>widget.locator('[data-observed]').getAttribute('datetime');
    const ready=()=>page.waitForFunction(()=>!document.querySelector('tg-worktree-catalog').reading&&!document.querySelector('tg-worktree-catalog').refreshPending);
    const originalTime=await time();
    // Let the real 2.5-second background poll start the delayed read, then freeze
    // only this browser's timer so subsequent controlled checks are deterministic.
    mode='held';let started=pending();await started;
    await widget.evaluate(w=>{clearInterval(w.poll);w.poll=null;});
    await widget.getByRole('searchbox').fill(state.catalog.snapshot.worktrees[0].branch?.slice(0,8)??'');
    const before=await widget.evaluate(w=>({value:w.shadowRoot.querySelector('input[type=search]').value,cards:[...w.shadowRoot.querySelectorAll('[data-tree]')].map(e=>e.dataset.tree),scroll:document.querySelector('.page-host').scrollTop}));
    assert(before.cards.length>0);
    assert.equal(await time(),originalTime);
    assert.equal(await refresh.locator('.tg-button-spinner').count(),0);assert(!(await refresh.isDisabled()));
    assert.equal(await widget.locator('.preloader').count(),0);check('delayed real background poll preserves last-good time/data and idle button');
    await page.screenshot({path:join(out,'fixture-background-delayed.png')});
    release();release=null;await ready();
    assert.equal(await widget.getByRole('searchbox').inputValue(),before.value);
    assert.deepEqual(await widget.locator('[data-tree]').evaluateAll(nodes=>nodes.map(e=>e.dataset.tree)),before.cards);
    assert.equal(await page.locator('.page-host').evaluate(e=>e.scrollTop),before.scroll);check('background completion preserves input, rows and scroll');
    mode='error';await widget.evaluate(w=>w.load());await ready();
    assert.equal(await time(),originalTime);assert.equal(await widget.locator('.catalog-read-error').count(),1);
    assert.equal(await widget.getByRole('searchbox').inputValue(),before.value);assert.equal(await widget.locator('.preloader').count(),0);
    await page.screenshot({path:join(out,'fixture-background-error.png')});check('failed background read keeps last-good data/time and local retry');
    mode='held';started=pending();
    await refresh.focus();await refresh.press('Enter');await started;
    assert(await refresh.isDisabled());assert.equal(await refresh.getAttribute('aria-busy'),'true');
    assert.equal(await refresh.locator('.tg-button-spinner').count(),1);assert.equal(await time(),originalTime);
    const posts=result.fixturePosts;await widget.evaluate(w=>{void w.load(true);void w.load(true);});assert.equal(result.fixturePosts,posts);
    await page.screenshot({path:join(out,'fixture-manual-delayed.png')});check('manual Enter uses inline UI-003 loader, unchanged time and duplicate guard');
    release();release=null;await ready();
    assert(!(await refresh.isDisabled()));assert.equal(await refresh.locator('.tg-button-spinner').count(),0);assert.equal(await time(),originalTime);
    assert.equal(await widget.locator('.catalog-read-error').count(),0);
    assert.equal(await widget.locator('.notice').count(),0);
    assert.equal(await widget.evaluate(w=>w.notice),'');check('manual request acknowledgement adds neither a notice nor a new successful observation');
    mode='held-error';started=pending();await refresh.focus();await refresh.press('Space');await started;
    assert(await refresh.isDisabled());assert.equal(await refresh.locator('.tg-button-spinner').count(),1);
    assert.equal(await time(),originalTime);assert.equal(await widget.locator('.notice').count(),0);
    release();release=null;await ready();
    await widget.locator('.catalog-read-error').waitFor();assert.equal(await time(),originalTime);assert(!(await refresh.isDisabled()));
    assert.equal(await widget.locator('.notice').count(),0);
    check('manual Space failure releases button, retains last-good time and retry without an acknowledgement notice');
    mode='success';response.observedAt='2026-12-17T11:30:00Z';response.snapshot.observedAt=response.observedAt;
    await refresh.focus();await refresh.press('Enter');await ready();
    await page.waitForFunction(()=>document.querySelector('tg-worktree-catalog').observedAt==='2026-12-17T11:30:00Z');
    assert.equal(await widget.locator('.catalog-read-error').count(),0);assert.equal(await widget.getByRole('searchbox').inputValue(),before.value);
    assert.equal(await widget.locator('.notice').count(),0);
    check('only confirmed successful observation advances displayed date/time, without a redundant success notice');
    for(const seconds of [60,120,3600,5400,2.5]){
      response.intervalSeconds=seconds;await widget.evaluate(w=>w.load());await ready();
      assert.equal(await widget.locator('[data-refresh-interval]').innerText(),`Автообновление списка: ${refreshInterval(seconds)}`);
    }
    assert.equal(refreshInterval(30),'30 с');assert.equal(refreshInterval(120),'2 мин');assert.equal(refreshInterval(3600),'1 ч');assert.equal(refreshInterval(5400),'90 мин');
    for(const v of [undefined,null,0,-1,'30',Infinity,NaN])assert.equal(refreshInterval(v),null);
    check('seconds/minutes/hours and fractional interval units; sizes interval never substituted');
    await widget.getByRole('searchbox').fill('');
    await widget.evaluate(w=>w.updateComplete);
    await page.locator('.page-host').evaluate(e=>e.scrollTop=400);
    const scroll=await page.locator('.page-host').evaluate(e=>e.scrollTop);assert(scroll>0,'Scroll preservation must exercise a scrolled page');
    await widget.evaluate(w=>w.load());await ready();
    assert.equal(await page.locator('.page-host').evaluate(e=>e.scrollTop),scroll);check('background update preserves nonzero page scroll');
    await refresh.scrollIntoViewIfNeeded();
    await page.emulateMedia({reducedMotion:'reduce'});mode='held';started=pending();await refresh.focus();await refresh.press('Enter');await started;
    assert.equal(await refresh.locator('.tg-button-spinner').evaluate(e=>getComputedStyle(e).animationName),'none');
    release();release=null;await ready();await refresh.focus();
    assert(await refresh.evaluate(e=>e===e.getRootNode().activeElement&&getComputedStyle(e).outlineStyle!=='none'));
    assert.equal(await refresh.evaluate(e=>getComputedStyle(e).fontSize),'14px');check('reduced motion, visible keyboard focus and 14px button');
    await page.screenshot({path:join(out,'fixture-recovered.png')});
  }
  assert.deepEqual(result.blockedWrites,[]);check('no production writes/removals/SM commands/decisions');
}catch(error){result.failure=String(error);await page.screenshot({path:join(out,'failure.png')}).catch(()=>{});throw error;}
finally{release?.();await writeFile(join(out,'result.json'),JSON.stringify(result,null,2));await browser.close();}
