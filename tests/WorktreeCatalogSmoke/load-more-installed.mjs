import assert from 'node:assert/strict';
import { mkdir } from 'node:fs/promises';
import { join,resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1');
const out=resolve(process.argv[2]); await mkdir(out);
const {chromium}=await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE??join(process.env.LOCALAPPDATA,'npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs')));
const browser=await chromium.launchPersistentContext(join(out,'profile'),{channel:'chrome',headless:false,viewport:null,args:['--start-maximized']});
const page=browser.pages()[0],writes=[];
try {
  await browser.route('**/api/**',route=>{if(route.request().method()==='GET')return route.continue();writes.push(route.request().method());return route.abort();});
  await page.goto('http://127.0.0.1:5207/projects/37db93da-0111-4b8f-ba22-db7b003d91bb',{waitUntil:'domcontentloaded'});
  const widget=page.locator('tg-worktree-catalog'),cards=widget.locator('.worktree-list > article'),more=widget.getByRole('button',{name:'Загрузить ещё',exact:true});
  await more.waitFor(); assert.equal(await cards.count(),10);
  const count=async()=>console.log(await widget.locator('.selection').innerText());await count();
  const search=widget.getByRole('searchbox');
  const hidden=await widget.evaluate(w=>w.inventory.worktrees.find(t=>t.branch&&![...w.shadowRoot.querySelectorAll('[data-tree]')].some(n=>n.dataset.tree===t.path))?.branch);
  assert(hidden);await search.fill(hidden);await cards.filter({hasText:hidden}).first().waitFor();await search.fill('');await more.waitFor();
  await more.scrollIntoViewIfNeeded(); await page.screenshot({path:join(out,'more.png')});
  for(let turn=0;turn<10 && await more.count();turn++) {
    const n=await cards.count();await more.press('Enter');await cards.nth(n).waitFor();
    assert(await cards.nth(n).evaluate(el=>el===el.getRootNode().activeElement));
    const next=await cards.count();assert(next>n&&next<=n+10);await count();
  }
  assert.equal(await more.count(),0);assert.deepEqual(writes,[]);console.log('PASS hidden search, bounded reveal, focus, GET-only');
} catch(e){await page.screenshot({path:join(out,'error.png')});throw e;}finally{await browser.close();}
