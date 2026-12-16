import { html, nothing, icon, uiButton } from 'todograph:ui/sdk.mjs';
import { componentObservations, observationNames } from './observation-state.mjs';
import { compactComponent } from './compact-summary.mjs';
import { actionKey } from './action-commands.mjs';
import { summaryReads } from './summary-reads.mjs';
import { worktreeUnavailable, shouldReadSummary } from './summary-state.mjs';
import { renderRecovery } from './recovery.mjs';

export function renderLaunchControls(widget) {
  if (widget.context.tree?.main) return html`<span class="unsupported">${icon('info')}Запуск: откройте рабочую копию ветки</span>`;
  const unavailable = worktreeUnavailable(widget.context.tree), observed = observationNames(widget.observations.values);
  const processAttention = unavailable && shouldReadSummary(widget);
  const reads = summaryReads(widget.state, widget.readError, widget.observations);
  const observationError = reads.errors.length || reads.warnings.length;
  if (unavailable && !processAttention && !widget.reading && !widget.readError && !widget.commandError && !widget.notice && !observationError)
    return html`<button class="check-processes" @click=${() => widget.load(true)}>${icon('refresh')}Проверить процессы</button>${renderRecovery(widget)}`;
  const names = [...new Set([...(widget.state?.services.map(service => service.name) ?? []), ...observed, ...Object.keys(widget.intent?.componentCommands ?? {})])];
  const initial = !unavailable && !widget.state && !names.length && (widget.reading || reads.pending || !reads.errors.length), commands = widget.componentCommands;
  const components = names.map(name => {
    const managed = widget.state?.services.find(service => service.name === name), service = managed ?? { name, canStart: false, canStop: false };
    const groups = componentObservations(widget.observations.values, name), pending = commands.pending(name), busy = commands.busy.has(name);
    // A build has its own button/result: do not report the process as running,
    // failed or "executing" just because its independent action changed state.
    const view = compactComponent(managed ? { ...managed, actions: [] } : managed, groups, pending), startBlock = widget.startBlock(service);
    const reason = [...new Set([commands.errors.get(name), managed?.error, startBlock, managed?.startDisabledReason, managed?.stopDisabledReason].filter(Boolean))].join('\n');
    const kind = view.kind === 'check' ? 'start' : view.kind;
    const tone = pending ? 'attention' : commands.errors.has(name) ? 'error' : view.status.tone;
    const label = pending ? 'Проверяем результат' : commands.errors.has(name) ? 'Ошибка команды' : view.shortLabel === 'Состояние не подтверждено' ? 'Не подтверждено' : view.shortLabel;
    const ordinaryStopped = managed && ['NotStarted', 'Stopped', 'Exited'].includes(managed.state) && tone === 'neutral' && !reason && !busy && !pending && !view.observed.length;
    const needsCheck = view.kind === 'check' || !!pending && !busy || commands.errors.has(name);
    return html`<li class=${`component-status ${tone}${managed?.actions?.length ? ' with-action' : ''}`} aria-label=${`${name}: ${label}`} aria-description=${reason || nothing} aria-busy=${busy || view.status.tone === 'pending'}>
      <div class="component-copy"><strong>${name}</strong>${ordinaryStopped ? nothing : html`<span class="component-label" title=${reason || 'Статус процесса; HTTP/E2E-готовность проверяется отдельно.'}>${busy || view.status.tone === 'pending' ? html`<span class="spinner" role="status" aria-label=${`Команда ${name}`}></span>` : icon(tone === 'error' ? 'error' : view.status.icon)}${busy ? 'Команда выполняется' : label}</span>`}
      </div>
      ${widget.state?.independentComponents ? html`<div class="component-buttons">${view.kind !== 'check' && kind ? html`<button class=${kind === 'stop' ? 'stop-command' : 'start-command'} aria-label=${`${kind === 'stop' ? 'Остановить' : 'Запустить'} ${name}`} title=${reason || nothing} ?disabled=${widget.actionBlocked(service) || !commands.can(service, kind)} @click=${() => widget.command(service, kind)}>${icon(kind === 'stop' ? 'stop' : 'play_arrow')}${kind === 'stop' ? 'Остановить' : 'Запустить'}</button>` : nothing}
        ${needsCheck ? renderCheckButton(widget, name) : nothing}
        ${(managed?.actions ?? []).map(action => renderActionButton(widget, service, action))}
      </div>` : nothing}
    </li>`;
  });
  return html`<section class="summary" aria-label="Запуск приложений worktree" aria-busy=${initial}>
    ${processAttention ? html`<tg-alert tone="warning" heading="Проверьте процессы и незавершённые команды" message="Есть сведения о работающих процессах или незавершённых командах этого worktree. Их состояние показано ниже. Недоступность папки не подтверждает остановку процессов." action-label="Проверить процессы" busy-label="Проверяем процессы" .busy=${widget.reading} @alertaction=${() => widget.load(true)}></tg-alert>` : unavailable && widget.reading ? html`<span class="preloader" role="status" aria-label="Проверка процессов worktree">Проверяем процессы</span>` : nothing}
    ${initial ? html`<div class="launch-loading preloader" role="status" aria-label="Проверка состояния приложений">Проверяем состояние приложений</div>` : nothing}
    <div class="summary-row">
      ${components.length ? html`<ul class="components" aria-label="Приложения worktree">${components}</ul>` : widget.state ? html`<p class="hint">${widget.state.startDisabledReason || 'Состояния приложений не получены.'}</p>` : nothing}
      <div class="summary-meta">
        ${reads.first ? html`<span class="summary-checked" title=${`Последние успешные подтверждения разных источников: ${new Date(reads.first).toLocaleString('ru-RU')}${reads.last !== reads.first ? ' — ' + new Date(reads.last).toLocaleString('ru-RU') : ''}. Не время запуска и не проверка HTTP-готовности.`}>${icon('schedule')}Статусы на <time datetime=${reads.first}>${new Date(reads.first).toLocaleTimeString('ru-RU')}</time>${reads.last !== reads.first ? html`–<time datetime=${reads.last}>${new Date(reads.last).toLocaleTimeString('ru-RU')}</time>` : nothing}</span>` : nothing}
        ${!initial && reads.pending ? html`<span class="preloader" role="status" aria-busy="true" aria-label="Проверка остальных приложений">Проверяем остальные приложения</span>` : nothing}
      </div>
    </div>
    ${widget.state && !widget.state.independentComponents ? html`<p class="hint">Этот профиль не поддерживает отдельные кнопки запуска. Выберите совместимый провайдер в настройках проекта.</p>` : nothing}
    ${widget.commandError ? html`<p class="error" role="alert">${widget.commandError}</p>` : nothing}
    ${widget.verification ? html`<p class="verification-result" role="status">${widget.verification.message}</p>` : nothing}
    ${reads.errors.length || reads.warnings.length ? html`<tg-alert class="summary-read-error" .tone=${reads.errors.length ? 'error' : 'warning'}
      heading="Состояние части приложений не подтверждено" .message=${[...reads.errors, ...reads.warnings,
        reads.first ? 'Уже полученные статусы и время последних успешных проверок сохранены.' : 'Успешных подтверждений состояния пока нет.'].join('\n')}
      action-label="Повторить проверку" busy-label="Проверяем состояние" .busy=${!!widget.reading || reads.busy} @alertaction=${() => widget.retryReads()}></tg-alert>` : nothing}
    ${widget.notice ? html`<p class="hint" role="status">${widget.notice}</p>` : nothing}
    ${renderRecovery(widget)}
  </section>`;
}

