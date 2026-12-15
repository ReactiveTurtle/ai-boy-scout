const assert = require('node:assert/strict');
const path = require('node:path');
const { build } = require('../../src/TodoGraph.WebApp/node_modules/esbuild');
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
(async () => {
  const root = path.resolve('src/TodoGraph.WebApp');
  const result = await build({ absWorkingDir: root, bundle: true, write: false, format: 'cjs', platform: 'node',
    stdin: { resolveDir: root, contents: `export { TaskDiffLayoutViewModel } from './src/app/pages/task-progress-page/entities/task-diff-layout.view-model';` } });
  const module = { exports: {} }; new Function('module', 'exports', result.outputFiles[0].text)(module, module.exports);
  const VM = module.exports.TaskDiffLayoutViewModel;
  const entries = new Map(); let fail = false;
  global.localStorage = { getItem: key => entries.get(key) ?? null, setItem: (key, value) => { if (fail) throw Error('Fixture quota'); entries.set(key, value); },
    removeItem: key => { if (fail) throw Error('Fixture unavailable'); entries.delete(key); } };
  const vm = new VM(); vm.measure(1200, 800);
  assert.equal(vm.wide(), true); assert.equal(vm.height(), 776); assert.equal(vm.treeRatio(), 25);
  vm.resize([90, 10]); assert.equal(vm.treeRatio(), vm.maxTree()); assert(vm.treeRatio() <= 60);
  assert.equal(new VM().treeRatio() > 0, true);
  vm.measure(800, 800); assert(vm.codeRatio() / 100 * (800 - 12) >= 359.9);
  vm.resize([0, 100]); assert(vm.treeRatio() / 100 * (800 - 12) >= 199.9);
  vm.resize([NaN, NaN]); assert(Number.isFinite(vm.treeRatio()));
  vm.measure(500, 800); assert.equal(vm.wide(), false); assert.equal(vm.height(), null);
  vm.measure(1200, 200); assert.equal(vm.wide(), false);
  fail = true; vm.reset(); vm.measure(1200, 800); assert.equal(vm.treeRatio(), 25); vm.resize([35, 65]); assert.equal(vm.treeRatio(), 35);
  fail = false; entries.set('todograph:diff-layout:v1', '{broken'); const corrupted = new VM(); corrupted.measure(1200, 800); assert.equal(corrupted.treeRatio(), 25);
  console.log('PASS Diff layout VM: bounded width/height, code/tree minima, corrupt/unavailable storage, reset and responsive fallback.');
})().catch(error => { console.error(error); process.exitCode = 1; });
