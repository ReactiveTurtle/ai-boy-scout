import assert from 'node:assert/strict';
import {readFile} from 'node:fs/promises';
import test from 'node:test';
import vm from 'node:vm';
import {refreshInterval} from '../../src/Plugins/GitWorktrees/Web/refresh-interval.mjs';

// Exercise the actual owner method without replacing its refresh logic.
const source=await readFile(new URL('../../src/Plugins/GitWorktrees/Web/catalog.mjs',import.meta.url),'utf8');
const method=source.slice(source.indexOf('  async load(force=false)'),source.indexOf('  async loadSizes('));
const Catalog=vm.runInNewContext(`(class {${method}})`,{refreshInterval,samePath:(a,b)=>a===b,localStorage:{setItem(){}}});

for(const force of [false,true])for(const fail of [false,true])test(`${force?'manual':'background'} delayed ${fail?'failure':'success'} stays quiet`,async()=>{
  const widget=new Catalog();
  const oldSnapshot={repositoryPath:'fixture',worktrees:[]};
  Object.assign(widget,{projectId:'fixture',context:{repositoryPath:'fixture'},isConnected:true,loaded:true,inventory:oldSnapshot,observedAt:'2026-12-17T10:00:00Z',notice:'',requestUpdate(){},watchPins(){},loadSizes(){}});
  let release,calls=0;
  widget.request=()=>{calls++;return new Promise((resolve,reject)=>{release=()=>fail?reject(new Error('Controlled refresh failure')):resolve({loaded:true,snapshot:{...oldSnapshot},observedAt:'2026-12-18T10:00:00Z',intervalSeconds:30,updating:false});});};
  const pending=widget.load(force);
  assert.equal(widget.observedAt,'2026-12-17T10:00:00Z');
  assert.equal(widget.inventory,oldSnapshot);
  assert.equal(widget.notice,'');
  assert.equal(!!widget.refreshPending,force);
  await widget.load(force);assert.equal(calls,1,'duplicate request is suppressed');
  release();await pending;
  assert.equal(widget.notice,'','no acknowledgement or replacement notification');
  assert.equal(widget.reading,false);assert.equal(!!widget.refreshPending,false);
  assert.equal(widget.observedAt,fail?'2026-12-17T10:00:00Z':'2026-12-18T10:00:00Z');
  assert.equal(widget.readError,fail?'Controlled refresh failure':'');
  if(fail)assert.equal(widget.inventory,oldSnapshot);
});
