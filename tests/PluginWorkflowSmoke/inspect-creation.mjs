import { DatabaseSync } from 'node:sqlite';
import { execFileSync, spawnSync } from 'node:child_process';
import { mkdir, writeFile } from 'node:fs/promises';
import { join, resolve } from 'node:path';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const requestId = process.argv[2];
if (!/^[0-9a-f-]{36}$/i.test(requestId ?? '')) throw new Error('Pass the original RequestId');
const output = resolve('artifacts/worktree-creation-diagnosis', requestId); await mkdir(output, { recursive: true });
const database = process.env.TODO_GRAPH_DB ?? join(process.env.LOCALAPPDATA, 'todo-graph-v2', 'todo-graph.db');
const db = new DatabaseSync(database, { readOnly: true });
let operation;
try { operation = db.prepare('SELECT Id, RequestId, RepositoryKey, ConsumerReference, Branch, WorktreePath, StartCommit, State, Message, RecordedAt, ConfirmedAt FROM git_workspace_creations WHERE upper(RequestId) = ?').get(requestId.toUpperCase()); }
finally { db.close(); }
if (!operation) throw new Error('Original creation receipt was not found');
const git = (directory, args) => {
  const result = spawnSync('git', ['--no-pager', '--no-optional-locks', '-c', 'core.fsmonitor=false', '-C', directory, ...args], { encoding: 'utf8', maxBuffer: 16 * 1024 * 1024, timeout: 60000 });
  if (result.error) throw result.error;
  return { code: result.status, output: result.stdout, error: result.stderr };
};
const common = operation.RepositoryKey;
const root = execFileSync('git', ['--no-optional-locks', '--git-dir=' + common, 'worktree', 'list', '--porcelain', '-z'], { encoding: 'utf8' }).split('\0')[0].slice(9);
const inspectStatus = longpaths => {
  const result = git(operation.WorktreePath, [...(longpaths ? ['-c', 'core.longpaths=true'] : []), 'status', '--porcelain=v1', '-z', '--untracked-files=normal', '--ignore-submodules=none']);
  const entries = result.output.split('\0').filter(Boolean);
  return { code: result.code, count: entries.length, entries: entries.slice(0, 12), warnings: result.error.slice(0, 6000) };
};
const result = { operation, root, inventory: git(root, ['worktree', 'list', '--porcelain']),
  branch: git(operation.WorktreePath, ['symbolic-ref', '--short', 'HEAD']), head: git(operation.WorktreePath, ['rev-parse', 'HEAD']),
  longpathsConfig: git(root, ['config', '--get', 'core.longpaths']), ordinaryStatus: inspectStatus(false), longpathsStatus: inspectStatus(true) };
await writeFile(join(output, 'result.json'), JSON.stringify(result, null, 2));
console.log(JSON.stringify(result, null, 2));
