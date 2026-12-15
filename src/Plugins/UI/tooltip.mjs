import { LitElement, html, css, unsafeCSS } from 'lit';
import { autoUpdate, computePosition, offset, flip, shift } from '@floating-ui/dom';
import styles from './tooltip.scss';

/** Text-only tooltip. The native top layer avoids clipping by the owner's cards;
 * Floating UI positions it without portal access to the host's DOM. */
export class UiTooltip extends LitElement {
  static properties = { message: { type: String }, opened: { state: true } };
  static styles = css`${unsafeCSS(styles)}`;
  constructor() {
    super(); this.message = ''; this.opened = false; this.cycle = 0;
    this.hovered = false; this.focused = false; this.tipHovered = false;
  }
  disconnectedCallback() {
    this.hide(); this.hovered = false; this.focused = false; this.tipHovered = false;
    super.disconnectedCallback();
  }
  updated(changed) { if (changed.has('message') && !this.message.trim()) this.hide(); }
  cancelClose() { clearTimeout(this.closeTimer); this.closeTimer = null; }
  async show() {
    this.cancelClose();
    if (!this.message.trim() || this.opened) return;
    const cycle = ++this.cycle;
    await this.updateComplete;
    if (!this.isConnected || cycle !== this.cycle) return;
    const tip = this.renderRoot.querySelector('[popover]'), anchor = this.renderRoot.querySelector('.trigger');
    tip.style.visibility = 'hidden'; tip.showPopover(); this.opened = true;
    this.cleanup?.();
    this.cleanup = autoUpdate(anchor, tip, () => {
      void computePosition(anchor, tip, { strategy: 'fixed', placement: 'top', middleware: [offset(8), flip({ padding: 8 }), shift({ padding: 8 })] })
        .then(({ x, y }) => {
          if (this.isConnected && cycle === this.cycle && tip.matches(':popover-open'))
            Object.assign(tip.style, { left: `${x}px`, top: `${y}px`, visibility: 'visible' });
        }).catch(() => { if (cycle === this.cycle) this.hide(); });
    });
  }
  hide() {
    this.cancelClose(); this.cycle++; this.cleanup?.(); this.cleanup = null; this.tipHovered = false;
    const tip = this.renderRoot?.querySelector('[popover]');
    if (tip?.matches(':popover-open')) tip.hidePopover();
    this.opened = false;
  }
  scheduleClose() {
    this.cancelClose();
    if (!this.hovered && !this.focused && !this.tipHovered)
      this.closeTimer = setTimeout(() => this.hide(), 120);
  }
  toggle(event) {
    if (event.newState !== 'closed') return;
    this.cycle++; this.cleanup?.(); this.cleanup = null; this.opened = false; this.tipHovered = false; this.cancelClose();
  }
  render() {
    return html`<span class="trigger" tabindex="0" aria-describedby=${this.message.trim() ? 'tooltip-text' : ''}
      @pointerenter=${() => { this.hovered = true; void this.show(); }}
      @pointerleave=${() => { this.hovered = false; this.scheduleClose(); }}
      @focusin=${() => { this.focused = true; void this.show(); }}
      @focusout=${() => { this.focused = false; this.scheduleClose(); }}
      @keydown=${event => { if (event.key === 'Escape') this.hide(); }}><slot></slot></span>
      <div id="tooltip-text" role="tooltip" popover="auto" @toggle=${this.toggle}
        @pointerenter=${() => { this.tipHovered = true; this.cancelClose(); }}
        @pointerleave=${() => { this.tipHovered = false; this.scheduleClose(); }}>${this.message}</div>`;
  }
}

// Explicit opt-in: ordinary SDK consumers do not register an unused custom element.
export function registerTooltip() {
  if (!customElements.get('tg-tooltip')) customElements.define('tg-tooltip', UiTooltip);
}
