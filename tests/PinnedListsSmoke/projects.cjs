const assert = require('node:assert/strict');
const path = require('node:path');
const { build } = require('../../src/TodoGraph.WebApp/node_modules/esbuild');
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
(async () => {
  const values = new Map(); let failWrite = false;
  global.window = new EventTarget(); window.localStorage = { getItem: key => values.get(key) ?? null, setItem: (key, value) => { if (failWrite) throw new Error('quota'); values.set(key, value); }, removeItem: key => { if (failWrite) throw new Error('denied'); values.delete(key); } };
  const root = path.resolve('src/TodoGraph.WebApp');
  const built = await build({ absWorkingDir: root, bundle: true, write: false, format: 'cjs', platform: 'node', stdin: { resolveDir: root,
    contents: `import '@angular/compiler'; export { ProjectsViewModel } from './src/app/pages/projects-page/entities/projects.view-model';` } });
  const module = { exports: {} }; new Function('module', 'exports', 'require', built.outputFiles[0].text)(module, module.exports, require);
  const VM = module.exports.ProjectsViewModel;
  let listCalls = 0, navigation = []; const source = [{ id: 'a', name: 'Alpha', fullPath: 'C:/a' }, { id: 'b', name: 'Beta', fullPath: 'C:/b' }, { id: 'c', name: 'Gamma', fullPath: 'C:/c' }];
  const api = { listProjects: async () => { listCalls++; return source; } }, router = { navigate: async value => { navigation.push(value); return true; } };
  const vm = new VM(api, router); await vm.load(); assert(vm.pinsReady());
  vm.setProjectName('Unsaved project draft'); vm.openCreateForm();
  vm.togglePin('c'); assert.deepEqual(vm.projects().map(row => row.id), ['c', 'a', 'b']); assert(vm.projects()[0].pinned); assert(vm.pinMessage());
  vm.togglePin('b'); assert.deepEqual(vm.projects().map(row => row.id), ['b', 'c', 'a'], 'Original order within pinned group changed');
  vm.togglePin('c'); assert.deepEqual(vm.projects().map(row => row.id), ['b', 'a', 'c']);
  assert.equal(vm.projectName(), 'Unsaved project draft'); assert.equal(listCalls, 1, 'Pin triggered API'); assert.equal(navigation.length, 0, 'Pin opened project');
  const second = new VM(api, router); await second.load(); assert(second.projects()[0].pinned); assert.equal(second.projects()[0].id, 'b');
  failWrite = true; vm.togglePin('b'); assert(vm.pinError()); assert.equal(vm.projects()[0].id, 'b'); assert.equal(vm.pinMessage(), '');
  vm.openProject('a'); assert.deepEqual(navigation[0], ['/projects', 'a'], 'Preference error blocked navigation');
  failWrite = false; vm.retryPins(); assert.equal(vm.pinError(), null); vm.togglePin('b'); assert.deepEqual(second.projects().map(row => row.id), ['a', 'b', 'c'], 'Same-origin instance did not update');
  vm.dispose(); second.dispose();
  console.log('PASS project cards: stable pinned groups, reload/multi-instance sync, no API or navigation on pin, draft retained, failed save/retry, independent navigation.');
})().catch(error => { console.error(error); process.exitCode = 1; });
