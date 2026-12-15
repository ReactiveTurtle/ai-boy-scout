import { html, nothing, icon } from 'todograph:ui/sdk.mjs';
import { servicePresentation } from './progress.mjs';
import { readLaunchLinks } from './links.mjs';
import { actionKey } from './action-commands.mjs';
import { launchTiming } from './timing.mjs';
import { renderObserved } from './observation-view.mjs';

const labels = { Unknown: 'Состояние не подтверждено', NotStarted: 'Не запущен', Starting: 'Запускается', Running: 'Порты принадлежат процессу', Stopping: 'Останавливается', Stopped: 'Остановлен', Failed: 'Ошибка', Exited: 'Завершён', Conflict: 'Порт занят', WaitingForLaunch: 'Ожидает запуска', pending: 'Ожидает ответа', answered: 'Ответ сохранён', rejected: 'Получен отказ', cancelled: 'Обращение отменено', applied: 'Обработано', Undelivered: 'Доставка не подтверждена' };
export function renderServices(widget, services = widget.state.services) {
  return services.length ? html`<ul class="service-list">${services.map(service => {
    const view = servicePresentation(service), links = view.tone === 'error' ? [] : readLaunchLinks(service);
    return html`<li><div class="service-heading"><strong>${service.name}</strong><span class=${`badge ${view.tone}`}>${service.state === 'Unknown' ? labels.Unknown : view.label ?? labels[service.state] ?? service.state}</span></div>
     ${renderObserved(widget, service.name)}
     ${widget.startBlock?.(service) ? html`<p class="hint">${widget.startBlock(service)}</p>` : nothing}
    ${widget.state.independentComponents ? renderComponentActions(widget, service) : nothing}
    ${renderTiming(widget, service)}
    ${widget.state.independentComponents ? (service.actions ?? []).map(action => renderAction(widget, service, action)) : nothing}
    ${links.length ? html`<nav class="launch-links" aria-label=${`Адреса ${service.name}`}>${links.map(link => html`<a href=${link.url} target="_blank" rel="noopener noreferrer"><strong>${link.label}</strong><span>${link.url}</span></a>`)}</nav>` : nothing}
    ${view.progress ? html`<div class=${`script-progress ${view.tone}`} role="status" aria-label=${`Ход запуска ${service.name}`}><strong>${view.active ? 'Сейчас' : 'Последний сообщённый шаг'}</strong><p class="preserve">${view.progress.message}</p><span class="hint">Сообщение скрипта: <time datetime=${view.progress.at}>${new Date(view.progress.at).toLocaleTimeString()}</time></span></div>`
      : view.active ? html`<p class="hint progress-unavailable">Скрипт пока не сообщил текущий шаг. Живой процесс не означает готовность приложения.</p>` : nothing}
    ${service.processIds.length ? html`<p class="hint">PID: ${service.processIds.join(', ')}</p>` : nothing}
    ${service.exitCode != null ? html`<p class="hint">Код завершения: ${service.exitCode}</p>` : nothing}
    ${service.error ? html`<p class="error" role="alert">${service.error}</p>` : nothing}
    ${service.ports.length ? html`<ul class="ports">${service.ports.map(port => html`<li>Порт <code>${port.port}</code>: ${port.state === 'Owned' ? 'принадлежит этому экземпляру' : port.state === 'Free' ? 'свободен' : 'занят другим процессом'}${port.owners.length ? html` · PID ${port.owners.map(owner => owner.pid).join(', ')}` : nothing}</li>`)}</ul>` : html`<p class="hint">Порты в профиле не объявлены; по ним готовность не определяется.</p>`}
    <button @click=${() => { const output = new Set(widget.output); output.has(service.name) ? output.delete(service.name) : output.add(service.name); widget.output = output; }}>${icon('terminal')}${widget.output.has(service.name) ? 'Закрыть вывод' : 'Вывод сервиса'}</button>
    ${widget.output.has(service.name) ? html`<pre class="service-output" tabindex="0" aria-label=${`Вывод ${service.name}`}>${service.output.length ? service.output.join('\n') : 'Вывод ещё не получен.'}</pre><p class="hint">Показан весь вывод, доступный в ограниченном буфере runtime.</p>` : nothing}
  </li>`; })}</ul>` : html`<p>В сохранённом профиле пока нет сервисов. Подготовьте профиль в настройках проекта; команды здесь не создаются.</p>`;
}