function renderActionButton(widget, service, action) {
  const commands = widget.actionCommands, key = actionKey(service.name, action.id), state = action.operation?.state;
  const pending = commands.pending(service.name, action.id), busy = commands.busy.has(key) || ['Reserved', 'Running', 'Cancelling'].includes(state);
  const unknown = !!pending || ['Unknown', 'Waiting'].includes(state);
  const label = ({ Reserved: 'В очереди', Running: 'Выполняется', Cancelling: 'Отменяется' })[state] ?? 'Отправляем';
  const reason = commands.errors.get(key) || action.operation?.error || action.disabledReason || action.description;
  return html`<span class="compact-action" aria-label=${action.title}>
    ${uiButton({ label: action.title, icon: 'build', variant: 'outlined', color: 'gray', compact: true, busy, busyLabel: label,
      disabled: unknown || !commands.can(service, action), title: reason, onClick: () => commands.run(service.name, action.id) })}
    ${unknown || commands.errors.has(key) || ['Succeeded', 'Failed', 'Cancelled'].includes(state) ? html`<span class="action-result"><span class=${`action-outcome ${unknown || commands.errors.has(key) || state === 'Failed' ? 'attention' : ''}`} role="status" title=${reason || nothing}>${unknown ? 'Исход не подтверждён' : commands.errors.has(key) || state === 'Failed' ? 'Ошибка действия' : state === 'Cancelled' ? 'Отменено' : 'Готово'}</span>${unknown ? renderCheckButton(widget, service.name) : nothing}</span>` : nothing}
  </span>`;
}

function renderCheckButton(widget, name) {
  return uiButton({ label: 'Проверить', icon: 'refresh', variant: 'outlined', color: 'gray', compact: true,
    title: `Проверить состояние ${name}. Только чтение, без повторного запуска.`,
    busy: widget.checking === name, busyLabel: 'Проверяем',
    disabled: !!widget.checking || widget.reading || widget.observations.discovering || widget.observations.values.some(source => source.reading),
    onClick: () => widget.checkState(name) });
}
