import { PluginWidget, html, nothing, icon } from 'todograph:ui/sdk.mjs';
import { css, unsafeCSS } from 'lit';
import styles from './styles.scss';
import { compositionError, sameSelection, scopeKey, statusLabel } from './state.mjs';
import { renderComponents, renderServices } from './view.mjs';
import { servicePresentation } from './progress.mjs';
import { ComponentCommands } from './component-commands.mjs';
import { ActionCommands } from './action-commands.mjs';
import { LaunchIntentSync } from './intent-sync.mjs';
import { LaunchObservations } from './observations.mjs';
import { observationNames } from './observation-state.mjs';
import { renderObserved, renderObservationSources } from './observation-view.mjs';
import './summary.mjs';

class ApplicationLaunch extends PluginWidget {
  static properties = { ...PluginWidget.properties, state: { state: true }, reading: { state: true }, readError: { state: true }, commandError: { state: true }, selected: { state: true }, starting: { state: true }, stopping: { state: true }, lastRead: { state: true }, output: { state: true } };
  static styles = [PluginWidget.styles, css`${unsafeCSS(styles)}`];
  constructor() {
    super(); this.pluginId = 'application-launch'; this.state = null; this.reading = false; this.readError = ''; this.commandError = ''; this.selected = []; this.starting = false; this.stopping = false; this.lastRead = null;
    this.address = ''; this.sequence = 0; this.output = new Set();
    this.componentCommands = new ComponentCommands(this);
    this.actionCommands = new ActionCommands(this);
    this.intent = {}; this.intentSync = new LaunchIntentSync(this);
    this.observations = new LaunchObservations(this);
  }
  get projectEndpoint() { return `/api/projects/${encodeURIComponent(this.projectId)}`; }
  get endpoint() { return this.projectEndpoint + '/worktree/application'; }
  get storageKey() { return `todograph:application-launch:v1:${this.address}`; }
  connectedCallback() {
    super.connectedCallback();
    this.intentSync.connect();
    this.observations.reset(); void this.observations.load();
    if (this.address) { this.intent = this.intentSync.restore(); this.intentChanged(); }
    if (this.address && this.projectId && this.directory) void this.load();
    this.timer = setInterval(() => {
      if (this.context.active === false || !this.projectId || !this.directory) return;
      if (!this.reading) void this.load();
      void this.observations.load();
    }, 3000);
    this.clockTimer = setInterval(() => {
      if (this.context.active !== false && this.state) this.requestUpdate();
    }, 1000);
  }
  disconnectedCallback() { this.observations.dispose(); this.intentSync.disconnect(); clearInterval(this.timer); clearInterval(this.clockTimer); this.sequence++; this.reading = false; super.disconnectedCallback(); }
  get timingNow() { return Date.parse(this.lastRead) + Math.max(0, performance.now() - (this.readTick ?? performance.now())); }
  updated(changed) {
    if (changed.has('context')) {
      if (this.observations.address !== this.observations.scope) { this.observations.reset(); void this.observations.load(); }
      const address = scopeKey(this.projectId, this.directory);
      if (address !== this.address) {
        this.sequence++; this.address = address; this.state = null; this.lastRead = null; this.selected = []; this.output = new Set(); this.readError = ''; this.commandError = ''; this.starting = false; this.stopping = false;
        this.intent = {}; this.componentCommands = new ComponentCommands(this);
        this.actionCommands = new ActionCommands(this);
        this.intent = this.intentSync.restore(); this.selected = this.intent.selected ?? [];
        if (this.projectId && this.directory) void this.load();
      }
    }
    const actions = this.state?.services.flatMap(service => service.actions ?? []) ?? [];
    const signature = JSON.stringify({ busy: this.starting || this.stopping || this.componentCommands.busy.size > 0 || this.actionCommands.busy.size > 0 || actions.some(action => ['Reserved', 'Running', 'Cancelling'].includes(action.operation?.state)) || this.state?.services.some(item => ['Starting', 'Stopping'].includes(item.state)), attention: !!(this.readError || this.commandError || this.state?.services.some(item => item.error || item.state === 'Unknown') || actions.some(action => ['Failed', 'Unknown', 'Waiting'].includes(action.operation?.state)) || this.intent?.pendingStart || this.intent?.pendingStop || Object.keys(this.intent?.componentCommands ?? {}).length || Object.keys(this.intent?.componentActions ?? {}).length || this.componentCommands.errors.size || this.actionCommands.errors.size), count: this.state?.services.filter(item => item.processIds.length).length ?? 0 });
    if (signature !== this.statusSignature) { this.statusSignature = signature; this.dispatchEvent(new CustomEvent('plugintabstatus', { detail: JSON.parse(signature), bubbles: true, composed: true })); }
  }
  save() {
    this.intent.selected = this.selected;
    return this.intentSync.save();
  }
  intentChanged() { this.selected = this.intent.selected ?? []; }
  current(address) { return address === this.address && this.isConnected; }
  startBlock(service) { return this.observations.blockStart(service.name); }
  get observedStartBlock() { return (this.selected.length ? this.selected : this.state?.services.map(service => service.name) ?? []).map(name => this.observations.blockStart(name)).find(Boolean) ?? ''; }
  async load() {
    if (!this.projectId || !this.directory) return false;
    const address = this.address, sequence = ++this.sequence, endpoint = this.endpoint, directory = this.directory;
    this.reading = true;
    try {
      const state = await this.request(endpoint + '?' + new URLSearchParams({ directory }));
      if (!this.current(address) || sequence !== this.sequence) return false;
      if (!Array.isArray(state.services) || typeof state.canStart !== 'boolean' || typeof state.directory !== 'string' || state.directory.replaceAll('\\', '/').toLowerCase() !== directory.replaceAll('\\', '/').toLowerCase()) throw new Error('Адрес состояния запуска не подтверждён.');
      this.state = state; this.lastRead = state.observedAt; this.readTick = performance.now(); this.readError = '';
      if (this.intent.pendingStart && state.instanceId && state.profileVersion === this.intent.pendingStart.expectedProfileVersion && state.bindingRevision === this.intent.pendingStart.expectedBindingRevision && sameSelection(state.selectedComponents, this.intent.pendingStart.components)) {
        delete this.intent.pendingStart; this.notice = 'Исходная попытка найдена по статусу. Повтор Start не выполнялся.'; this.save();
      }
      if (this.intent.pendingStop && (state.instanceId !== this.intent.pendingStop.expectedInstanceId || !state.canStop)) {
        delete this.intent.pendingStop; this.notice = state.services.some(service => service.state === 'Unknown' || service.error) ? 'Исход остановки не подтверждён. Проверьте состояние исходного экземпляра.' : 'Остановка исходного экземпляра подтверждена чтением.'; this.save();
      }
      if (state.independentComponents) {
        void this.componentCommands.reconcile();
        void this.actionCommands.reconcile();
      }
      return true;
    } catch (error) { if (this.current(address) && sequence === this.sequence) this.readError = error.message; return false; }
    finally { if (this.current(address) && sequence === this.sequence) this.reading = false; }
  }
  toggle(name, checked) { this.selected = checked ? [...this.selected, name] : this.selected.filter(value => value !== name); this.notice = ''; this.save(); }
  get compositionError() { return compositionError(this.state?.components, this.selected); }
  get canStart() { return this.state?.canStart && !this.readError && !this.starting && !this.stopping && !this.intent?.invalid && !this.intent?.pendingStart && !this.intent?.pendingStop && !this.compositionError && !this.observedStartBlock; }
  get canStop() { return this.state?.canStop && this.state.instanceId && !this.readError && !this.stopping && !this.intent?.invalid && !this.intent?.pendingStop && !this.componentCommands.busy.size && !Object.keys(this.intent?.componentCommands ?? {}).length; }
  async start() {
    if (!this.canStart) return;
    const address = this.address, expectedProfile = this.state.profileVersion;
    this.starting = true; this.commandError = ''; this.notice = '';
    try {
      if (!await this.load() || !this.current(address)) return;
      if (!this.state.canStart || this.state.profileVersion !== expectedProfile || this.compositionError) { this.commandError = 'Предусловия запуска изменились. Проверьте свежий статус и состав; команда не отправлена.'; return; }
      if (this.observedStartBlock) { this.commandError = this.observedStartBlock; return; }
      const components = this.state.components?.length ? this.state.components.filter(item => this.selected.includes(item.name)).map(item => item.name) : null;
      const body = { directory: this.directory, expectedProfileVersion: this.state.profileVersion, expectedBindingRevision: this.state.bindingRevision, components };
      this.intent.pendingStart = body; if (!this.save()) return;
      await this.request(this.endpoint + '/start', { method: 'POST', body: JSON.stringify(body) });
      if (!this.current(address)) return;
      delete this.intent.pendingStart; this.save(); this.notice = 'Ответ Start получен. Процессы и порты не доказывают HTTP/E2E-готовность.';
    } catch (error) {
      if (this.current(address)) {
        if ([400, 403, 404, 409].includes(error.status)) { delete this.intent.pendingStart; this.save(); }
        this.commandError = error.message + (this.intent.pendingStart ? ' Исход не подтверждён; перечитайте статус. Автоматического повтора нет.' : ' Новый запуск автоматически не выполняется.');
      }
    } finally { if (this.current(address)) { this.starting = false; void this.load(); } }
  }
  async stop() {
    if (!this.canStop) return;
    const address = this.address, body = { directory: this.directory, expectedInstanceId: this.state.instanceId };
    this.intent.pendingStop = body; if (!this.save()) return;
    this.stopping = true; this.commandError = ''; this.notice = '';
    try {
      await this.request(this.endpoint + '/stop', { method: 'POST', body: JSON.stringify(body) });
      if (!this.current(address)) return;
      delete this.intent.pendingStop; this.save(); this.notice = 'Stop обработан для исходного экземпляра. Неизвестные внешние эффекты этим не подтверждаются.';
    } catch (error) { if (this.current(address)) { if ([400, 403, 404, 409].includes(error.status)) { delete this.intent.pendingStop; this.save(); } this.commandError = error.message + ' Перечитайте точный экземпляр перед следующей командой.'; } }
    finally { if (this.current(address)) { this.stopping = false; void this.load(); } }
  }
  render() {
    const initial = !this.state && this.reading;
    const failed = this.state?.services.some(service => servicePresentation(service).tone === 'error');
    return html`<section class="launch-root"><header class="launch-header">${!this.context.launchDetails ? html`<div><span class="eyebrow">ПРИЛОЖЕНИЕ В ЭТОМ WORKTREE</span><h2>Запуск приложения</h2><p class="hint">Провайдер общий для проекта. Задача TodoGraph и процесс разработки не требуются.</p></div>` : nothing}<button @click=${this.load} ?disabled=${this.reading}>${icon('refresh')}Перечитать</button></header>
      ${renderObservationSources(this)}
      <div class="component-grid observed-preview">${observationNames(this.observations.values).filter(name => !this.state?.services.some(service => service.name === name)).map(name => html`<article class="card"><h3>${name}</h3>${renderObserved(this, name)}<p class="hint">${this.reading ? 'Учёт управления ещё проверяется отдельно.' : 'Запуск обнаружен в отдельном реестре. Полномочия управления не получены.'}</p></article>`)}</div>
      ${initial ? html`<div class="preloader" role="status" aria-label="Чтение состояния приложения" aria-busy="true">Читаем состояние приложения</div>` : nothing}
      ${this.readError ? html`<p class="error" role="alert">${this.readError} Последние успешные данные сохранены; зависимые команды недоступны до успешного чтения.</p>` : nothing}
      ${this.commandError ? html`<p class="error" role="alert">${this.commandError}</p>` : nothing}
      ${this.notice ? html`<p class="notice" role="status">${this.notice}</p>` : nothing}
      ${this.state ? html`<div class=${`runtime-summary${failed ? ' runtime-error' : ''}`}><strong class=${failed ? 'state error' : 'state'}>${statusLabel(this.state)}</strong><span>Провайдер: <code>${this.state.providerId ?? 'не выбран'}</code></span><span class="hint">Прочитано: <time class="runtime-updated" datetime=${this.lastRead}>${new Date(this.lastRead).toLocaleTimeString()}</time></span></div>
        ${this.state.independentComponents ? renderComponents(this) : html`<div class="launch-layout"><section class="card composition"><h3>Что запустить</h3><p class="path">${this.state.branch ?? 'Ветка не определена'}<br><code>${this.directory}</code></p>
          ${this.state.components?.length ? html`<fieldset ?disabled=${this.starting || this.stopping || !!this.intent.pendingStart || !!this.state.instanceId}><legend>Компоненты</legend>${this.state.components.map(item => html`<label class="component"><input type="checkbox" .checked=${(this.state.instanceId ? this.state.selectedComponents ?? [] : this.selected).includes(item.name)} @change=${event => this.toggle(item.name, event.target.checked)}><span>${item.name}${item.requires.length ? html`<small>Требует: ${item.requires.join(', ')}</small>` : nothing}</span></label>`)}</fieldset>` : html`<p>Запуск всего сохранённого профиля без ручного состава.</p>`}
           ${this.compositionError ? html`<p class="hint composition-error">${this.compositionError}</p>` : nothing}
           ${this.observedStartBlock ? html`<p class="attention">${this.observedStartBlock}</p>` : nothing}
          ${this.state.selectedComponents ? html`<p class="hint">Состав наблюдаемой попытки: ${this.state.selectedComponents.join(', ')}</p>` : nothing}
          <p class="hint">Запуск исполняет доверенные скрипты с правами приложения и может обращаться к внешним ресурсам согласно конфигурации проекта.</p>
          <div class="actions"><button class="primary" @click=${this.start} ?disabled=${!this.canStart}>${icon('play_arrow')}${this.starting ? 'Запускаем…' : 'Запустить выбранное'}</button><button class="danger" @click=${this.stop} ?disabled=${!this.canStop}>${icon('stop')}${this.stopping ? 'Останавливаем…' : 'Остановить экземпляр'}</button></div>
          ${this.starting || this.stopping ? html`<span class="preloader" role="status" aria-label="Выполняется команда приложения">Команда выполняется; навигация и статус доступны</span>` : nothing}
          ${this.intent.pendingStart || this.intent.pendingStop ? html`<p class="attention preserve">Сохранена команда с неподтверждённым исходом. Перечитайте этот worktree; повтор автоматически не отправляется. Если экземпляр не обнаружен, требуется отдельная проверка исходного действия, а не новый Start.</p>` : nothing}
          ${this.state.startDisabledReason ? html`<p class="attention preserve">${this.state.startDisabledReason}</p>` : nothing}
          <a class="settings-link" href=${`/projects/${encodeURIComponent(this.projectId)}/settings#launch-provider`}>Настроить провайдер проекта</a>
        </section><section class="card services"><h3>Состояние сервисов</h3><p class="hint">Процессы и владение портами — не проверка готовности приложения. HTTP/E2E проверяются отдельно.</p>${renderServices(this)}</section></div>`}
      ` : !initial && !this.readError ? html`<p>Откройте зарегистрированный worktree проекта.</p>` : nothing}
    </section>`;
  }
}
customElements.define('tg-application-launch', ApplicationLaunch);
