import { LitElement, html, css, unsafeCSS, nothing } from 'lit';
import stylesheet from './styles.scss';
import { pluginHttpError } from './http-error.mjs';
export { html, nothing };
// Shared component library: canonical standards live in docs/ui-patterns.md.
// Reuse the standard; discuss any deviation with the user BEFORE implementation.
// Inline alert v1: importing this SDK registers <tg-alert>. String properties:
// heading, message, tone (info|success|warning|error), actionLabel (action-label),
// busyLabel (busy-label). Boolean properties: busy, disabled. Listen to @alertaction
// (bubbles/composed); the consumer guards duplicates and owns retry/permissions.
// Warning/info/success use polite role=status, error uses role=alert. No auto-dismiss,
// network, storage, timers, HTML injection, approval or implicit command execution.
// Example: html`<tg-alert tone="warning" heading="Размеры не обновлены"
// .message=${reason} action-label="Повторить обновление" .busy=${retrying}
// busy-label="Запрашиваем обновление" @alertaction=${retry}></tg-alert>`.
// Preserve last-good/time on failure; clear only on confirmed recovery. Do not mount
// a repeated error per row. A single-action alert does not replace an AInbox decision.
// Repository row context.tree may include missingConfirmed from its owning snapshot.
// exists=false alone is NOT proof of absence. missingConfirmed is read-only evidence,
// never removal authority: the owner repeats path/registration/identity/idle guards.
export { UiAlert } from './alert.mjs';
// Additive UI-001 v2: <tg-alert-v2> has the same properties/events and a named
// action slot for ONE owner-rendered UI-003 button: <span slot="action">...</span>.
// The owner keeps busy/disabled/duplicate guards; no alertaction is synthesized for
// a slotted button. Without slot content the existing actionLabel fallback remains.
// Use the versioned tag when older bundled SDKs may already have registered v1.
export { UiActionAlert } from './alert.mjs';
// Black text-only tooltip (UI-002). Call registerTooltip() once before rendering
// <tg-tooltip .message=${plainText}>label</tg-tooltip>. Hover/focus, Escape,
// native top layer and bounded open-only positioning; no host DOM portal or API.
export { registerTooltip } from './tooltip.mjs';
// UI-003 native button: fill|outlined|fill-outlined × green|gray|yellow|red|orange|blue.
// uiButton({label,variant,color,icon,onClick,busy,busyLabel,disabled,compact}).
// busy blocks activation by default; allowWhileBusy is ONLY for independent safe
// actions such as opening progress details, never repeat mutation. No API/storage.
// Optional pressed:boolean adds aria-pressed for consumer-owned toggle state;
// omit it for ordinary commands. ariaLabel:string names a concrete target without
// replacing the visible label. While busy, busyLabel remains the accessible name.
export { uiButton, buttonVariants, buttonColors } from './button.mjs';
// Read-projection notification; source identity and permissions remain host-owned.
export const remarkSourceChanged = 'pluginremarkschange';
// The host serves the Google font locally; the class must also exist inside each Lit shadow root.
export const icon = (name, className = '') => html`<span class=${'material-symbols-rounded ' + className} aria-hidden="true">${name}</span>`;
export class PluginWidget extends LitElement {
  static properties = { context: { attribute: false }, busy: { state: true }, error: { state: true }, notice: { state: true }, pending: { state: true } };
  static styles = css`${unsafeCSS(stylesheet)}`;
  constructor() { super(); this.context = {}; this.busy = false; this.error = ''; this.notice = ''; this.pending = null; this.revision = 0; }
  get projectId() { return this.context?.projectId ?? ''; }
  get directory() { return this.context?.directory ?? ''; }
  get key() { return `todograph:plugin-intent:v1:${this.pluginId}:${this.localName}:${this.projectId}:${this.context.tree?.path ?? this.directory}`; }
  url(path) { return `/api/plugins/${this.pluginId}/projects/${encodeURIComponent(this.projectId)}/${path}`; }
  async request(path, init = {}) {
    const response = await fetch(path.startsWith('/') ? path : this.url(path), { ...init, headers: { 'Content-Type': 'application/json', ...init.headers } });
    let value; try { value = await response.json(); } catch { value = {}; }
    if (!response.ok) { const error = new Error(pluginHttpError(response.status, value)); error.status = response.status; error.receipt = value; throw error; }
    return value;
  }
  updated(changed) { if (changed.has('context')) { this.revision++; try { this.pending = JSON.parse(sessionStorage.getItem(this.key) ?? 'null'); if (this.pending && (!this.pending.path?.startsWith(this.url('')) || !/^[0-9a-f-]{36}$/i.test(this.pending.body?.requestId ?? ''))) throw new Error('Invalid pending request'); } catch { this.pending = { invalid: true }; this.error = 'Запись ожидающего действия повреждена. Не создавайте новый запрос; проверьте историю.'; } if (this.projectId || this.context.application) void this.load?.(); } }
  changed(kind = 'git') { this.dispatchEvent(new CustomEvent('pluginchange', { detail: kind, bubbles: true, composed: true })); }
  async mutate(path, body, replay = false) {
    if (this.busy || this.pending && !replay) return null;
    const pending = replay ? this.pending : { path: this.url(path), body: { ...body, requestId: crypto.randomUUID() } };
    if (!pending || pending.invalid) return null;
    const storageKey = this.key;
    const current = () => this.key === storageKey && this.isConnected;
    try { sessionStorage.setItem(storageKey, JSON.stringify(pending)); } catch { this.error = 'Невозможно сохранить RequestId. Действие не отправлено.'; return null; }
    this.pending = pending; this.busy = true; this.error = ''; this.notice = '';
    try {
      const receipt = await this.request(pending.path, { method: 'POST', body: JSON.stringify(pending.body) });
      if (receipt.requestId !== pending.body.requestId || receipt.state !== 'Completed') throw new Error('Квитанция результата не подтверждена.');
      sessionStorage.removeItem(storageKey); if (current()) { this.pending = null; this.notice = 'Действие выполнено'; this.changed(); await this.load?.(); } return receipt.result;
    } catch (error) {
      if (error.receipt?.state === 'Unknown' && error.receipt.requestId === pending.body.requestId) {
        const unknown = { ...pending, outcome: 'Unknown' };
        try { sessionStorage.setItem(storageKey, JSON.stringify(unknown)); } catch { /* Keep the original durable request ID and fail closed. */ }
        if (current()) this.pending = unknown;
      }
      if ([400, 403, 404, 409].includes(error.status) && !error.receipt?.state) { sessionStorage.removeItem(storageKey); if (current()) this.pending = null; }
      if (current()) this.error = error.message + (this.pending ? ' Исход не подтверждён. Сохранён исходный RequestId; новый запрос не создаётся.' : ''); return null;
    } finally { this.busy = false; }
  }
  resetInvalidIntent() {
    if (!this.pending?.invalid || this.busy || !confirm('Проверьте native Git (HEAD, index и список worktree) и историю прежнего действия. Сбросить только повреждённую запись этой вкладки? Никакие Git-действия не выполнятся.')) return;
    try { sessionStorage.removeItem(this.key); this.pending = null; this.error = ''; this.notice = 'Повреждённая запись сброшена по подтверждению. Git-действия не выполнялись.'; } catch { this.error = 'Хранилище вкладки недоступно. Действия остаются заблокированы.'; }
  }
  acknowledgeUnknown() {
    if (this.pending?.outcome !== 'Unknown' || this.busy || !confirm(`Исход запроса ${this.pending.body.requestId} проверен вручную по native Git и квитанции? Закрыть ожидание только в этой вкладке? Исходная квитанция сохранится; повторных Git-действий не будет.`)) return;
    try { sessionStorage.removeItem(this.key); this.pending = null; this.error = ''; this.notice = 'Ожидание закрыто после ручной проверки. Исходная квитанция сохранена; Git-действия не повторялись.'; } catch { this.error = 'Хранилище вкладки недоступно; ожидание сохранено.'; }
  }
  messages() { return html`${this.error ? html`<p class="error" role="alert">${this.error}</p>` : nothing}${this.notice ? html`<p class="notice" role="status">${this.notice}</p>` : nothing}${this.pending?.invalid ? html`<button @click=${this.resetInvalidIntent} ?disabled=${this.busy}>Git проверен — сбросить повреждённую запись</button>` : this.pending ? html`<button @click=${() => this.mutate('', {}, true)} ?disabled=${this.busy}>Проверить исходный запрос</button>${this.pending.outcome === 'Unknown' ? html`<p class="hint">RequestId: <code>${this.pending.body.requestId}</code></p><button @click=${this.acknowledgeUnknown} ?disabled=${this.busy}>Исход проверен вручную — закрыть ожидание</button>` : nothing}` : nothing}`; }
}
