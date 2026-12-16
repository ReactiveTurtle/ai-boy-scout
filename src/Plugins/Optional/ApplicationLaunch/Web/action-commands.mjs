// Saved client intent only. Execution, native handles, durable receipts and permissions belong to host.
export const actionKey = (component, id) => JSON.stringify([component, id]);
const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const states = ['Reserved', 'Running', 'Cancelling', 'Succeeded', 'Failed', 'Cancelled', 'Unknown', 'Waiting'];
export function validateActionIntents(value, directory) {
  if (value == null) return;
  if (typeof value !== 'object' || Array.isArray(value)) throw new Error('Некорректный контекст действий');
  for (const [key, pending] of Object.entries(value)) {
    const b = pending?.body;
    if (!b || b.directory !== directory || key !== actionKey(b.component, b.actionId) || !uuid.test(b.operationId) ||
        typeof b.expectedContract !== 'string' || !b.expectedContract || typeof b.expectedProfileVersion !== 'string' || !Number.isSafeInteger(b.expectedBindingRevision))
      throw new Error('Некорректный адрес сохранённого действия');
  }
}
export class ActionCommands {
  constructor(widget) { this.widget = widget; this.busy = new Set(); this.errors = new Map(); this.missing = new Set(); this.reconciling = false; }
  pending(component, id) { return this.widget.intent?.componentActions?.[actionKey(component, id)]; }
  current(address, intent) { return this.widget.current(address) && this.widget.intent === intent && this.widget.actionCommands === this; }
  can(service, action) {
    const w = this.widget, key = actionKey(service.name, action.id);
    return action.canRun && !w.readError && !w.intent?.invalid && !w.intent?.pendingStop && !w.intent?.pendingStart &&
      !['Reserved', 'Running', 'Cancelling', 'Unknown', 'Waiting'].includes(action.operation?.state) &&
      !this.busy.has(key) && !this.pending(service.name, action.id) && !w.componentCommands.pending(service.name) && !w.componentCommands.busy.has(service.name);
  }
  check(receipt, body) {
    if (receipt.operationId !== body.operationId || receipt.component !== body.component || receipt.actionId !== body.actionId ||
        receipt.contract !== body.expectedContract || !states.includes(receipt.state)) throw new Error('Адрес квитанции действия не подтверждён. Повтор не отправлен.');
  }
  async run(component, actionId) {
    const w = this.widget, address = w.address, intent = w.intent, endpoint = w.endpoint;
    const service = w.state?.services.find(item => item.name === component), action = service?.actions?.find(item => item.id === actionId);
    if (!service || !action || !this.can(service, action)) return;
    const key = actionKey(component, actionId), profile = w.state.profileVersion, binding = w.state.bindingRevision;
    this.busy.add(key); this.errors.delete(key); w.requestUpdate();
    try {
      const fresh = await w.request(endpoint + '?' + new URLSearchParams({ directory: w.directory }));
      if (!this.current(address, intent)) return;
      const current = fresh.services.find(item => item.name === component)?.actions?.find(item => item.id === actionId);
      if (fresh.directory !== w.directory || !fresh.independentComponents || fresh.profileVersion !== profile || fresh.bindingRevision !== binding ||
          !current?.canRun || current.contract !== action.contract) throw new Error('Предусловия действия изменились. Перечитайте статус; команда не отправлена.');
      const body = { directory: w.directory, component, actionId, expectedContract: current.contract, operationId: crypto.randomUUID(), expectedProfileVersion: profile, expectedBindingRevision: binding };
      w.intent.componentActions ??= {}; w.intent.componentActions[key] = { body };
      if (!w.save()) { delete w.intent.componentActions[key]; this.errors.set(key, w.commandError); return; }
      try {
        const receipt = await w.request(endpoint + '/components/actions/run', { method: 'POST', body: JSON.stringify(body) });
        if (!this.current(address, intent)) return;
        this.check(receipt, body); delete w.intent.componentActions[key]; w.save();
      } catch (error) {
        if (!this.current(address, intent)) return;
        // Even an HTTP refusal is not a durable non-execution receipt. Reconcile the ORIGINAL UUID first.
        this.errors.set(key, error.message + ' Проверяйте исходный UUID. Автоматического повтора нет.');
      }
    } catch (error) { if (this.current(address, intent)) this.errors.set(key, error.message); }
    finally {
      if (this.current(address, intent)) await w.load();
      this.busy.delete(key); if (this.current(address, intent)) w.requestUpdate();
    }
  }
  async cancel(component, action) {
    const w = this.widget, key = actionKey(component, action.id), op = action.operation;
    if (!op?.canCancel || this.busy.has(key) || w.readError) return;
    const address = w.address, intent = w.intent;
    this.busy.add(key); this.errors.delete(key); w.requestUpdate();
    try {
      const result = await w.request(w.endpoint + '/components/actions/cancel', { method: 'POST', body: JSON.stringify({ directory: w.directory, operationId: op.operationId }) });
      this.check(result, { operationId: op.operationId, component, actionId: action.id, expectedContract: op.contract });
    } catch (error) { if (this.current(address, intent)) this.errors.set(key, error.message + ' Перечитайте исходную операцию; отмена автоматически не повторяется.'); }
    finally { if (this.current(address, intent)) await w.load(); this.busy.delete(key); if (this.current(address, intent)) w.requestUpdate(); }
  }
  async reconcile() {
    if (this.reconciling) return;
    const w = this.widget, address = w.address, intent = w.intent, endpoint = w.endpoint; this.reconciling = true;
    try {
      for (const [key, pending] of Object.entries(w.intent?.componentActions ?? {})) {
        if (!this.current(address, intent)) break;
        if (this.busy.has(key)) continue;
        try {
          const value = await w.request(`${endpoint}/components/actions/${encodeURIComponent(pending.body.operationId)}?` + new URLSearchParams({ directory: pending.body.directory }));
          if (!this.current(address, intent) || w.intent.componentActions[key] !== pending) return;
          this.check(value, pending.body); delete w.intent.componentActions[key]; this.errors.delete(key); this.missing.delete(key); w.save(); w.requestUpdate();
        } catch (error) {
          if (this.current(address, intent) && w.intent.componentActions?.[key] === pending) {
            if (error.status === 404) this.missing.add(key); else this.missing.delete(key);
            this.errors.set(key, error.status === 404 ? 'Исходная квитанция пока не найдена. Это не доказывает отсутствие исполнения; новый UUID не отправляется. Восстановите связь и перечитайте.' : error.message);
            w.requestUpdate();
          }
        }
      }
    } finally { this.reconciling = false; if (this.current(address, intent)) w.requestUpdate(); }
  }
  retireMissing(component, actionId) {
    const w = this.widget, key = actionKey(component, actionId), pending = this.pending(component, actionId);
    const operation = w.state?.services.find(service => service.name === component)?.actions?.find(action => action.id === actionId)?.operation;
    if (!pending || !this.missing.has(key) || this.busy.has(key) || w.readError || operation && (operation.operationId === pending.body.operationId || ['Reserved', 'Running', 'Cancelling', 'Unknown', 'Waiting'].includes(operation.state))) return;
    if (w.intent.archivedComponentActions != null && !Array.isArray(w.intent.archivedComponentActions)) { w.commandError = 'История намерений повреждена. Исходный UUID сохранён; отмена ожидания не выполнена.'; return; }
    // Explicit human UI action only. Preserve the exact UUID/body; do not fabricate
    // a terminal host receipt, close a journal row, cancel a process or retry a callback.
    const before = w.intent;
    w.intent = { ...before, componentActions: { ...before.componentActions }, archivedComponentActions: [...(before.archivedComponentActions ?? []), { ...pending, reason: 'receipt-not-found', retiredAt: new Date().toISOString() }] };
    delete w.intent.componentActions[key];
    if (!w.save()) { w.intent = before; return; }
    this.missing.delete(key); this.errors.delete(key);
    w.notice = `Ожидание квитанции ${pending.body.operationId} снято. UUID сохранён в истории браузера; исход исполнения этим не подтверждён. Новая сборка — отдельным нажатием.`;
    w.requestUpdate();
  }
}