export function renderComponents(widget) {
  const commands = widget.componentCommands;
  return html`<section class="independent-launch" aria-label="Независимые компоненты">
    <div class="component-toolbar"><div><h3>Приложения</h3><p class="hint">У каждого приложения своя панель запуска и остановки. Соседние приложения не запускаются автоматически.</p></div>
      <button class="danger" @click=${widget.stop} ?disabled=${!widget.canStop}>${icon('stop')}${widget.stopping ? 'Останавливаем все…' : 'Остановить все компоненты'}</button></div>
    <p class="hint">Доверенные скрипты выполняются с правами приложения. Сообщение скрипта и владение портом не заменяют отдельную проверку HTTP/E2E.</p>
    ${widget.state.startDisabledReason ? html`<p class="attention preserve">${widget.state.startDisabledReason}</p>` : nothing}
    ${widget.intent.pendingStop ? html`<p class="attention">Исход общей остановки ещё не подтверждён. Перечитайте статус; автоматического повтора нет.</p>` : nothing}
    <a class="settings-link" href=${`/projects/${encodeURIComponent(widget.projectId)}/settings#launch-provider`}>Настроить провайдер проекта</a>
    <div class="component-grid">${widget.state.services.map(service => {
      const pending = commands.pending(service.name), busy = commands.busy.has(service.name), error = commands.errors.get(service.name);
      const requires = widget.state.components?.find(component => component.name === service.name)?.requires ?? [];
      return html`<article class="card component-card" aria-label=${`Компонент ${service.name}`} aria-busy=${busy || ['Starting', 'Stopping'].includes(service.state)}>
        ${renderServices(widget, [service])}
        ${requires.length ? html`<p class="hint">Требует: ${requires.join(', ')}</p>` : nothing}
        ${busy ? html`<span class="preloader" role="status" aria-label=${`Команда ${service.name}`}>Команда выполняется; соседние компоненты доступны</span>` : nothing}
        ${error ? html`<p class="error preserve" role="alert">${error}</p>` : nothing}
        ${pending ? html`<p class="attention preserve">Сохранена исходная команда ${pending.kind === 'start' ? 'Start' : 'Stop'}. Исход ещё проверяется; повтор не отправляется.</p><button @click=${() => commands.reconcile()}>Проверить исходную квитанцию</button>` : nothing}
        ${service.startDisabledReason && !service.canStop && !['Starting', 'Stopping'].includes(service.state) ? html`<p class="hint preserve">${service.startDisabledReason}</p>` : nothing}
        ${service.stopDisabledReason ? html`<p class="hint preserve">${service.stopDisabledReason}</p>` : nothing}
      </article>`;
    })}</div>
  </section>`;
}

function renderComponentActions(widget, service) {
  const commands = widget.componentCommands;
  return html`<div class="actions component-actions"><button class="primary" aria-label=${`Запустить ${service.name}`} @click=${() => commands.send(service.name, 'start')} ?disabled=${!commands.can(service, 'start')}>${icon('play_arrow')}Запустить</button>
    <button class="danger" aria-label=${`Остановить ${service.name}`} @click=${() => commands.send(service.name, 'stop')} ?disabled=${!commands.can(service, 'stop')}>${icon('stop')}Остановить</button>
    ${service.state === 'Unknown' ? html`<button @click=${() => widget.load()}>${icon('refresh')}Проверить состояние</button>` : nothing}</div>`;
}

function renderAction(widget, service, action) {
  const commands = widget.actionCommands, key = actionKey(service.name, action.id), pending = commands.pending(service.name, action.id), op = action.operation;
  const busy = commands.busy.has(key) || ['Reserved', 'Running', 'Cancelling'].includes(op?.state), progress = op ? servicePresentation({ state: busy ? 'Running' : 'Stopped', processIds: [], output: op.output }).progress : null;
  const status = { Reserved: 'Принято', Running: 'Выполняется', Cancelling: 'Отменяется', Succeeded: 'Завершено', Failed: 'Ошибка', Cancelled: 'Отменено', Unknown: 'Состояние не подтверждено', Waiting: 'Состояние не подтверждено' };
  return html`<section class="component-action" aria-label=${`Действие ${action.title}`} aria-busy=${busy}>
    <div class="developer-tools-heading"><h4>Инструменты разработчика</h4><div class="component-actions"><button aria-label=${action.title} @click=${() => commands.run(service.name, action.id)} ?disabled=${!commands.can(service, action)}>${icon('build')}${action.title}</button></div></div>
    <p class="hint action-description">${action.description}</p>
    ${op ? renderTiming(widget, op, true) : nothing}
    ${busy ? html`<span class="preloader" role="status" aria-label=${`Выполнение ${action.title}`}>${progress?.message ?? 'Операция выполняется; остальные компоненты доступны'}</span>` : nothing}
    ${op ? html`<div class=${`action-result ${op.state === 'Failed' || op.state === 'Unknown' ? 'error' : ''}`} role="status"><strong>${action.title}: ${status[op.state] ?? op.state}</strong>
      ${!busy && progress ? html`<p>${progress.message}</p>` : nothing}<span class="hint">Операция ${op.operationId} · <time datetime=${op.updatedAt}>${new Date(op.updatedAt).toLocaleTimeString()}</time>${op.exitCode != null ? ` · код ${op.exitCode}` : ''}</span></div>` : nothing}
    ${op?.error ? html`<p class="error preserve" role="alert">${op.error}</p>` : nothing}
    ${commands.errors.has(key) ? html`<p class="error preserve" role="alert">${commands.errors.get(key)}</p>` : nothing}
    ${!busy && action.disabledReason ? html`<p class="hint preserve">${action.disabledReason}</p><a href=${`/projects/${encodeURIComponent(widget.projectId)}/settings#launch-provider`}>Настройка провайдера и доступа</a>` : nothing}
    ${pending ? html`<p class="attention">Сохранена исходная операция ${pending.body.operationId}. Повтор не отправляется.</p><button @click=${() => commands.reconcile()}>Проверить исходную операцию</button>` : nothing}
    ${pending && commands.missing.has(key) ? html`<p class="hint preserve">Квитанция не найдена. Можно снять только ожидание в этом браузере, сохранив UUID в истории. Это не отменяет серверную операцию и не подтверждает её исход; проверка допуска новой сборки остаётся у host.</p><button @click=${() => commands.retireMissing(service.name, action.id)} ?disabled=${!!widget.readError || commands.busy.has(key)}>Снять ожидание, сохранить UUID</button>` : nothing}
    ${op?.canCancel ? html`<button @click=${() => commands.cancel(service.name, action)} ?disabled=${commands.busy.has(key) || !!widget.readError}>Отменить только эту операцию</button>` : nothing}
    ${op?.output?.length ? html`<button @click=${() => { const items = new Set(widget.output); items.has(key) ? items.delete(key) : items.add(key); widget.output = items; }}>${widget.output.has(key) ? 'Закрыть журнал действия' : 'Журнал действия'}</button>${widget.output.has(key) ? html`<pre class="service-output" tabindex="0" aria-label=${`Журнал ${action.title}`}>${op.output.join('\n')}</pre>` : nothing}` : nothing}
  </section>`;
}

function renderTiming(widget, value, action = false) {
  const timing = launchTiming(value, widget.lastRead, widget.timingNow, { action, stale: !!widget.readError });
  if (!timing) return nothing;
  return html`<section class="launch-timing" aria-label=${action ? 'Время действия' : 'Время запуска'}>
    ${timing.phase ? html`<strong class="timing-phase">${icon('schedule')}${timing.phase.label} · <span>${timing.phase.elapsed}</span></strong>` : nothing}
    <p class="timing-total">${timing.label}: <strong>${timing.elapsed}</strong></p>
    ${timing.reported ? html`<p class="hint timing-source">По сообщению скрипта; не отдельная проверка HTTP/E2E.</p>` : nothing}
    ${timing.stages.length ? html`<ul class="timing-stages" aria-label="Этапы из доступного вывода">${timing.stages.map(stage => html`<li>${stage.label}: <strong>${stage.elapsed}</strong></li>`)}</ul>` : nothing}
    ${timing.incomplete ? html`<p class="hint timing-incomplete">Полная история этапов недоступна; общее время — от сохранённого начала попытки.</p>` : nothing}
  </section>`;
}
