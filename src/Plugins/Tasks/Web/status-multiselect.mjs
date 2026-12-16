import { PluginWidget, html, nothing, uiButton } from 'todograph:ui/sdk.mjs';
import { css, unsafeCSS } from 'lit';
import { repeat } from 'lit/directives/repeat.js';
import { styleMap } from 'lit/directives/style-map.js';
import { live } from 'lit/directives/live.js';
import { autoUpdate, computePosition, offset, flip, shift, size } from '@floating-ui/dom';
import { statusBadge } from './statuses.mjs';
import styles from './styles.scss';

// Presentation-only owner widget. The monitor owns selected IDs, page requests,
// All/None semantics and storage. No commands or independent preference copy.
class StatusMultiselect extends PluginWidget {
  static styles = [PluginWidget.styles, css`${unsafeCSS(styles)}`];
  static properties = { ...PluginWidget.properties, options: { attribute: false }, selected: { attribute: false },
    countsReady: { type: Boolean }, opened: { state: true }, query: { state: true }, positionError: { state: true } };
  constructor() { super(); this.options = []; this.selected = null; this.countsReady = false; this.opened = false; this.query = ''; this.positionError = ''; this.cycle = 0; }
  updated() {
    const trigger = this.renderRoot.querySelector('.status-filter-trigger');
    trigger?.setAttribute('aria-expanded', String(this.opened)); trigger?.setAttribute('aria-controls', 'status-picker');
  }
  disconnectedCallback() { this.close(false); super.disconnectedCallback(); }
  async toggle() {
    const popup = this.renderRoot.querySelector('[popover]');
    if (popup.matches(':popover-open')) { this.close(true); return; }
    this.query = ''; this.positionError = ''; const cycle = ++this.cycle;
    await this.updateComplete; if (!this.isConnected || cycle !== this.cycle) return;
    const trigger = this.renderRoot.querySelector('.status-filter-trigger');
    popup.style.visibility = 'hidden'; popup.showPopover(); this.opened = true;
    this.cleanup?.();
    this.cleanup = autoUpdate(trigger, popup, () => {
      void computePosition(trigger, popup, { strategy: 'fixed', placement: 'bottom-start', middleware: [offset(6), flip({ padding: 12 }), shift({ padding: 12 }),
        size({ padding: 12, apply: ({ availableHeight, elements }) => { elements.floating.style.maxHeight = `${Math.max(0, availableHeight)}px`; } })] })
        .then(({ x, y }) => {
          if (this.isConnected && cycle === this.cycle && popup.matches(':popover-open')) {
            Object.assign(popup.style, { left: `${x}px`, top: `${y}px`, visibility: 'visible' });
            if (!this.focusedOnOpen) { this.renderRoot.querySelector('input[type=search]')?.focus(); this.focusedOnOpen = true; }
          }
        }).catch(() => {
          if (cycle !== this.cycle) return;
          this.close(true); this.positionError = 'Не удалось открыть список статусов. Попробуйте открыть его снова.';
        });
    });
  }
  close(focus) {
    this.cycle++; this.cleanup?.(); this.cleanup = null; this.focusedOnOpen = false;
    const popup = this.renderRoot?.querySelector('[popover]');
    if (popup?.matches(':popover-open')) popup.hidePopover(); this.opened = false;
    if (focus && this.isConnected) this.renderRoot.querySelector('.status-filter-trigger')?.focus();
  }
  toggled(event) { if (event.newState === 'closed') this.close(false); }
  choose(ids) { this.dispatchEvent(new CustomEvent('status-selection', { detail: { ids }, bubbles: true, composed: true })); }
  check(id, checked) {
    const ids = new Set(this.selected ?? this.options.map(row => row.id));
    if (checked) ids.add(id); else ids.delete(id); this.choose([...ids]);
    // The owner may reject the same value repeatedly without changing any Lit
    // property. Always reconcile the native checkbox against the accepted value.
    this.requestUpdate();
  }
  keys(event) {
    if (event.key === 'Escape') { event.preventDefault(); event.stopPropagation(); this.close(true); return; }
    if (!['ArrowDown', 'ArrowUp', 'Home', 'End'].includes(event.key)) return;
    const items = [...this.renderRoot.querySelectorAll('.status-filter-choice input')];
    const index = items.indexOf(this.renderRoot.activeElement);
    if (index < 0 && !(event.key === 'ArrowDown' && event.target.type === 'search')) return;
    if (!items.length) return;
    const next = event.key === 'Home' ? 0 : event.key === 'End' ? items.length - 1 : Math.max(0, Math.min(items.length - 1, index + (event.key === 'ArrowDown' ? 1 : -1)));
    event.preventDefault(); items[next].focus();
  }
  render() {
    const query = this.query.trim().toLocaleLowerCase('ru');
    const options = this.options.filter(row => !query || row.name.toLocaleLowerCase('ru').includes(query) || row.id.toLowerCase().includes(query));
    return html`${uiButton({ label: this.selected === null ? 'Статусы: все' : `Статусы: выбрано ${this.selected.length}`, icon: 'filter_list',
      variant: 'outlined', color: 'gray', compact: true, className: 'status-filter-trigger', hasPopup: 'dialog', onClick: () => this.toggle() })}
      <div id="status-picker" class="status-picker" popover="auto" role="dialog" aria-label="Выбор статусов" @toggle=${this.toggled} @keydown=${this.keys}>
        <div class="toolbar"><h3>Показывать статусы</h3>${uiButton({ label: 'Закрыть', variant: 'outlined', color: 'gray', compact: true, onClick: () => this.close(true) })}</div>
        <label>Поиск статуса<input type="search" maxlength="128" .value=${this.query} @input=${event => this.query = event.target.value} placeholder="Название или ID" /></label>
        <div class="status-filter-heading"><p class="hint">Выбор применяется сразу и сохраняется в этом браузере.</p><div class="actions">${uiButton({ label: 'Все статусы', variant: 'outlined', color: 'gray', compact: true, onClick: () => this.choose(null) })}${uiButton({ label: 'Снять всё', variant: 'outlined', color: 'gray', compact: true, onClick: () => this.choose([]) })}</div></div>
        <div class="status-filter-options" role="group" aria-label="Показывать статусы">${repeat(options, row => row.id, row => html`<label class="status-filter-choice"><input type="checkbox" value=${row.id} .checked=${live(this.selected === null || this.selected.includes(row.id))} @change=${event => this.check(row.id, event.target.checked)} /><span class="badge" style=${styleMap(statusBadge(row.color))}>${row.name}</span>${this.countsReady && Number.isInteger(row.count) ? html`<span class="status-filter-count">${row.count}</span>` : nothing}</label>`)}</div>
        ${!options.length ? html`<p class="hint">${this.options.length ? 'Статусы не найдены. Измените поиск.' : 'Статусы появятся после загрузки задач Jira.'}</p>` : nothing}
      </div>${this.positionError ? html`<tg-alert tone="error" heading="Список статусов не открыт" .message=${this.positionError}></tg-alert>` : nothing}`;
  }
}
customElements.define('tg-status-multiselect', StatusMultiselect);
