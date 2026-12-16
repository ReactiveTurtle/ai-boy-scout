import { html, nothing, icon, uiButton } from 'todograph:ui/sdk.mjs';
import { indicatorSummary } from './indicator-state.mjs';
import { renderLaunchControls } from './summary-view.mjs';

export function renderIndicatorSummary(widget) {
  if (widget.context.tree?.main) return nothing;
  const view = indicatorSummary(widget);
  const label = ['Управление запуском', ...view.indicators.map(dot => `${dot.name}: ${dot.label}`)].join('. ');
  return html`<span class="indicator-strip">
    <button type="button" class="indicator-group" aria-label=${label} aria-haspopup="dialog" aria-expanded=${widget.controlsOpen} aria-controls="launch-controls"
      @click=${event => widget.openControls(event)}>
      ${view.initial ? html`<span class="spinner" role="status" aria-label="Получаем состояние сервисов"></span>` : view.indicators.length ? view.indicators.map(dot => html`<span class=${`service-dot ${dot.state}`} data-component=${dot.name} data-state=${dot.state} role="img" aria-label=${`${dot.name}: ${dot.label}`} title=${dot.title}>${dot.state === 'unknown' ? '?' : dot.state === 'failed' ? '×' : nothing}</span>`) : icon('help_outline')}
    </button>
    ${view.warnings.length ? html`<button type="button" class="indicator-warning" aria-label=${`Предупреждения запуска: ${view.warnings.join('. ')}`} aria-haspopup="dialog" aria-controls="launch-controls" title=${view.warnings.join('\n')}
      @click=${event => widget.openControls(event)}>${icon('warning')}</button>` : nothing}
  </span>
  <section id="launch-controls" class="launch-popover" popover="auto" role="dialog" aria-label="Управление запуском" @toggle=${event => widget.controlsToggle(event)}
    @keydown=${event => { if (event.key === 'Escape') { event.preventDefault(); event.stopPropagation(); widget.closeControls(true); } }}>
    <header class="launch-popover-header"><h2>Запуск приложений</h2>${uiButton({ label: 'Закрыть', icon: 'close', variant: 'outlined', color: 'gray', compact: true, onClick: () => widget.closeControls(true) })}</header>
    ${widget.controlsOpen && !widget.state && widget.reading ? html`<p class="launch-loading" role="status" aria-busy="true"><span class="spinner"></span> Проверяем доступные действия…</p>` : renderLaunchControls(widget)}
  </section>`;
}
