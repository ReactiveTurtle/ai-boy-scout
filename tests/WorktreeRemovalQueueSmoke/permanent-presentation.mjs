import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
const require = createRequire(import.meta.url), { build } = require('../../src/TodoGraph.WebApp/node_modules/esbuild');
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const result = await build({ entryPoints: ['src/Plugins/GitWorktrees/Web/main.mjs'], bundle: true, write: false, format: 'cjs', platform: 'node',
  plugins: [{ name: 'removal-view-fixture', setup(builder) {
    builder.onResolve({ filter: /(?:sdk\.mjs|\.scss$|^lit(?:\/|$)|catalog\.mjs|create-worktree\.mjs|settings\.mjs)$/ }, args => ({ path: args.path, namespace: 'fixture' }));
    builder.onLoad({ filter: /.*/, namespace: 'fixture' }, args => ({ contents:
      args.path.endsWith('sdk.mjs') ? `export class PluginWidget {static properties={};static styles='';constructor(){this.context={};}get projectId(){return this.context.projectId??'';}messages(){return '';}mutate(...args){return Promise.resolve(args);} } export const html=(parts,...values)=>parts.reduce((s,p,i)=>s+p+(Array.isArray(values[i])?values[i].join(''):values[i]??''),'');export const nothing='';export const icon=()=>'';`
      : args.path === 'lit' ? `export class LitElement {} export const css=()=>'';export const unsafeCSS=x=>x;`
      : args.path.endsWith('create-worktree.mjs') ? `export class CreateWorktree {}`
      : args.path.endsWith('.scss') ? `export default '';` : '' }));
  } }] });
const classes = new Map(); new Function('customElements', result.outputFiles[0].text)({ define: (key, value) => classes.set(key, value) });
const Remove = classes.get('tg-worktree-remove'), view = new Remove();
view.context = { projectId: 'fixture', tree: { path: 'D:/repo/copy', branch: 'feature/copy', head: 'a'.repeat(40), available: true, exists: true } };
view.queueItems = [];
const ready = view.render();
assert(ready.includes('Архивировать') && ready.includes('Удалить без архива'));
assert(ready.includes('archive-trigger') && !ready.includes('Удалить навсегда'));
for (const removed of ['type="checkbox"', 'В очередь удаления', 'Архивировать и удалить']) assert(!ready.includes(removed), removed);
const commands = []; view.mutate = async (path, body) => { commands.push({ path, body }); return null; };
view.removalMode = 'archive'; view.retentionDays = 30; await view.requestRemoval();
assert.equal(commands.at(-1).body.archiveWorktree, true); assert(!('permanent' in commands.at(-1).body));
view.removalMode = 'permanent'; await view.requestRemoval();
assert.equal(commands.at(-1).body.permanent, true); assert(!('archiveWorktree' in commands.at(-1).body));
assert(view.render().includes('Файлы будут потеряны безвозвратно'));
const job = { requestId: 'fixture-job', directory: 'D:/repo/copy', branch: 'feature/copy', state: 'AwaitingDecision', message: "Удалено частично.\nПапка осталась: being used by another process", archive: { deletionStarted: true, decisionKind: 'partial', inboxId: 7, decisionId: 'fixture-decision', archives: [] } };
view.queueItems = [job];
const stopped = view.decisionActions(job);
assert(stopped.includes('Повторить удаление') && stopped.includes('Подробности предыдущей попытки') && stopped.includes('В прошлый раз'));
for (const removed of ['Повторить после исправления', 'Отложить', 'Отменить удаление', 'После остановки', '<tg-worktree-directory-users', 'being used by another process']) assert(!stopped.includes(removed), removed);
view.problemJobId = job.requestId;
const problems = view.decisionActions(job);
assert(problems.includes('being used by another process') && problems.includes('<tg-worktree-directory-users') && problems.includes('Результат предыдущей попытки'));
view.problemJobId = null;
view.queueError = 'offline'; assert(view.decisionActions(job).includes('?disabled=true'));
view.queueError = '';
for (const tree of [{ available: false, exists: true }, { available: false, exists: false }]) {
  view.context.tree = { ...view.context.tree, ...tree }; view.queueItems = [];
  assert(!view.canRemove && !view.render().includes('Удалить навсегда'));
}
view.context.tree = { ...view.context.tree, available: false, exists: false, missingConfirmed: true }; view.removalMode = 'registration';
await view.requestRemoval(); assert.equal(commands.at(-1).body.cleanupMissing, true); assert(!('permanent' in commands.at(-1).body));
console.log('PASS actual archive/removal renderer: yellow archive primary, separate permanent payload/dialog, historical errors unchanged, missing/inaccessible guards and registration-only payload. Not visual proof.');
