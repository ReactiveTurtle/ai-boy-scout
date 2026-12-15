const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const ts = require(path.resolve('src/TodoGraph.WebApp/node_modules/typescript'));
// Exercise the real graph author, not a test reimplementation of its serialization.
const script = fs.readFileSync('src/TodoGraph.WebApp/src/app/pages/process-page/entities/process-source.ts', 'utf8');
const js = ts.transpileModule(script, { compilerOptions: { module: ts.ModuleKind.CommonJS, target: ts.ScriptTarget.ES2022 } }).outputText;
const exported = {}; new Function('exports', js)(exported);
const dto = JSON.parse(fs.readFileSync(process.argv[2], 'utf8'));
const source = exported.writeProcessSource(dto);
const headers = [...source.matchAll(/^<!-- todograph:stage (.+) -->$/gm)].map(m => JSON.parse(m[1]));
assert.deepEqual(headers.map(s => s.rules ?? []), dto.blocks.flatMap(b => b.stages.map(s => s.rules)));
dto.blocks[0].stages[0].title += ' — graph edit';
const edited = exported.writeProcessSource(dto);
fs.writeFileSync(process.argv[3], edited);
for (const block of dto.blocks) for (const stage of block.stages) stage.rules = [];
assert(!exported.writeProcessSource(dto).includes('"rules"'), 'Unconfigured authoring retains historical marker shape');
console.log('PASS: actual TypeScript graph author retains stage rules and omits empty historical metadata.');
