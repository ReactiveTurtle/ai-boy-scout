import { LitElement, html, css, unsafeCSS, nothing } from 'lit';
import baseStyles from './styles.scss';
import { ContributionSlotController, optionalInformationSlot } from './contributions.mjs';

/** Public owner-rendered mount. No plugin IDs or feature implementations are encoded here. */
class ContributionSlot extends LitElement {
  static properties = { slotName: { attribute: 'slot-name' }, context: { attribute: false }, records: { state: true }, discovery: { state: true } };
  static styles = [css`${unsafeCSS(baseStyles)}`, css`:host{display:block;min-width:0}:host([data-empty]){display:none}.mounts{display:flex;flex-wrap:wrap;align-items:center;gap:8px}p{margin:4px 0;color:#a33}button{cursor:pointer}a{color:#246b45}`];
  constructor() { super(); this.context = {}; this.records = []; this.discovery = {}; this.mounts = document.createElement('div'); this.mounts.className = 'mounts'; }
  willUpdate() {
    this.toggleAttribute('data-empty', this.slotName === optionalInformationSlot && !this.discovery.error && !this.records.some(record => record.elementNode || record.error));
  }
  updated(changed) {
    if (!this.controller || changed.has('slotName')) {
      this.controller?.dispose(); this.mounts.replaceChildren(); this.shells = new Map();
      this.controller = new ContributionSlotController({ slot: this.slotName,
        containerFor: record => { let node = this.shells.get(record.id); if (!node) { node = document.createElement('div'); this.shells.set(record.id, node); this.mounts.append(node); } return node; },
        onChange: (records, discovery) => {
          this.records = records; this.discovery = discovery;
          const ids = new Set(records.filter(r => r.elementNode).map(r => r.id)); for (const [id, node] of this.shells) if (!ids.has(id)) { node.remove(); this.shells.delete(id); }
          for (const [index, record] of records.entries()) { const node = this.shells.get(record.id); if (node) node.style.order = String(index); }
        } });
    }
    if (changed.has('context') || changed.has('slotName')) this.controller.setContext(this.context);
  }
  connectedCallback() { super.connectedCallback(); if (!this.timer) this.timer = setInterval(() => void this.controller?.refresh(), 15000); this.requestUpdate('context'); }
  disconnectedCallback() { super.disconnectedCallback(); queueMicrotask(() => { if (!this.isConnected) { clearInterval(this.timer); this.timer = null; this.controller?.dispose(); this.controller = null; } }); }
  render() { return html`${this.mounts}${this.discovery.error ? html`<p role="alert">${this.discovery.error}<button @click=${() => this.controller.refresh()}>Повторить подключение действий</button></p>` : nothing}${this.records.filter(r => r.error).map(r => html`<p role="alert">${r.title}: ${r.error} <button @click=${() => this.controller.retry(r.pluginId)}>Повторить</button> <a href=${`/projects/${encodeURIComponent(this.context.projectId)}/settings#plugins`}>Плагины проекта</a></p>`)}`; }
}
if (!customElements.get('tg-contribution-slot')) customElements.define('tg-contribution-slot', ContributionSlot);
