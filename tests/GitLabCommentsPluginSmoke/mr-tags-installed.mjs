import { pathToFileURL } from 'node:url';
import { resolve } from 'node:path';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1');
const {chromium} = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA,'npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs')));
const project = process.argv[2] ?? '37db93da-0111-4b8f-ba22-db7b003d91bb';
const base='http://127.0.0.1:5207';
const browser = await chromium.launch({channel:'chrome',headless:false,args:['--start-maximized']});
try {
  const page=await browser.newPage({viewport:null});
  const catalog=await (await fetch(`${base}/api/plugin-catalog?projectId=${project}`)).json();
  for(const p of catalog.plugins.filter(p=>p.id.startsWith('gitlab-'))) console.log(p.id,p.version,p.available);
  page.setDefaultTimeout(90000);
  await page.goto(`${base}/projects/${project}`,{waitUntil:'commit'});
  if(process.argv[3]) await page.locator('tg-worktree-catalog').getByRole('searchbox',{name:'Поиск worktree'}).fill(process.argv[3]);
  const tags=page.locator('tg-worktree-catalog tg-gitlab-mr-tag');
  await tags.first().waitFor({state:'attached'});
  const link=tags.locator('a').first();
  await link.waitFor({timeout:30000}).catch(()=>{});
  if(await link.count()) await link.scrollIntoViewIfNeeded();
  console.log('MR links',await tags.locator('a').allTextContents(),'errors',await tags.evaluateAll(ts=>ts.filter(t=>t.error).map(t=>t.error).slice(0,2)));
  await page.screenshot({path:'artifacts/gitlab-comments/mr-tags-installed.png'});
  if(!await link.count()) process.exitCode=1;
} finally { await browser.close(); }
