import { html, nothing, uiButton } from 'todograph:ui/sdk.mjs';

const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
export function validateRecoveryIntents(intent) {
  for (const [id, value] of Object.entries(intent.recoveryChecks ?? {}))
    if (!uuid.test(id) || !uuid.test(value.requestId) || !Number.isSafeInteger(value.expectedRevision)) throw new Error('Некорректный адрес сохранённой сверки');
  for (const [id, value] of Object.entries(intent.recoveryReplies ?? {}))
    if (!uuid.test(id) || !uuid.test(value.decisionId) || !['close', 'defer', 'cancel'].includes(value.optionId)) throw new Error('Некорректный адрес сохранённого ответа');
}

// Transitional consumer of the host journal API. The existing managed engine is unchanged.
export class LaunchRecoveryUi {
  constructor(widget) { this.widget = widget; this.entries = []; this.busy = new Set(); this.error = ''; this.reading = false; }
  get endpoint() { return this.widget.endpoint + '/recovery'; }
  current(address) { return this.widget.current(address) && this.widget.recovery === this; }
  async load(explicit = false) {
    const w = this.widget, address = w.address;
    if (this.reading || !explicit && !this.entries.length && !w.state?.services.some(service => service.state === 'Unknown') && !Object.keys(w.intent.recoveryChecks ?? {}).length && !Object.keys(w.intent.recoveryReplies ?? {}).length) return;
    this.reading = true; this.explicitReading = explicit; w.requestUpdate();
    try {
      const entries = await w.request(this.endpoint + '?' + new URLSearchParams({ directory: w.directory }));
      if (!this.current(address)) return;
      if (!Array.isArray(entries) || entries.some(entry => !uuid.test(entry.operationId) || entry.directory !== w.directory || !Number.isSafeInteger(entry.revision))) throw new Error('Адрес данных сверки не подтверждён.');
      const completed = entries.some(entry => entry.recovery?.state === 'Completed' && !this.entries.some(old => old.operationId === entry.operationId && old.recovery?.state === 'Completed'));
      this.entries = entries; this.error = '';
      for (const entry of entries) {
        const checks = w.intent.recoveryChecks, replies = w.intent.recoveryReplies;
        if (checks?.[entry.operationId] && checks[entry.operationId].requestId === entry.recovery?.decisionId) { delete checks[entry.operationId]; w.save(); }
        const reply = replies?.[entry.operationId];
        if (reply && entry.recovery?.decisionId === reply.decisionId && entry.recovery.choice === reply.optionId) { delete replies[entry.operationId]; w.save(); }
      }
      if (completed) void w.load(); // Refresh controls from the real status; never infer Stopped locally.
    } catch (error) { if (this.current(address)) this.error = error.status === 404 ? 'Host ещё не поддерживает адресную сверку. Требуется штатное совместимое обновление; старые попытки сохранены.' : error.message; }
    finally { this.reading = false; this.explicitReading = false; if (this.current(address)) w.requestUpdate(); }
  }
  async command(entry, action, optionId) {
    const w = this.widget, address = w.address, intent = w.intent, id = entry.operationId;
    if (this.busy.has(id) || intent.invalid || intent.recoveryChecks?.[id] || intent.recoveryReplies?.[id]) return;
    const body = action === 'check' ? { requestId: crypto.randomUUID(), expectedRevision: entry.revision }
      : { decisionId: entry.recovery.decisionId, expectedRevision: entry.revision, optionId };
    const key = action === 'check' ? 'recoveryChecks' : 'recoveryReplies';
    intent[key] ??= {}; intent[key][id] = body;
    if (!w.save()) { delete intent[key][id]; return; }
    this.busy.add(id); this.error = ''; w.requestUpdate();
    try {
      await w.request(this.endpoint + '/' + encodeURIComponent(id) + '/' + action, { method: 'POST', body: JSON.stringify(body) });
      // Reconcile only the addressed GET; an HTTP error never permits replay.
    } catch (error) { if (this.current(address)) this.error = error.message + ' Сохранён исходный адрес; нажмите «Проверить сверку», не повторяйте ответ.'; }
    finally { this.busy.delete(id); if (this.current(address)) { await this.load(); w.requestUpdate(); } }
  }
}

export function renderRecovery(widget) {
  const ui = widget.recovery;
  const entries = ui.entries.filter(entry => entry.canCheck || entry.recovery);
  return html`${ui.reading && !ui.entries.length ? html`<span class="spinner" role="status" aria-label="Читаем старые попытки запуска"></span>` : nothing}
  ${ui.error ? html`<tg-alert tone="warning" heading="Сверка старого запуска не подтверждена" .message=${ui.error}
    action-label="Проверить сверку" .busy=${ui.explicitReading} @alertaction=${() => ui.load(true)}></tg-alert>` : nothing}
  ${entries.map(entry => {
    const state = entry.recovery, pending = widget.intent.recoveryChecks?.[entry.operationId] || widget.intent.recoveryReplies?.[entry.operationId];
    const busy = ui.busy.has(entry.operationId), answering = state && ['AwaitingDelivery', 'AwaitingDecision', 'Blocked'].includes(state.state);
    return html`<section class="launch-recovery" aria-label=${`Сверка старого запуска ${entry.component}`} aria-busy=${busy || state?.state === 'Checking'}>
      <strong>Старый запуск · ${entry.component}</strong>
      ${state ? answering ? nothing : html`<p>${state.message}</p>` : html`<p>Состояние прежней попытки неизвестно. Сверка ничего не запускает и не останавливает.</p>`}
      ${answering ? nothing : html`<p class="secondary-status">Исходная попытка: ${entry.operationId}</p>`}
      ${entry.canCheck && !pending ? uiButton({ label: 'Сверить старый запуск', variant: 'outlined', color: 'gray', compact: true, busy, onClick: () => ui.command(entry, 'check') }) : nothing}
      ${state?.state === 'Checking' ? html`<span class="spinner" role="status" aria-label="Сверяем исходные ресурсы"></span>` : nothing}
      ${answering ? html`<p>${state.requestMessage || state.message}</p><div class="recovery-actions">
        ${state.fingerprint ? uiButton({ label: 'Завершить учёт старой попытки', color: 'yellow', variant: 'fill-outlined', compact: true,
          disabled: !state.inboxId || !!state.deliveryError || !!pending || busy, onClick: () => ui.command(entry, 'reply', 'close') }) : nothing}
        ${['defer', 'cancel'].map(option => uiButton({ label: option === 'defer' ? 'Отложить' : 'Отменить сверку', variant: 'outlined', color: 'gray', compact: true,
          disabled: !state.inboxId || !!state.deliveryError || !!pending || busy, onClick: () => ui.command(entry, 'reply', option) }))}
      </div>${!state.inboxId ? html`<p class="hint">Запрос сохраняется в AInbox. Пока доставка не подтверждена, ответить нельзя; проверьте подключение и нажмите «Проверить сверку».</p>` : nothing}` : nothing}
      ${state?.deliveryError ? html`<p role="alert">${state.deliveryError} Восстановите подключение; исходный запрос сохранён.</p>` : nothing}
      ${pending ? html`<p role="status">Ожидаем подтверждение исходного запроса. Повтор не отправляется.</p>` : nothing}
      ${state || pending ? uiButton({ label: 'Проверить сверку', icon: 'refresh', variant: 'outlined', color: 'gray', compact: true, busy: ui.explicitReading, onClick: () => ui.load(true) }) : nothing}
    </section>`;
  })}`;
}
