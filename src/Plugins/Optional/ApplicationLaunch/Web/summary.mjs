import { PluginWidget } from 'todograph:ui/sdk.mjs';
import { css, unsafeCSS } from 'lit';
import { scopeKey } from './state.mjs';
import { validateSummaryState, worktreeUnavailable, shouldReadSummary } from './summary-state.mjs';
import styles from './summary.scss';
import { ComponentCommands } from './component-commands.mjs';
import { ActionCommands, actionKey } from './action-commands.mjs';
import { LaunchIntentSync } from './intent-sync.mjs';
import { LaunchObservations } from './observations.mjs';
import { renderIndicatorSummary } from './indicator-view.mjs';
import { readIndicators } from './indicator-reads.mjs';
import { LaunchRecoveryUi } from './recovery.mjs';
import { autoUpdate, computePosition, offset, flip, shift } from '@floating-ui/dom';

class ApplicationLaunchSummary extends PluginWidget {
  static properties = { ...PluginWidget.properties, state: { state: true }, reading: { state: true }, readError: { state: true }, commandError: { state: true }, checking: { state: true }, verification: { state: true }, controlsOpen: { state: true } };
  static styles = [PluginWidget.styles, css`${unsafeCSS(styles)}`];
  constructor() {
    super(); this.pluginId = 'application-launch'; this.state = null; this.reading = false; this.readError = ''; this.sequence = 0;
    this.intent = {}; this.intentSync = new LaunchIntentSync(this); this.componentCommands = new ComponentCommands(this);
    this.actionCommands = new ActionCommands(this); this.commandError = ''; this.checking = ''; this.verification = null; this.controlsOpen = false; this.popoverCycle = 0;
    this.observations = new LaunchObservations(this);
    this.recovery = new LaunchRecoveryUi(this);
  }
  get projectEndpoint() { return `/api/projects/${encodeURIComponent(this.projectId)}`; }
  get endpoint() { return this.projectEndpoint + '/worktree/application'; }
  current(address) { return this.isConnected && address === this.address; }
  save() { return this.intentSync.save(); }
  startBlock(service) { return worktreeUnavailable(this.context.tree) ? 'Путь worktree недоступен. Восстановите путь и обновите список перед запуском.' : this.observations.blockStart(service.name); }
  connectedCallback() {
    super.connectedCallback();
    this.intentSync.connect();
    this.observations.reset();
    if (this.address) this.intent = this.intentSync.restore();
    this.timer = setInterval(() => {
      if (this.context.active === false) return;
      void this.observations.load();
      void this.loadIndicators();
      if (this.controlsOpen && performance.now() - (this.managementRequestedAt ?? -Infinity) >= 10000) void this.load();
      if (this.controlsOpen) void this.recovery.load();
    }, 3000);
    if (this.address && this.context.active !== false) { void this.loadIndicators(); void this.observations.load(); }
    this.requestUpdate('context');
  }
  disconnectedCallback() {
    this.indicatorAbort?.abort(); this.indicatorAbort = null;
    this.closeControls();
    this.intentSync.disconnect();
    this.observations.dispose();
    clearInterval(this.timer); this.abort?.abort(); this.sequence++; this.reading = false; this.checking = ''; this.verification = null;
    super.disconnectedCallback();
  }
  updated(changed) {
    if (!changed.has('context')) return;
    const address = scopeKey(this.projectId, this.directory) + ':' + (this.context.epoch ?? 0);
    const changedAddress = address !== this.address, activated = this.wasActive === false && this.context.active !== false;
    const unavailable = worktreeUnavailable(this.context.tree), restored = this.wasUnavailable === true && !unavailable;
    this.wasUnavailable = unavailable;
    this.wasActive = this.context.active !== false;
    if (changedAddress) {
      this.indicatorAbort?.abort(); this.indicatorAbort = null; this.indicators = null; this.indicatorError = '';
      this.closeControls();
      this.abort?.abort(); this.sequence++; this.address = address; this.state = null; this.readError = ''; this.notice = ''; this.reading = false;
      this.commandError = ''; this.checking = ''; this.verification = null; this.intent = this.intentSync.restore(); this.componentCommands = new ComponentCommands(this);
      this.actionCommands = new ActionCommands(this);
      this.recovery = new LaunchRecoveryUi(this);
      this.observations.reset();
    }
    if (this.context.active === false) { this.closeControls(); this.indicatorAbort?.abort(); this.indicatorAbort = null; }
    if (this.context.active !== false && (changedAddress || activated || restored)) { void this.loadIndicators(); void this.observations.load(); }
  }
  async loadIndicators() {
    if (!this.isConnected || !this.projectId || !this.directory || this.context.tree?.main || this.indicatorAbort) return;
    const abort = this.indicatorAbort = new AbortController(), address = this.address;
    const current = () => this.current(address) && this.indicatorAbort === abort;
    try {
      const result = await readIndicators(this, this.directory, AbortSignal.any([abort.signal, AbortSignal.timeout(15000)]));
      if (!current()) return;
      this.indicators = result; this.indicatorError = '';
    } catch (error) {
      if (current()) this.indicatorError = 'Статусы не обновлены. Откройте панель запуска для проверки.';
    } finally {
      if (current()) { this.indicatorAbort = null; this.requestUpdate(); }
    }
  }
  async load(explicit = false) {
    if (!this.controlsOpen && !explicit) return this.loadIndicators();
    if (!this.isConnected || !this.projectId || !this.directory || this.context.tree?.main || this.reading || !shouldReadSummary(this, explicit)) return;
    const address = this.address, sequence = ++this.sequence, directory = this.directory;
    const current = () => this.isConnected && this.address === address && this.sequence === sequence;
    const abort = this.abort = new AbortController(); this.reading = true;
    this.managementRequestedAt = performance.now();
    try {
      const state = await this.request(`/api/projects/${encodeURIComponent(this.projectId)}/worktree/application?${new URLSearchParams({ directory })}`,
        { signal: AbortSignal.any([abort.signal, AbortSignal.timeout(45000)]) });
      if (!current()) return;
      const next = validateSummaryState(state, directory);
      if (this.verification && JSON.stringify(this.state?.services.find(service => service.name === this.verification.name)) !==
          JSON.stringify(next.services.find(service => service.name === this.verification.name))) this.verification = null;
      this.state = next; this.readError = '';
      if (this.controlsOpen) void this.recovery.load();
      if (state.independentComponents) { void this.componentCommands.reconcile(); void this.actionCommands.reconcile(); }
    } catch (error) {
      if (current()) this.readError = error.name === 'TimeoutError' ? 'Не удалось проверить доступные действия за 45 секунд. Повторите проверку.' : error.message;
    } finally { if (current()) this.reading = false; }
  }
  async command(service, kind) {
    if (this.actionBlocked(service) || !this.componentCommands.can(service, kind)) return;
    await this.componentCommands.send(service.name, kind);
  }
  actionBlocked(service) {
    return (service.actions ?? []).some(action => this.actionCommands.busy.has(actionKey(service.name, action.id)) ||
      this.actionCommands.pending(service.name, action.id) || ['Reserved', 'Running', 'Cancelling', 'Unknown', 'Waiting'].includes(action.operation?.state));
  }
  retryReads() {
    if (this.reading || this.observations.discovering || this.observations.values.some(source => source.reading)) return;
    void this.load(true);
    void this.observations.retry();
  }
  async checkState(name) {
    if (this.checking || this.reading || this.observations.discovering || this.observations.values.some(source => source.reading)) return;
    const address = this.address, intent = this.intent;
    this.checking = name; this.verification = null;
    // Two existing read paths only. Neither sends a command or retires an intent.
    await Promise.allSettled([this.load(true), this.observations.retry()]);
    if (!this.current(address)) return;
    this.checking = '';
    if (this.intent !== intent) return;
    if (this.readError) return; // The existing read-error alert owns failure/retry.
    const service = this.state?.services.find(service => service.name === name);
    const uncertain = service?.state === 'Unknown' || this.componentCommands.pending(name) ||
      service?.actions?.some(action => this.actionCommands.pending(name, action.id) || ['Unknown', 'Waiting'].includes(action.operation?.state));
    const reason = [...new Set([service?.error, service?.startDisabledReason, this.componentCommands.errors.get(name),
      ...(service?.actions ?? []).map(action => this.actionCommands.errors.get(actionKey(name, action.id)) || action.operation?.error)].filter(Boolean))].join(' ');
    this.verification = { name, message: uncertain
      ? `${name}: состояние по-прежнему не подтверждено. Повтор команды заблокирован.${reason ? ' ' + reason : ''}`
      : reason ? `${name}: ${reason}` : `Состояние ${name} обновлено.` };
  }
  openControls(event) {
    const popover = this.renderRoot.querySelector('.launch-popover');
    if (popover.matches(':popover-open')) { this.closeControls(true); return; }
    this.popoverAnchor = event.currentTarget;
    this.abort?.abort(); this.sequence++; this.reading = false; this.state = null; this.readError = '';
    void this.load(true);
    popover.showPopover();
    popover.querySelector('button')?.focus();
  }
  closeControls(restoreFocus = false) {
    this.popoverCycle++; this.popoverCleanup?.(); this.popoverCleanup = null;
    const popover = this.renderRoot?.querySelector('.launch-popover');
    if (popover?.matches(':popover-open')) popover.hidePopover();
    this.controlsOpen = false;
    if (restoreFocus && this.popoverAnchor?.isConnected) this.popoverAnchor.focus();
  }
  controlsToggle(event) {
    this.popoverCycle++; this.popoverCleanup?.(); this.popoverCleanup = null;
    this.controlsOpen = event.newState === 'open';
    if (this.controlsOpen) void this.recovery.load(true);
    if (!this.controlsOpen) return;
    const cycle = this.popoverCycle, popover = event.currentTarget, anchor = this.popoverAnchor;
    this.popoverCleanup = autoUpdate(anchor, popover, () => {
      void computePosition(anchor, popover, { strategy: 'fixed', placement: 'bottom-start', middleware: [offset(6), flip({ padding: 8 }), shift({ padding: 8, crossAxis: true })] })
        .then(({ x, y }) => {
          if (this.isConnected && cycle === this.popoverCycle && popover.matches(':popover-open'))
            Object.assign(popover.style, { left: `${x}px`, top: `${y}px` });
        }).catch(() => { if (cycle === this.popoverCycle) this.closeControls(true); });
    });
  }
  render() { return renderIndicatorSummary(this); }
}
customElements.define('tg-application-launch-summary', ApplicationLaunchSummary);
