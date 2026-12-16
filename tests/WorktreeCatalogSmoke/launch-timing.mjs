import {pathToFileURL} from 'node:url';
import {join} from 'node:path';
import {mkdtemp} from 'node:fs/promises';
if(!process.env.BOY_SCOUT_VERIFY_SESSION)throw Error('Use invoke-verify');
const {chromium}=await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE??join(process.env.LOCALAPPDATA,'npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs')));
const dir=await mkdtemp(join(process.env.LOCALAPPDATA,'Temp/opencode/launch-time-'));
const browser=await chromium.launchPersistentContext(dir,{channel:'chrome',headless:false,viewport:null,args:['--start-maximized'],serviceWorkers:'block'});
try{
const page=browser.pages()[0],reqs=new Map(),first=new Map(),origin='http://127.0.0.1:5207';
await browser.route('**/*',r=>r.request().method()==='GET'&&new URL(r.request().url()).origin===origin?r.continue():r.abort());
const start=Date.now(),now=()=>Date.now()-start;
page.on('request',r=>{const url=new URL(r.url());if(url.pathname.startsWith('/api/'))reqs.set(r,{path:url.pathname.replace(/[a-f0-9-]{36}/g,'id'),start:now()})});
page.on('requestfinished',r=>{const row=reqs.get(r);if(row)Object.assign(row,{ms:now()-row.start,wait:Math.round(r.timing().responseStart-r.timing().requestStart)})});
page.on('requestfailed',r=>{const row=reqs.get(r);if(row)row.failed=now()-row.start});
await page.goto(origin+'/projects/37db93da-0111-4b8f-ba22-db7b003d91bb',{waitUntil:'domcontentloaded'});
const cards=page.locator('tg-worktree-catalog .worktree-list > article'),widgets=cards.locator('tg-application-launch-summary');
let last='';
while(now()<26000){
 const states=await widgets.evaluateAll(ws=>ws.map(w=>[w.directory,w.shadowRoot?.querySelectorAll('.indicator-group > *').length,!!w.state,!!w.readError]));
 const summary=[await cards.count(),states.length,states.filter(s=>s[1]===5).length,states.filter(s=>s[2]).length,states.filter(s=>s[3]).length].join('/');
 if(summary!==last){console.log(now(),'cards/widgets/five/state/errors',summary);last=summary}
 await page.waitForTimeout(250);
}
for(const r of reqs.values()){if(!first.has(r.path))first.set(r.path,[]);first.get(r.path).push(r)}
for(const [path,rs] of first)if(rs.length>3||/launch|application|catalog|observ/.test(path))console.log(path,rs.length,'first',rs[0].start,'completed',rs.filter(r=>r.ms).length,'failed',rs.filter(r=>r.failed).length,'ms/waitForHeaders',rs.slice(0,10).map(r=>`${r.ms??r.failed??'…'}/${r.wait??'-'}`).join(' '));
}finally{await browser.close()}
