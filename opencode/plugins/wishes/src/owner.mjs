import { execFile } from 'node:child_process';
import { promisify } from 'node:util';
import { realpath } from 'node:fs/promises';
import { resolve, join, isAbsolute } from 'node:path';
import { Reads } from './reads.mjs';

const exec = promisify(execFile);
export const normalize = value => String(value ?? '').replaceAll('\\', '/').replace(/\/$/, '').toLowerCase();
export async function command(file, args, { cwd, signal }) {
  try {
    const result = await exec(file, args, { cwd, signal, timeout: 20000, maxBuffer: 2 * 1024 * 1024,
      encoding: 'utf8', windowsHide: true });
    return result.stdout.trim();
  } catch (error) { throw new Error(`Не удалось выполнить чтение ${file} (${error.code ?? 'cancelled'}).`); }
}

const makeReads = () => ({ access: new Reads({ ttl: 10000 }), queue: new Reads({ ttl: 5000 }), sessions: new Reads({ concurrency: 2, ttl: 10000 }) });
export function makeOwner(root, run = command, shared = makeReads()) {
  if (!isAbsolute(root)) throw new Error('Настройте абсолютный repositoryRoot плагина.');
  const { access, queue, sessions } = shared;
  const allowed = directory => access.get(normalize(directory), async signal => {
    if (typeof directory !== 'string' || !isAbsolute(directory)) throw new Error('Нужна рабочая копия проекта.');
    const args = ['rev-parse', '--path-format=absolute', '--git-common-dir'];
    const expected = await run('git', args, { cwd: root, signal });
    const actual = await run('git', args, { cwd: directory, signal });
    if (normalize(await realpath(actual)) !== normalize(await realpath(expected)))
      throw new Error('Очередь доступна только проекту-владельцу и его worktree.');
    return true;
  });
  const snapshot = (offset = 0) => queue.get(String(offset), async signal => {
    const json = await run('pwsh', ['-NoProfile', '-File', join(root, 'scripts/wishes.ps1'),
      'status', '-Json', '-Limit', '20', '-Offset', String(offset)], { cwd: root, signal });
    const data = JSON.parse(json);
    if (data.contract !== 'wish-queue-status-v1' || !Array.isArray(data.tasks))
      throw new Error('Неизвестный формат очереди. Проверьте wishes.ps1.');
    return data;
  });
  return {
    async status({ directory, offset = 0 }) {
      await allowed(directory);
      return snapshot(offset);
    },
    async detail({ directory, taskId, offset = 0 }) {
      await allowed(directory);
      const view = await snapshot(offset);
      const task = view.tasks.find(row => row.id === taskId);
      if (!task?.session) throw new Error('У задачи нет сохранённой сессии.');
      return sessions.get(`${task.id}:${task.session}`, async signal => {
        const options = { signal: AbortSignal.any([signal, AbortSignal.timeout(20000)]) };
        const sessionID = task.session;
        // Sequential inside two bounded workers. OpenCode 2.2.7's server-plugin
        // context lacks several read APIs. Use the documented CLI consistently;
        // it preserves the local shared service's own discovery/auth, without files.
        const nativeRead = async path => {
          const json = await run('opencode', ['api', 'get', path], { cwd: root, signal: options.signal });
          try { return JSON.parse(json); } catch { throw new Error('OpenCode вернул неверный JSON. Повторите чтение.'); }
        };
        const path = `/api/session/${encodeURIComponent(sessionID)}`;
        const info = (await nativeRead(path)).data;
        await allowed(info.location.directory);
        const active = (await nativeRead('/api/session/active')).data;
        const permissions = (await nativeRead(`${path}/permission`)).data;
        const forms = (await nativeRead(`${path}/form`)).data;
        const messages = await nativeRead(`${path}/message?limit=3&order=desc&type=assistant`);
        const latest = messages.data.find(message => message.content?.some(part => part.type === 'text' && part.text));
        const lastMessage = latest?.content.filter(part => part.type === 'text').map(part => part.text).join('\n').slice(0, 4000) ?? '';
        return { sessionID, directory: info.location.directory,
          state: active[sessionID] ? 'running' : 'idle', observedAt: new Date().toISOString(),
          permissions: permissions.map(item => ({ id: item.id, text: item.message || `${item.action}: ${item.resources.join(', ')}` })),
          forms: forms.map(item => ({ id: item.id, text: item.title })), lastMessage };
      });
    },
    close() { access.close(); queue.close(); sessions.close(); },
  };
}

// Every location instance (including home) uses one process-wide owner/budget.
const key = Symbol.for('boy-scout-wishes.read-lanes.v2');
const owners = globalThis[key] ??= new Map();
export function acquireOwner(root, run = command) {
  const id = normalize(resolve(root));
  let entry = owners.get(id);
  if (!entry) { entry = { reads: makeReads(), refs: 0 }; owners.set(id, entry); }
  entry.refs++;
  // Share resource lanes, never an old generation's implementation/host context.
  const owner = makeOwner(root, run, entry.reads);
  let released = false;
  return { owner, release() {
    if (released) return; released = true;
    if (--entry.refs === 0) { owner.close(); owners.delete(id); }
  } };
}
