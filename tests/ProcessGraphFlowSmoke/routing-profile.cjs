const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const http = require('node:http');
const { build } = require('../../src/TodoGraph.WebApp/node_modules/esbuild');
const { chromium } = require(process.argv[2] || 'C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/node_modules/playwright');

(async () => {
  assert.ok(process.env.BOY_SCOUT_VERIFY_SESSION, 'Run through invoke-verify.ps1');
  const root = path.resolve(__dirname, '../../src/TodoGraph.WebApp');
  const variant = 'current';
  const workerBundle = await build({ absWorkingDir: root, bundle: true, write: false, format: 'esm', platform: 'browser',
    plugins: [{ name: 'routing-phase-timing', setup(builder) {
      builder.onLoad({ filter: /process-graph-routing\.engine\.ts$/ }, async ({ path: file }) => {
        let contents = await fs.readFile(file, 'utf8');
        for (const [line, phase] of [
          [contents.match(/const initial = this\.routeNative\([^;]+;/)?.[0], 'native-all'],
          ['const paths = this.routeNative(nodes, edges, sides);', 'native-fixed'],
          ['const routes = decorateGraphRoutes(nodes, edges, paths, this.lastRoutes, font, labels);', 'labels'],
        ]) {
          assert.ok(line && contents.includes(line), 'Unknown profiling boundary: ' + phase);
          contents = contents.replace(line, `const started_${phase.replace('-', '_')} = performance.now(); ${line}
            postMessage({ type: 'phase', phase: '${phase}', duration: performance.now() - started_${phase.replace('-', '_')} });`);
        }
        return { contents, loader: 'ts' };
      });
    } }],
    stdin: { resolveDir: root, contents: `import { ProcessGraphRoutingEngine } from './src/app/pages/process-page/entities/process-graph-routing.engine';
      const engine = new ProcessGraphRoutingEngine();
      onmessage = async ({ data }) => { try {
        if (data.type === 'initialize') { await engine.initialize(); postMessage({type:'ready'}); return; }
        const start = performance.now(); const routes = engine.route(data.nodes, data.edges, data.font, data.labels);
        const segments = [...routes].map(([id, route]) => ({ id, segments: route.points.slice(1).map((point,index)=>({ a:route.points[index], b:point, index, last:index===route.points.length-2 })) }));
        let shared=0; const sharedDetails=[];
        for(let one=0;one<segments.length;one++)for(let two=one+1;two<segments.length;two++)for(const a of segments[one].segments)for(const b of segments[two].segments){
          let overlaps=false;
          if(Math.abs(a.a.y-a.b.y)<.01&&Math.abs(b.a.y-b.b.y)<.01&&Math.abs(a.a.y-b.a.y)<.01&&Math.min(Math.max(a.a.x,a.b.x),Math.max(b.a.x,b.b.x))-Math.max(Math.min(a.a.x,a.b.x),Math.min(b.a.x,b.b.x))>40)overlaps=true;
          if(Math.abs(a.a.x-a.b.x)<.01&&Math.abs(b.a.x-b.b.x)<.01&&Math.abs(a.a.x-b.a.x)<.01&&Math.min(Math.max(a.a.y,a.b.y),Math.max(b.a.y,b.b.y))-Math.max(Math.min(a.a.y,a.b.y),Math.min(b.a.y,b.b.y))>40)overlaps=true;
          if(overlaps){shared++;if(sharedDetails.length<12)sharedDetails.push({one:data.edges.find(edge=>edge.id===segments[one].id).label,two:data.edges.find(edge=>edge.id===segments[two].id).label,a,b});}
        }
        const byId=new Map(data.nodes.map(node=>[node.id,node])); const anchors=[]; let detached=0;
        for(const edge of data.edges){const points=routes.get(edge.id).points;
          for(const [nodeId,point] of [[edge.sourceId,points[0]],[edge.targetId,points.at(-1)]]){
            const node=byId.get(nodeId); anchors.push(nodeId+':'+point.x.toFixed(3)+':'+point.y.toFixed(3));
            if(point.x<node.x-.1||point.x>node.x+238.1||point.y<node.y-.1||point.y>node.y+144.1||Math.min(Math.abs(point.x-node.x),Math.abs(point.x-node.x-238),Math.abs(point.y-node.y),Math.abs(point.y-node.y-144))>.1)detached++;
          }
        }
        postMessage({ type:'done', duration:performance.now()-start, shared, sharedDetails, duplicateAnchors:anchors.length-new Set(anchors).size, detached, routes });
      } catch(error) { postMessage({type:'error', message:String(error)}); } };` } });
  const pageBundle = await build({ absWorkingDir: root, bundle: true, write: false, format: 'iife', platform: 'browser',
    stdin: { resolveDir: root, contents: `
      import { buildProcessGraph } from './src/app/pages/process-page/entities/process-graph.view-model';
      import { automaticGraphSpacing } from './src/app/pages/process-page/entities/process-graph-routing';
      import { GraphLabelMeasurement } from './src/app/pages/process-page/entities/process-graph-label-measurement';
      window.profileRouting = async (process, positions) => {
        const measurement = new GraphLabelMeasurement(document, getComputedStyle(document.querySelector('.font')));
        let job; let labels;
        buildProcessGraph(process, {}, positions, (nodes, edges) => {
          job = {nodes, edges, labels, font:measurement.font};
          return new Map(edges.map(edge=>[edge.id,{...edge,points:[]}]));
        }, (edges, ids, layout) => {
          labels = new Map(edges.map(edge=>[edge.id, measurement.layout(edge.label)]));
          return automaticGraphSpacing(ids, edges, labels, layout);
        }, 'compact');
        measurement.dispose();
        const worker = new Worker('/worker.js',{type:'module'}); const phases=[];
        try {
          await new Promise((resolve,reject)=>{worker.onmessage=({data})=>data.type==='ready'?resolve():reject(data);worker.postMessage({type:'initialize'});});
          return await new Promise((resolve,reject)=>{
            const timeout=setTimeout(()=>reject(new Error('routing exceeded 90 seconds')),90000);
            worker.onmessage=({data})=>{
              if(data.type==='phase'){phases.push(data);console.log(JSON.stringify(data));}
              if(data.type==='done'){clearTimeout(timeout);resolve({phases,duration:data.duration,shared:data.shared,sharedDetails:data.sharedDetails,duplicateAnchors:data.duplicateAnchors,detached:data.detached,nodes:job.nodes.length,edges:job.edges.length});}
              if(data.type==='error'){clearTimeout(timeout);reject(data);}
            };
            worker.postMessage(job);
          });
        } finally {worker.terminate();}
      };` } });
  const wasm = await fs.readFile(path.join(root, 'node_modules/libavoid-js/dist/libavoid.wasm'));
  const server = http.createServer((request, response) => {
    if (request.url === '/worker.js') return response.writeHead(200, { 'Content-Type': 'text/javascript' }).end(workerBundle.outputFiles[0].text);
    if (request.url === '/routing/libavoid.wasm') return response.writeHead(200, { 'Content-Type': 'application/wasm' }).end(wasm);
    response.writeHead(200, { 'Content-Type': 'text/html' }).end('<style>body{font-family:Inter,ui-sans-serif,system-ui,sans-serif}.font{font-size:.875rem;line-height:1.5}</style><p class="font">Переход</p>');
  });
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
  const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  try {
    const page = await browser.newPage({ viewport: null });
    page.on('console', message => console.log(message.text()));
    await page.goto(`http://127.0.0.1:${server.address().port}`); await page.addScriptTag({ content: pageBundle.outputFiles[0].text });
    const current = (await fetch('http://127.0.0.1:5207/api/processes').then(response => response.json()))[0];
    const results = [];
    const specified = process.argv[4] && !process.argv[4].startsWith('--') ? process.argv[4].split(',') : null;
    const scenarios = specified || ['clean', 'old-flow', 'old-horizontal', 'old-grid', 'self-loops', 'only-self-loop'];
    for (const scenario of scenarios) {
      let positions = {};
      if (scenario.startsWith('old-')) {
        const probe = JSON.parse(await fs.readFile(path.resolve(__dirname, `../../artifacts/process-graph-loading/${scenario}.json`), 'utf8'));
        positions = JSON.parse(Object.values(probe.storage)[0]);
      }
      let definition = current;
      if (scenario.includes('self-loop')) {
        const stage = (id, position, transitions) => ({ id, position, title: id, workflow: transitions ? { requiresApproval:false, fields:[], actions:[], transitions } : null });
        const transition = (id, targetStageId, requiresCompletion) => ({ id, targetStageId, label:id, requiresCompletion });
        const b = stage('b', 1, [transition('next','c',true),transition('again','b',false),transition('again-two','b',false),transition('revise','a',false),transition('finish',null,true)]);
        definition = {...current,blocks:[{...current.blocks[0],stages:scenario==='only-self-loop'?[stage('b',0,[transition('again','b',false)])]:[stage('a',0),b,stage('c',2)]}]};
      }
      try {
        const result = await page.evaluate(({ current, positions }) => window.profileRouting(current, positions), { current: definition, positions });
        results.push({ variant, scenario, ...result }); console.log(JSON.stringify({ variant, scenario, ...result, sharedDetails: result.sharedDetails?.slice(0, 2) }));
      } catch (error) { results.push({ scenario, error: String(error) }); console.log(scenario, String(error)); }
    }
    await fs.writeFile(path.resolve(__dirname, `../../artifacts/process-graph-loading/profile-${variant}.json`), JSON.stringify(results, null, 2));
    if (process.argv.includes('--verify')) for (const result of results) {
      assert.equal(result.error, undefined, result.scenario);
      assert.equal(result.shared, 0, result.scenario + ': shared routes');
      assert.equal(result.duplicateAnchors, 0, result.scenario + ': duplicate attachment points');
      assert.equal(result.detached, 0, result.scenario + ': detached ends');
      assert.ok(result.duration < 10000, result.scenario + ': routing exceeds 10 seconds');
    }
  } finally { await browser.close(); await new Promise(resolve => server.close(resolve)); }
})().catch(error => { console.error(error); process.exitCode = 1; });
