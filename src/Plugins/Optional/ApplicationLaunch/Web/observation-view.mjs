import { html, nothing, icon } from 'todograph:ui/sdk.mjs';
import { componentObservations, observedPresentation } from './observation-state.mjs';

export function renderObserved(widget, name, primaryInHeading = false) {
  return componentObservations(widget.observations?.values ?? [], name).map((group, index) => {
    const view = observedPresentation(group);
    return html`<div class=${`observation ${view.tone}`} aria-label=${`Наблюдение ${name}: ${view.label}`}>
      ${primaryInHeading && !index ? nothing : html`<span class="observation-status">${icon(view.icon)}${view.label}</span>`}
      <span class="observation-source">${group.source.label}${view.at ? html` · <time datetime=${view.at}>${new Date(view.at).toLocaleTimeString('ru-RU')}</time>` : ' · ещё не подтверждено'}</span>
    </div>`;
  });
}
export function renderObservationSources(widget) {
  const controller = widget.observations;
  return html`<section class="observation-sources" aria-label="Источники фонового состояния" aria-busy=${!controller.discovered && controller.discovering}>
    ${!controller.discovered && controller.discovering && !controller.values.length ? html`<div class="preloader" role="status" aria-label="Поиск фоновых источников">Подключаем фоновое состояние приложений</div>` : nothing}
    ${controller.error ? html`<p class="error" role="alert">Не все источники доступны: ${controller.error}<button @click=${() => controller.retry()}>Повторить поиск источников</button></p>` : nothing}
    ${controller.values.map(source => html`<div class="observation-source-state" aria-busy=${!source.value && source.reading}>
      ${!source.value && source.reading || source.value?.state === 'loading' ? html`<span class="preloader" role="status" aria-label=${`Первое наблюдение ${source.label}`}>${source.label}: готовим первые наблюдения</span>` : nothing}
      ${source.value?.sourceCoverage ? html`<p class="observation-coverage">${icon('info')}${source.label}: отдельный реестр. Пустой результат не отменяет прежний учёт и историю ниже.</p>` : nothing}
      ${source.value?.complete && !source.value.runs.length ? html`<p class="hint">В этом реестре записей пока нет.</p>` : nothing}
      ${source.value?.runs.some(run => !run.component && !source.names.has(run.manifestPath)) ? html`<p class="attention">Есть ещё не подтверждённые записи без имени приложения. Они не считаются остановленными.</p>` : nothing}
      ${source.error || source.value?.error ? html`<p class="error" role="alert">${source.label}: ${source.error || source.value.error} Последнее подтверждение сохранено.<button @click=${() => controller.retry(source)} ?disabled=${source.reading}>Повторить источник</button></p>` : nothing}
    </div>`)}
    ${controller.discovered && !controller.values.length && !controller.error ? html`<p class="observation-coverage">Отдельный фоновый источник не объявлен. Доступен прежний управляемый учёт.</p>` : nothing}
  </section>`;
}
