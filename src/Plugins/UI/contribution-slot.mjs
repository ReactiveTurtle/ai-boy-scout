import { LitElement, html, css, unsafeCSS, nothing } from 'lit';
import baseStyles from './styles.scss';
import { ContributionSlotController, optionalInformationSlot } from './contributions.mjs';
import './alert.mjs';
import { uiButton } from './button.mjs';
import { contributionProblems } from './contribution-status.mjs';

/** Public owner-rendered mount. No plugin IDs or feature implementations are encoded here. */
class ContributionSlot extends LitElement {
  static properties = { slotName: { attribute: 'slot-name' }, context: { attribute: false }, records: { state: true }, discovery: { state: true }, reportingOwner: { state: true }, retrying: { state: true } };
  static styles = [css`${unsafeCSS(baseStyles)}`, css`:host{display:block;min-width:0}:host([data-empty]){display:none}.mounts{display:flex;flex-wrap:wrap;align-items:center;gap:8px}p{margin:4px 0;color:#a33}button{cursor:pointer}a{color:#246b45}`];
  constructor() { super(); this.context = {}; this.records = []; this.discovery = {}; this.idleWaiters = new Set(); this.mounts = document.createElement('div'); this.mounts.className = 'mounts'; }
  report() {
    const report = { source: this, controller: this.controller, records: this.records, discovery: this.discovery,
      address: JSON.stringify([this.context?.projectId, this.context?.directory, this.context?.epoch]),
      waitForMounts: pluginId => this.whenIdle(pluginId) };
    this.dispatchEvent(new CustomEvent('contributionstatus', { detail: report, bubbles: true, composed: true }));
    if (this.reportingOwner !== report.owner) this.reportingOwner?.release(this);
    this.reportingOwner = report.owner;
    for (const waiter of this.idleWaiters) if (this.isIdle(waiter.pluginId)) { waiter.resolve(); this.idleWaiters.delete(waiter); }
  }
  isIdle(pluginId) {
    return !this.isConnected || !this.discovery.loading &&
      !(pluginId ? this.controller?.operations.has(pluginId) : this.controller?.operations.size) &&
      !this.records.some(record => (!pluginId || record.pluginId === pluginId) && record.mountAbort);
  }
  whenIdle(pluginId) {
    if (this.isIdle(pluginId)) return Promise.resolve();
    return new Promise(resolve => this.idleWaiters.add({ pluginId, resolve }));
  }
  willUpdate() {
    this.toggleAttribute('data-empty', this.slotName === optionalInformationSlot && !this.discovery.error && !this.records.some(record => record.elementNode || record.error));
  }
  updated(changed) {
    if (!this.isConnected) return;
    if (!this.controller || changed.has('slotName')) {
      this.controller?.dispose(); this.mounts.replaceChildren(); this.shells = new Map();
      this.controller = new ContributionSlotController({ slot: this.slotName,
        containerFor: record => { let node = this.shells.get(record.id); if (!node) { node = document.createElement('div'); this.shells.set(record.id, node); this.mounts.append(node); } return node; },
        onChange: (records, discovery) => {
          this.records = records; this.discovery = discovery;
          this.report();
          const ids = new Set(records.filter(r => r.elementNode).map(r => r.id)); for (const [id, node] of this.shells) if (!ids.has(id)) { node.remove(); this.shells.delete(id); }
          for (const [index, record] of records.entries()) { const node = this.shells.get(record.id); if (node) node.style.order = String(index); }
        } });
    }
    if (changed.has('context') || changed.has('slotName')) this.controller.setContext(this.context);
  }
  connectedCallback() { super.connectedCallback(); if (!this.timer) this.timer = setInterval(() => void this.controller?.refresh(), 15000); this.requestUpdate('context'); }
  disconnectedCallback() { super.disconnectedCallback(); queueMicrotask(() => { if (!this.isConnected) { clearInterval(this.timer); this.timer = null; this.reportingOwner?.release(this); this.reportingOwner = null; this.controller?.dispose(); this.controller = null; for (const waiter of this.idleWaiters) waiter.resolve(); this.idleWaiters.clear(); } }); }
  async retry(problem) {
    if (this.retrying) return;
    this.retrying = true;
    try { if (problem.pluginId) await this.controller.retry(problem.pluginId); else await this.controller.refresh(); await this.whenIdle(problem.pluginId); }
    finally { this.retrying = false; }
  }
  render() { return html`${this.mounts}${this.reportingOwner ? nothing : contributionProblems([{ records: this.records, discovery: this.discovery }]).map(problem => html`
    <tg-alert tone="warning" .heading=${problem.heading} .message=${problem.message} title=${[...problem.diagnostics].join('\n')}></tg-alert>
    ${uiButton({ label: 'Повторить загрузку', icon: 'refresh', variant: 'outlined', color: 'gray', compact: true,
      busy: this.retrying, busyLabel: 'Загружаем…', onClick: () => void this.retry(problem) })}`)}`; }
}
if (!customElements.get('tg-contribution-slot')) customElements.define('tg-contribution-slot', ContributionSlot);
// Packages can coexist with an older bundled SDK in the same document. Owners
// opting into reporting use the versioned tag, never redefine a registered v1.
if (!customElements.get('tg-contribution-slot-v2')) customElements.define('tg-contribution-slot-v2', class extends ContributionSlot {});
