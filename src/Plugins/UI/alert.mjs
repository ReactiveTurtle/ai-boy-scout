import { LitElement, html, css, unsafeCSS, nothing } from 'lit';
import stylesheet from './styles.scss';
import styles from './alert.scss';

const presentations = {
  info: { icon: 'info', role: 'status' },
  success: { icon: 'check_circle', role: 'status' },
  warning: { icon: 'warning', role: 'status' },
  error: { icon: 'error', role: 'alert' },
};

/** Inline alert v1. Presentation only: the consumer owns data, retry and permissions. */
export class UiAlert extends LitElement {
  static properties = {
    heading: {}, message: {}, tone: { reflect: true },
    actionLabel: { attribute: 'action-label' }, busyLabel: { attribute: 'busy-label' },
    busy: { type: Boolean }, disabled: { type: Boolean },
  };
  static styles = [css`${unsafeCSS(stylesheet)}`, css`${unsafeCSS(styles)}`];
  constructor() {
    super(); this.heading = ''; this.message = ''; this.tone = 'info';
    this.actionLabel = ''; this.busyLabel = 'Выполняем действие'; this.busy = false; this.disabled = false;
  }
  act() {
    if (!this.busy && !this.disabled)
      this.dispatchEvent(new CustomEvent('alertaction', { bubbles: true, composed: true }));
  }
  renderAction() {
    return this.actionLabel ? html`<button type="button" class="alert-action" ?disabled=${this.busy || this.disabled} aria-busy=${this.busy} @click=${this.act}>
      ${this.busy ? html`<span class="action-spinner" aria-hidden="true"></span>` : nothing}${this.busy ? this.busyLabel : this.actionLabel}
    </button>` : nothing;
  }
  render() {
    const tone = Object.hasOwn(presentations, this.tone) ? this.tone : 'info';
    const presentation = presentations[tone];
    return html`<div class=${'alert ' + tone} role=${presentation.role} aria-labelledby="alert-heading" aria-describedby="alert-message">
      <span class="material-symbols-rounded alert-icon" aria-hidden="true">${presentation.icon}</span>
      <div class="copy"><p class="heading" id="alert-heading">${this.heading}</p><p class="message" id="alert-message">${this.message}</p></div>
      ${this.renderAction()}
    </div>`;
  }
}
if (!customElements.get('tg-alert')) customElements.define('tg-alert', UiAlert);

/** v2 adds owner-rendered UI-003 action placement without redefining an older bundled v1. */
export class UiActionAlert extends UiAlert {
  renderAction() { return html`<slot name="action">${super.renderAction()}</slot>`; }
}
if (!customElements.get('tg-alert-v2')) customElements.define('tg-alert-v2', UiActionAlert);
