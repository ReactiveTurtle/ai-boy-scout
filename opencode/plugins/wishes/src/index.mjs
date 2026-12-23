import { Plugin } from '@opencode/plugin';
import { Wishes } from './rpc.mjs';
import { acquireOwner, normalize } from './owner.mjs';

export const bindLocation = (ctx, work) => async (input, call) => {
  try {
    if (normalize(input.directory) !== normalize(ctx.location.directory))
      throw new Error('Адрес RPC не совпадает с текущей рабочей копией.');
    return await work(input);
  } catch (error) { return call.error('unavailable', 'Операция очереди недоступна.', { reason: error.message }); }
};
export default Plugin.define({ id: 'boy-scout-wishes', async setup(ctx) {
  const root = ctx.options.repositoryRoot;
  if (typeof root !== 'string' || !root) throw new Error('Укажите repositoryRoot владельца очереди.');
  const lease = acquireOwner(root);
  try {
    const handle = work => bindLocation(ctx, work);
    const registration = await ctx.rpc.register(Wishes, {
      status: handle(input => lease.owner.status(input)),
      detail: handle(input => lease.owner.detail(input)),
      answerTime: handle(input => lease.owner.answerTime(input)),
      inspectOperation: handle(input => lease.owner.inspectOperation(input)),
      resolveInterrupted: handle(input => lease.owner.resolveInterrupted(input)),
    });
    return async () => { await registration.dispose(); await lease.owner.drainOperations(); lease.release(); };
  } catch (error) { lease.release(); throw error; }
} });
