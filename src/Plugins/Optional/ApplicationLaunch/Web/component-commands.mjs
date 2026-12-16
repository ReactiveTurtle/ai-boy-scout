// Client intent only. The host owns admission, exact generations and command receipts.
export class ComponentCommands {
  constructor(widget) { this.widget = widget; this.busy = new Set(); this.errors = new Map(); this.reconciling = false; }
  pending(name) { return this.widget.intent?.componentCommands?.[name]; }
  current(address, intent) { return this.widget.current(address) && this.widget.intent === intent && this.widget.componentCommands === this; }
  can(service, kind) {
    const w = this.widget;
    return !!w.state?.independentComponents && !w.readError && !w.intent?.invalid && !w.intent?.pendingStop && !w.intent?.pendingStart && !w.stopping &&
      !this.busy.has(service.name) && !this.pending(service.name) &&
      (kind === 'start' ? service.canStart && !w.startBlock?.(service) : service.canStop && !!service.instanceId);
  }
  async send(name, kind) {
    const w = this.widget, address = w.address, endpoint = w.endpoint, intent = w.intent;
    const original = w.state?.services.find(service => service.name === name);
    if (!original || !this.can(original, kind)) return;
    this.busy.add(name); this.errors.delete(name); w.requestUpdate();
    const profile = w.state.profileVersion, binding = w.state.bindingRevision;
    try {
      const fresh = await w.request(endpoint + '?' + new URLSearchParams({ directory: w.directory }));
      if (!this.current(address, intent)) return;
      const service = fresh.services.find(item => item.name === name);
      if (!fresh.independentComponents || fresh.directory !== w.directory || !service || fresh.profileVersion !== profile || fresh.bindingRevision !== binding ||
          !(kind === 'start' ? service.canStart : service.canStop && service.instanceId === original.instanceId))
        throw new Error('Предусловия компонента изменились. Проверьте свежий статус; команда не отправлена.');
      if (this.pending(name) || w.intent?.pendingStart || w.intent?.pendingStop || w.intent?.invalid)
        throw new Error('Команда уже сохранена в другом представлении. Перечитайте исходную квитанцию; повтор не отправлен.');
      if (kind === 'start' && w.startBlock?.(service)) throw new Error(w.startBlock(service));
      const body = kind === 'start'
        ? { directory: w.directory, component: name, operationId: crypto.randomUUID(), expectedProfileVersion: profile, expectedBindingRevision: binding }
        : { directory: w.directory, component: name, expectedInstanceId: service.instanceId };
      w.intent.componentCommands ??= {};
      w.intent.componentCommands[name] = { kind, body };
      if (!w.save()) { delete w.intent.componentCommands[name]; this.errors.set(name, w.commandError); return; }
      const currentCommand = () => this.current(address, intent) && this.pending(name)?.kind === kind &&
        this.pending(name)?.body?.[kind === 'start' ? 'operationId' : 'expectedInstanceId'] === body[kind === 'start' ? 'operationId' : 'expectedInstanceId'];
      try {
        await w.request(`${endpoint}/components/${kind}`, { method: 'POST', body: JSON.stringify(body) });
        if (!currentCommand()) return;
        delete w.intent.componentCommands[name]; w.save();
      } catch (error) {
        if (!currentCommand()) return;
        if ([400, 403, 404, 409].includes(error.status)) { delete w.intent.componentCommands[name]; w.save(); }
        this.errors.set(name, error.message + (this.pending(name)
          ? ' Исход не подтверждён. Проверяйте исходную квитанцию; повтор команды не отправляется.'
          : ' Автоматического повтора нет.'));
      }
    } catch (error) { if (this.current(address, intent)) this.errors.set(name, error.message); }
    finally {
      this.busy.delete(name);
      if (w.current(address)) w.requestUpdate();
      if (this.current(address, intent)) { w.requestUpdate(); void w.load(); }
    }
  }
  async reconcile() {
    const w = this.widget;
    if (this.reconciling) return;
    this.reconciling = true;
    const address = w.address, endpoint = w.endpoint, intent = w.intent;
    try {
      await Promise.all(Object.entries(w.intent?.componentCommands ?? {}).map(async ([name, pending]) => {
        if (this.busy.has(name)) return;
        const id = pending.kind === 'start' ? pending.body.operationId : pending.body.expectedInstanceId;
        try {
          const receipt = await w.request(`${endpoint}/components/operations/${encodeURIComponent(id)}?` + new URLSearchParams({ directory: pending.body.directory }));
          if (!this.current(address, intent) || this.pending(name) !== pending) return;
          if (receipt.operationId !== id || receipt.component !== name || !['Reserved', 'Dispatching', 'Starting', 'Managed', 'Closing', 'Completed', 'Cancelled', 'Unknown'].includes(receipt.state))
            throw new Error('Адрес исходной квитанции не подтверждён.');
          if (pending.kind === 'start' || ['Completed', 'Cancelled'].includes(receipt.state)) {
            delete w.intent.componentCommands[name]; this.errors.delete(name); w.save();
          }
        } catch (error) {
          if (this.current(address, intent) && this.pending(name) === pending)
            this.errors.set(name, error.status === 404
              ? 'Исходная квитанция пока не найдена. Это не доказывает, что команда не исполнялась. Восстановите связь и проверьте тот же UUID; новый Start не отправляется.'
              : 'Не удалось прочитать исходную квитанцию: ' + error.message);
        }
      }));
    } finally { this.reconciling = false; if (this.current(address, intent)) w.requestUpdate(); }
  }
}

export function validateComponentIntents(value, directory) {
  if (value == null) return;
  if (typeof value !== 'object' || Array.isArray(value)) throw new Error('Некорректные команды компонентов');
  const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
  for (const [name, pending] of Object.entries(value)) {
    const body = pending?.body;
    if (!['start', 'stop'].includes(pending?.kind) || !body || body.directory !== directory || body.component !== name ||
        !uuid.test(pending.kind === 'start' ? body.operationId : body.expectedInstanceId) ||
        pending.kind === 'start' && (typeof body.expectedProfileVersion !== 'string' || !Number.isSafeInteger(body.expectedBindingRevision)))
      throw new Error('Некорректный адрес команды компонента');
  }
}
