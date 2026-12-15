import { html, nothing } from 'lit';

export const buttonVariants = Object.freeze(['fill', 'outlined', 'fill-outlined']);
export const buttonColors = Object.freeze(['green', 'gray', 'yellow', 'red', 'orange', 'blue']);

/** UI-003: native button, shared presentation only. The caller owns the operation. */
export function uiButton({ label, variant = 'fill', color = 'green', icon = '', disabled = false, busy = false,
  busyLabel = label, allowWhileBusy = false, compact = false, onClick, className = '', title, hasPopup, pressed, ariaLabel } = {}) {
  if (!label || !buttonVariants.includes(variant) || !buttonColors.includes(color)) throw new TypeError('uiButton requires a label and a declared variant/color.');
  if (pressed !== undefined && typeof pressed !== 'boolean') throw new TypeError('uiButton pressed must be a boolean when supplied.');
  if (ariaLabel !== undefined && (typeof ariaLabel !== 'string' || !ariaLabel.trim())) throw new TypeError('uiButton ariaLabel must be a non-empty string when supplied.');
  const blocked = disabled || busy && !allowWhileBusy;
  return html`<button type="button" class=${`tg-button ${compact ? 'tg-button-compact ' : ''}${className}`.trim()}
    data-variant=${variant} data-color=${color} ?disabled=${blocked} aria-busy=${busy} aria-label=${busy ? busyLabel : ariaLabel ?? nothing}
    aria-pressed=${pressed ?? nothing}
    aria-haspopup=${hasPopup ?? nothing} title=${title ?? nothing}
    @click=${event => { if (!blocked) onClick?.(event); }}>
    ${busy ? html`<span class="tg-button-spinner" aria-hidden="true"></span>` : icon ? html`<span class="material-symbols-rounded" aria-hidden="true">${icon}</span>` : nothing}
    <span class="tg-button-label" role=${busy ? 'status' : nothing}>${busy ? busyLabel : label}</span>
  </button>`;
}
