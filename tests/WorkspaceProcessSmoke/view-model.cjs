const assert = require('node:assert/strict');
const path = require('node:path');
const { build } = require('../../src/TodoGraph.WebApp/node_modules/esbuild');
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
(async () => {
  const root = path.resolve('src/TodoGraph.WebApp');
  const built = await build({ absWorkingDir: root, bundle: true, write: false, format: 'cjs', platform: 'node', stdin: { resolveDir: root,
    contents: `import '@angular/compiler'; export { WorktreeWorkViewModel } from './src/app/pages/worktree-page/entities/worktree-work.view-model';` } });
  const module = { exports: {} }; new Function('module', 'exports', 'require', built.outputFiles[0].text)(module, module.exports, require);
  const { WorktreeWorkViewModel: VM } = module.exports;
  const storage = new Map();
  global.sessionStorage = { getItem: key => storage.get(key) ?? null, setItem: (key, value) => storage.set(key, value), removeItem: key => storage.delete(key) };
  const until = async predicate => { for (let i = 0; i < 200; i++) { if (predicate()) return; await new Promise(resolve => setImmediate(resolve)); } throw new Error('VM did not settle'); };
  const view = (id, revision = 0) => ({ context: { id, revision, description: id }, run: null, legacyHistory: [] });
  let address = 'A', release;
  const reads = [];
  const switched = new VM({ read: async (_project, directory) => { reads.push(directory); return directory === 'A' ? new Promise(resolve => release = resolve) : view(directory); } }, 'project', () => address, () => true);
  switched.activate(); address = 'B'; switched.activate(); release(view('A'));
  await until(() => switched.context()?.id === 'B'); assert.deepEqual(reads, ['A', 'B']); switched.dispose();

  const submitted = []; let latest = view('workspace', 3), lose = true;
  const api = { read: async () => latest, mutate: async (_project, request) => {
    submitted.push(structuredClone(request)); if (lose) { lose = false; throw new Error('Reply lost after commit'); }
    return { requestId: request.request.requestId, workspaceId: 'workspace', runId: null, revision: 4 };
  } };
  const first = new VM(api, 'project', () => 'A', () => true); await first.refresh();
  first.editDescription('Exact human draft'); latest = view('workspace', 4); await first.refresh();
  await first.saveDescription(); assert.equal(submitted[0].request.expectedRevision, 3, 'Polling cannot silently rebase a dirty description');
  assert(first.uncertain()); first.dispose();
  const resumed = new VM(api, 'project', () => 'B', () => true);
  assert(resumed.uncertain()); assert.equal(resumed.pendingDirectory(), 'A'); await resumed.retry();
  assert.deepEqual(submitted[0], submitted[1], 'Lost reply recovery uses the original address/RequestId/payload even in another worktree');
  assert.equal(storage.size, 0); resumed.dispose();

  let ack, sends = 0;
  const lateApi = { read: async () => view('workspace'), mutate: async (_project, mutation) => {
    const receipt = { requestId: mutation.request.requestId, workspaceId: 'workspace', runId: null, revision: 1 };
    sends++; if (sends === 1) return new Promise(resolve => ack = () => resolve(receipt));
    if (sends === 2) return receipt;
    throw new Error('Newer request outcome lost');
  } };
  const oldPage = new VM(lateApi, 'late-project', () => 'A', () => true); await oldPage.refresh(); oldPage.editDescription('Old request');
  const oldSend = oldPage.saveDescription(); await until(() => sends === 1); oldPage.dispose();
  const newPage = new VM(lateApi, 'late-project', () => 'A', () => true); await newPage.retry();
  newPage.editDescription('New request'); await newPage.saveDescription(); const savedNew = [...storage.values()][0];
  ack(); await oldSend; assert.equal([...storage.values()][0], savedNew, 'Disposed page acknowledgement cannot erase newer recovery request');
  newPage.dispose(); storage.clear();

  latest = { ...view('workspace'), run: { id: 'run', status: 'WaitingForUser', currentStageExecutionId: 'execution', pendingInteractionId: 'wait', taskLog: [], artifacts: [], stages: [], stageExecutions: [] } };
  let failRead = false, commands = 0;
  const command = new VM({ read: async () => { if (failRead) throw new Error('offline'); return latest; }, command: async () => { commands++; throw new Error('Unknown command outcome'); } }, 'project', () => 'A', () => true);
  await command.refresh(); command.response.set('Scoped response'); command.setValue('field', 'old value'); command.selectArtifact('old-document', true);
  await command.command('user-response'); assert(command.commandUncertain()); assert.equal(command.canAct(), false);
  await command.command('user-response'); assert.equal(commands, 1, 'Uncertain command is not repeated');
  failRead = true; await command.refresh(); assert.equal(command.canAct(), false, 'Read failure cannot enable actions on stale state');
  failRead = false; latest = { ...latest, run: { ...latest.run, pendingInteractionId: 'new-wait' } }; await command.refresh();
  assert(command.canAct()); assert.equal(command.response(), ''); assert.deepEqual(command.values(), {}); assert.deepEqual(command.selectedArtifacts(), []);
  command.dispose();
  console.log('PASS workspace VM: refresh fencing, dirty revision, exact request recovery across reload/address change, uncertain command guard, stale form reset.');
})().catch(error => { console.error(error); process.exitCode = 1; });
