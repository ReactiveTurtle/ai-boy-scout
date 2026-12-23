import { execFile } from 'node:child_process';
import { promisify } from 'node:util';
import { realpath } from 'node:fs/promises';
import { resolve, join, isAbsolute } from 'node:path';
import { Reads } from './reads.mjs';
import { lastAnswerTime } from './answer-time.mjs';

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
// One active inspection/decision per actual repository, zero queued jobs. Shared
// across location instances and reload generations, never a cache of writes.
const operationLanes = globalThis[Symbol.for('boy-scout-wishes.operation-lanes.v1')] ??= new Set();
const requestIdValid = value => typeof value === 'string' && /^[a-f0-9]{32}$/.test(value);
const revisionValid = value => typeof value === 'string' && /^[a-f0-9]{64}$/.test(value);
const resolutionView = (value, originalId) => {
  if (value === null || value === undefined) return null;
  if (!requestIdValid(value.requestId) || value.requestId !== originalId)
    throw new Error('Неверный исходный ID в ответе решения. Восстановите чтение владельца; команду не повторять.');
  return {
    requestId: value.requestId, resolvedAt: value.resolvedAt, warning: value.warning,
    decision: value.decision, outcome: value.outcome, historicalScopeProven: value.historicalScopeProven,
  };
};
export function validateOperationInput(input, write = false) {
  const fields = ['directory', 'taskId', 'requestId', ...(write ? ['expectedRevision', 'reason', 'acceptUnknownScope', 'confirmed'] : [])];
  if (!input || Object.keys(input).some(key => !fields.includes(key)) ||
      !Number.isSafeInteger(input.taskId) || input.taskId < 1 || input.taskId > 999999 ||
      typeof input.directory !== 'string' || !isAbsolute(input.directory) ||
      !requestIdValid(input.requestId)) throw new Error('Нужны рабочая копия, номер задачи и исходный ID операции (32 lowercase hex).');
  if (write && (!revisionValid(input.expectedRevision) ||
      typeof input.reason !== 'string' || !input.reason.trim() || input.reason.length > 2000 ||
      input.acceptUnknownScope !== true || input.confirmed !== true))
    throw new Error('Нужны свежая проверка (revision: 64 lowercase hex), причина до 2000 символов и явное подтверждение неизвестного scope.');
}
export function makeOwner(root, run = command, shared = makeReads()) {
  if (!isAbsolute(root)) throw new Error('Настройте абсолютный repositoryRoot плагина.');
  const { access, queue, sessions } = shared;
  const pendingOperations = new Set();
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
  const cli = async (action, args = []) => {
    try { return JSON.parse(await run('pwsh',
      ['-NoProfile', '-File', join(root, 'scripts/wishes.ps1'), action, ...args, '-Json'], { cwd: root })); }
    catch (error) { throw new Error(`${action}: ${error.message} Восстановите доступ к canonical wishes.ps1 и исходным receipts; затем повторите проверку исходного ID. Команду не повторять.`); }
  };
  const withOperation = async (input, write, work) => {
    validateOperationInput(input, write);
    const rootLane = `root:${normalize(await realpath(root))}`;
    if (operationLanes.has(rootLane)) throw new Error('Проверка или решение уже выполняется. Дождитесь результата и повторите чтение.');
    operationLanes.add(rootLane);
    let repository;
    let admitted = false;
    try {
      // Deliberately uncached: neither old location admission nor a package version
      // proves what the current canonical queue owner supports. Admission happens
      // before subprocesses so competing requests cannot fan out Git processes.
      const expected = await run('git', ['rev-parse', '--path-format=absolute', '--git-common-dir'], { cwd: root });
      const actual = await run('git', ['rev-parse', '--path-format=absolute', '--git-common-dir'], { cwd: input.directory });
      const canonical = await run('git', ['rev-parse', '--show-toplevel'], { cwd: root });
      repository = normalize(await realpath(expected));
      if (repository !== normalize(await realpath(actual)) || normalize(await realpath(canonical)) !== normalize(await realpath(root)))
        throw new Error('Очередь доступна только проекту-владельцу и его worktree. Восстановите repositoryRoot.');
      if (operationLanes.has(repository)) throw new Error('Проверка или решение уже выполняется. Дождитесь результата и повторите чтение.');
      operationLanes.add(repository); admitted = true;
      const current = await cli('status', ['-Limit', '1']);
      if (current.contract !== 'wish-queue-status-v1' ||
          current.capabilities?.operationReconciliation !== 'workspace-reconciliation-v1' ||
          (write && current.capabilities?.operationResolution !== 'workspace-interruption-resolution-v1'))
        throw new Error('Canonical wishes.ps1 не поддерживает эту операцию. Обновите владельца очереди штатным путём и повторите проверку.');
      const tasks = await cli('list', ['-Id', String(input.taskId)]);
      const task = Array.isArray(tasks) && tasks.length === 1 ? tasks[0] : null;
      const key = `wish-${String(input.taskId).padStart(6, '0')}`;
      const tree = join(resolve(root, '..'), `${resolve(root).split(/[\\/]/).at(-1)}-${key}`);
      if (!task || task.Id !== input.taskId || !/^ses_[a-zA-Z0-9]+$/.test(task.Session ?? '') ||
          task.Branch !== `wishes/${key}` || normalize(task.Worktree) !== normalize(tree) ||
          (await run('git', ['branch', '--show-current'], { cwd: tree })) !== task.Branch ||
          task.LockOperations?.filter(item => item.requestId === input.requestId).length !== 1)
        throw new Error('Исходная задача, сессия, worktree, ветка или операция не подтверждены. Восстановите identity у владельца очереди и повторите чтение.');
      const args = ['-Id', String(task.Id), '-Session', task.Session, '-RequestId', input.requestId];
      return await work(task, args, current.capabilities);
    } finally { if (admitted) operationLanes.delete(repository); operationLanes.delete(rootLane); }
  };
  const trackOperation = work => {
    const pending = work(); pendingOperations.add(pending);
    pending.then(() => pendingOperations.delete(pending), () => pendingOperations.delete(pending));
    return pending;
  };
  const inspect = async (task, args, capabilities) => {
    const proof = await cli('inspect-operation', args);
    if (proof.requestId !== args.at(-1) || !revisionValid(proof.revision) || !proof.checkedAt ||
        typeof proof.transitionAllowed !== 'boolean') throw new Error('Неверный ответ inspect-operation. Восстановите чтение владельца; не повторяйте команду.');
    return { taskId: task.Id, requestId: proof.requestId,
      command: task.LockOperations.find(item => item.requestId === proof.requestId).command,
      revision: proof.revision, checkedAt: proof.checkedAt, executionState: proof.executionState, outcome: proof.outcome,
      reasonCode: proof.reasonCode, message: proof.message, nextAction: proof.nextAction,
      transitionEligible: proof.transitionEligible, transitionAllowed: proof.transitionAllowed, transitionBasis: proof.transitionBasis,
      lastResolution: resolutionView(proof.lastResolution, proof.requestId),
      canResolve: capabilities.operationResolution === 'workspace-interruption-resolution-v1' &&
        proof.reasonCode === 'LegacyScopeIncomplete' && !proof.lastResolution };
  };
  return {
    inspectOperation(input) { return trackOperation(() => withOperation(input, false, (task, args, caps) => inspect(task, args, caps))); },
    resolveInterrupted(input) { return trackOperation(() => withOperation(input, true, async (task, args, caps) => {
      const fresh = await inspect(task, args, caps);
      if (fresh.revision !== input.expectedRevision) throw new Error('Наблюдение изменилось. Повторите проверку исходного ID и подтвердите решение заново; запись не отправлялась.');
      if (!fresh.canResolve) throw new Error('Закрытие недоступно: допустим только нерешённый LegacyScopeIncomplete. Повторите проверку; остальные guards не отменяются.');
      // No caller signal: leaving the panel cannot kill/replay an accepted write.
      // A transport/parse failure after dispatch is explicitly uncertain, never retried.
      try {
        const value = await cli('resolve-interrupted', [...args, '-ExpectedRevision', fresh.revision,
          '-Reason', input.reason, '-AcceptUnknownScope']);
        if (value.requestId !== input.requestId || value.decision !== 'InterruptedUnknown' ||
            value.outcome !== 'Unknown' || value.historicalScopeProven !== false || !value.resolvedAt)
          throw new Error('Неполный ответ решения.');
        return { state: 'confirmed', resolution: resolutionView(value, input.requestId) };
      } catch {
        return { state: 'unconfirmed', resolution: null };
      }
    })); },
    async drainOperations() { for (const pending of pendingOperations) await pending.catch(() => {}); },
    async status({ directory, offset = 0 }) {
      await allowed(directory);
      return snapshot(offset);
    },
    async answerTime({ directory, taskId, offset = 0 }) {
      await allowed(directory);
      const task = (await snapshot(offset)).tasks.find(row => row.id === taskId);
      if (!task?.session) throw new Error('У задачи нет сохранённой сессии.');
      // Same process-wide two-reader budget as native detail, across all locations.
      return sessions.get(`answer:${task.id}:${task.session}`, async signal => {
        const path = `/api/session/${encodeURIComponent(task.session)}`;
        const read = async url => JSON.parse(await run('opencode', ['api', 'get', url], { cwd: root, signal }));
        const info = (await read(path)).data;
        await allowed(info.location.directory);
        const messages = (await read(`${path}/message?limit=10&order=desc&type=assistant`)).data;
        const observedAt = new Date().toISOString();
        return { sessionID: task.session, observedAt, lastAnswerAt: lastAnswerTime(messages, Date.parse(observedAt)) };
      });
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
