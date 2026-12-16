import { PluginWidget, html, nothing, icon, uiButton } from 'todograph:ui/sdk.mjs';
import { css, unsafeCSS } from 'lit';
import { repeat } from 'lit/directives/repeat.js';
import { styleMap } from 'lit/directives/style-map.js';
import { statusBadge } from './statuses.mjs';
import { sprintRows } from './sprints.mjs';
import './jira-worktree.mjs';
import { importBoardIntent } from './board-intents.mjs';
import { invalidateJiraTags } from './jira-tag-invalidation.mjs';
import styles from './styles.scss';

const date = value => value ? new Date(value).toLocaleString('ru-RU') : 'Ещё не подтверждено';
function observedTagChange(previous, next) {
  if (!previous) return false;
  const before = previous.monitor?.account, after = next.monitor?.account;
  if (before?.key !== after?.key || before?.baseUrl !== after?.baseUrl) return true;
  // Compare only issues present in both bounded pages. The persisted revision also
  // advances on a successful auto-link, not just on a manual link/unlink receipt.
  const revisions = new Map((previous.monitor?.items ?? []).map(row => [row.issue.id, row.worktreeRevision]));
  return (next.monitor?.items ?? []).some(row => {
    const before = revisions.get(row.issue.id);
    return Number.isInteger(before) && Number.isInteger(row.worktreeRevision) && before !== row.worktreeRevision;
  });
}
class JiraMonitor extends PluginWidget {
  static styles = [PluginWidget.styles, css`${unsafeCSS(styles)}`];
  static properties = { ...PluginWidget.properties, project: { attribute: false }, global: { type: Boolean }, legacyProject: { attribute: false }, snapshot: { state: true }, reading: { state: true }, readError: { state: true },
    group: { state: true }, query: { state: true }, selectedStatuses: { state: true }, preferenceError: { state: true }, page: { state: true }, snapshotKey: { state: true }, countsKey: { state: true } };
  constructor() {
    super(); this.pluginId = 'tasks'; this.project = ''; this.snapshot = null; this.reading = false; this.readError = '';
    this.group = 'mine'; this.query = ''; this.selectedStatuses = null; this.preferenceError = ''; this.page = 0; this.snapshotKey = ''; this.countsKey = ''; this.epoch = 0; this.scope = ''; this.timer = null; this.controller = null;
  }
  get projectId() { return this.project; }
  get key() { return super.key + (this.global ? ':board' : ''); }
  get statusPreferenceKey() { return `todograph:tasks:status-filter:v1:${this.global ? 'board' : this.project}`; }
  url(path) { return this.global ? `/api/plugins/tasks/board/${path}` : super.url(path); }
  updated() {
    const scope = this.global ? 'board' : this.project;
    if (this.scope === scope) return;
    this.cancel(); this.scope = scope; this.snapshot = null; this.readError = ''; this.error = ''; this.notice = ''; this.reading = false;
    this.group = 'mine'; this.query = ''; this.selectedStatuses = null; this.page = 0; this.snapshotKey = ''; this.countsKey = ''; this.preferenceError = '';
    try {
      const saved = JSON.parse(localStorage.getItem(this.statusPreferenceKey) ?? 'null');
      if (saved !== null && (!Array.isArray(saved) || saved.length > 128 || saved.some(id => typeof id !== 'string' || !id.trim() || id.length > 128 || /\p{Cc}/u.test(id)))) throw new Error('Invalid selection');
      this.selectedStatuses = saved === null ? null : [...new Set(saved)].sort();
    } catch { this.selectedStatuses = []; this.preferenceError = 'Не удалось восстановить выбор статусов в этом браузере. Отметьте нужные статусы заново или нажмите «Все статусы». Если выбор не сохраняется, проверьте доступ браузера к локальному хранилищу.'; }
    try {
      const legacyPrefix = this.global && this.legacyProject ? `/api/plugins/tasks/projects/${this.legacyProject}/` : null;
      if (legacyPrefix) importBoardIntent(this.key, `todograph:plugin-intent:v1:tasks:tg-jira-monitor:${this.legacyProject}:`, new Map(['jira/monitor', 'jira/monitor/reply'].map(path => [legacyPrefix + path, this.url(path)])));
      this.pending = JSON.parse(sessionStorage.getItem(this.key) ?? 'null');
      const allowed = [this.url('jira/monitor'), this.url('jira/monitor/reply')];
      if (this.pending && (!allowed.includes(this.pending.path) || !/^[0-9a-f-]{36}$/i.test(this.pending.body?.requestId ?? ''))) throw new Error('Invalid intent');
    } catch { this.pending = { invalid: true }; this.error = 'Не удалось прочитать исходный запрос наблюдения. Восстановите хранилище этой вкладки; новый запрос не отправлен.'; }
    if (this.project || this.global) { void this.load(); if (this.pending && !this.pending.invalid) void this.reconcile(); }
  }
  cancel() { this.epoch++; clearTimeout(this.timer); this.controller?.abort(); }
  disconnectedCallback() { this.cancel(); super.disconnectedCallback(); }
  get filterKey() { return JSON.stringify([this.group, this.query, this.selectedStatuses, this.page]); }
  selectStatuses(ids) {
    const selected = ids === null ? null : [...new Set(ids)].sort();
    if (selected?.length > 128) { this.preferenceError = 'Можно выбрать до 128 отдельных статусов. Нажмите «Снять всё» и отметьте нужные либо оставьте «Все статусы». Новый выбор не применён.'; return; }
    this.filter('selectedStatuses', selected);
    try { localStorage.setItem(this.statusPreferenceKey, JSON.stringify(selected)); this.preferenceError = ''; }
    catch { this.preferenceError = 'Фильтр применён, но выбор не сохранился в этом браузере. Проверьте доступ к локальному хранилищу; после закрытия страницы его потребуется выбрать снова.'; }
  }
  toggleStatus(id, checked) {
    const selected = new Set(this.selectedStatuses ?? (this.snapshot?.page.statuses ?? []).map(row => row.id));
    if (checked) selected.add(id); else selected.delete(id);
    this.selectStatuses([...selected]);
  }
  filter(field, value, delay = 0) {
    this.cancel(); this.reading = false; this.readError = ''; this[field] = value;
    if (field !== 'page') this.page = 0;
    this.timer = setTimeout(() => void this.load(), delay);
  }
  async load() {
    if ((!this.project && !this.global) || !this.isConnected || this.reading) return;
    clearTimeout(this.timer);
    const epoch = this.epoch, project = this.project, key = this.filterKey;
    const current = () => this.isConnected && this.project === project && this.epoch === epoch && this.filterKey === key;
    const controller = new AbortController(); this.controller = controller; this.reading = true;
    try {
      const params = new URLSearchParams({ assignment: this.group, query: this.query, page: String(this.page), size: '25' });
      if (this.selectedStatuses !== null) for (const id of this.selectedStatuses.length ? this.selectedStatuses : ['']) params.append('statusIds', id);
      const result = await this.request(this.url('jira/monitor/page') + '?' + params, { signal: controller.signal });
      if (!current()) return;
      if (!this.global && result.projectId !== project || !('monitor' in result)) throw new Error('Состояние наблюдения не подтверждено.');
      if (!result.page || result.monitor?.items?.length > 25) throw new Error('Страница задач не подтверждена.');
      const tagsChanged = observedTagChange(this.snapshot, result);
      this.snapshot = result; this.readError = ''; this.countsKey = JSON.stringify([this.group, this.query]);
      if (tagsChanged) invalidateJiraTags();
      // Clamp after a server-side snapshot/filter change; do not loop on a stale offset.
      this.page = result.page.index; this.snapshotKey = this.filterKey;
      if (this.pending && !this.pending.invalid) void this.reconcile();
    } catch (error) { if (current() && error.name !== 'AbortError') this.readError = error.message; }
    finally {
      if (this.isConnected && this.project === project && this.epoch === epoch) { this.reading = false; this.controller = null; this.timer = setTimeout(() => void this.load(), 3000); }
    }
  }
  async act(action) {
    if (this.busy || this.pending || !this.snapshot) return;
    // Drop a late GET that predates the accepted command; the POST itself is never
    // aborted by navigation and is reconciled by its original durable RequestId.
    this.cancel(); this.reading = false;
    await this.mutate('jira/monitor', { expectedRevision: this.snapshot.monitor?.revision ?? 0, action });
    if (this.isConnected) await this.load();
  }
  async reply(optionId) {
    const monitor = this.snapshot?.monitor;
    if (this.busy || this.pending || !monitor?.problem?.decisionId) return;
    this.cancel(); this.reading = false;
    await this.mutate('jira/monitor/reply', { expectedRevision: monitor.revision, decisionId: monitor.problem.decisionId, optionId });
    if (this.isConnected) await this.load();
  }
  async reconcile() {
    const pending = this.pending; if (!pending || pending.invalid || this.busy || this.reconciling) return;
    const key = this.key, project = this.project, epoch = this.epoch;
    const current = () => this.key === key && this.project === project && this.epoch === epoch && this.isConnected && this.pending === pending;
    this.reconciling = true;
    try {
      const receipt = await this.request(this.url(`receipts/${pending.body.requestId}`));
      if (receipt.requestId !== pending.body.requestId || receipt.state !== 'Completed') throw new Error('Квитанция не подтверждена.');
      if (!current()) return;
      this.retirePending(pending, 'confirmed');
    } catch (error) {
      if (!current()) return;
      // Missing receipt alone never authorizes replay or clearing an unknown command.
      // A newer server revision makes the old CAS-bound command obsolete, not successful.
      if (error.status === 404 && (this.snapshot?.monitor?.revision ?? 0) > pending.body.expectedRevision)
        this.retirePending(pending, 'superseded');
    } finally { this.reconciling = false; }
  }
  retirePending(pending, outcome) {
    const historyKey = this.key + ':history';
    try {
      const history = JSON.parse(sessionStorage.getItem(historyKey) ?? '[]');
      if (!Array.isArray(history) || history.length >= 32) return;
      sessionStorage.setItem(historyKey, JSON.stringify([...history, { ...pending, outcome }]));
      sessionStorage.removeItem(this.key); this.pending = null; this.error = '';
    } catch { /* Preserve original pending if its history cannot be saved. */ }
  }
  async repeatPending() { if (this.pending && !this.pending.invalid && !this.busy) { await this.mutate('', {}, true); await this.load(); } }
  pendingAction() {
    const body = this.pending?.body;
    if (this.pending?.path?.endsWith('/reply')) return ({ retry: 'продолжение обновления', defer: 'приостановку обновления', cancel: 'остановку обновления' })[body?.optionId] ?? 'действие';
    return ({ start: 'запуск обновления', resume: 'продолжение обновления', refresh: 'обновление задач', discover: 'поиск новых задач', refreshKnown: 'обновление сохранённых задач', pause: 'приостановку обновления', publish: 'восстановление обновления' })[body?.action] ?? 'действие';
  }
  openSettings() { this.dispatchEvent(new CustomEvent('monitor-settings', { bubbles: true, composed: true })); }
  recoveryView() {
    const monitor = this.snapshot?.monitor, problem = monitor?.problem;
    if (problem) {
      const reason = ({ JiraAccountChanged: 'Подключён другой аккаунт Jira. Восстановите прежнее подключение.',
        JiraTokenUnavailable: 'Сохранённый токен Jira недоступен. Укажите его заново в настройках подключения.',
        JiraTasksCompatibility: 'Ответ Jira имеет неподдерживаемый формат. Нужна проверка совместимости чтения задач.',
        JiraTasksUnavailable: 'Jira недоступна по сети. Проверьте подключение и сертификат, затем повторите обновление.',
        JiraMonitorCapacity: 'Достигнут предел списка задач. Сохранённые задачи доступны; нужно увеличить поддерживаемый объём.',
        JiraMonitorStorage: 'Не удалось сохранить обновление. Проверьте доступ к хранилищу и свободное место.' })[problem.code]
        ?? 'Не удалось прочитать задачи Jira. Проверьте подключение и доступ.';
      return html`<section class="monitor-recovery" aria-label="Восстановление обновления Jira">
        <tg-alert tone="warning" heading="Задачи Jira не обновлены" .message=${reason} action-label="Настройки Jira" @alertaction=${this.openSettings}></tg-alert>
        ${this.pending ? html`<p class="hint">${this.pending.invalid ? 'Не удалось прочитать сохранённое действие. Данные задач доступны, но продолжение пока невозможно.' : `Не удалось подтвердить ${this.pendingAction()}. Можно повторить это действие.`}</p>
          ${!this.pending.invalid ? uiButton({ label: 'Повторить действие', icon: 'refresh', busy: this.busy, busyLabel: 'Отправляем…', onClick: () => this.repeatPending() }) : nothing}` : html`
          <div class="actions">${uiButton({ label: 'Повторить обновление', icon: 'refresh', busy: this.busy, busyLabel: 'Отправляем…', onClick: () => problem.decisionId ? this.reply('retry') : this.act('publish') })}
            ${problem.decisionId ? html`${uiButton({ label: 'Отложить', variant: 'outlined', color: 'gray', disabled: this.busy, onClick: () => this.reply('defer') })}${uiButton({ label: 'Остановить', variant: 'outlined', color: 'gray', disabled: this.busy, onClick: () => this.reply('cancel') })}` : nothing}</div>
          ${problem.deliveryError && !problem.decisionId ? html`<p class="hint">Сервис восстановления недоступен. Повторите позже; настройки и сохранённые задачи доступны.</p>` : nothing}`}
      </section>`;
    }
    if (this.pending) return html`<tg-alert tone="warning" heading="Действие ещё не подтверждено"
      .message=${this.pending.invalid ? 'Не удалось прочитать сохранённое действие. Список задач доступен; продолжение пока невозможно.' : `Не удалось подтвердить ${this.pendingAction()}. Показаны последние сохранённые задачи.`}
      action-label=${this.pending.invalid ? '' : 'Повторить действие'} .busy=${this.busy} busy-label="Отправляем…" @alertaction=${this.repeatPending}></tg-alert>`;
    if (this.readError) return html`<tg-alert tone="error" heading="Не удалось загрузить задачи" message="Ответ приложения не получен. Показаны последние сохранённые данные." action-label="Повторить" .busy=${this.reading} @alertaction=${this.load}></tg-alert>`;
    if (this.error) return html`<tg-alert tone="error" heading="Действие не выполнено" message="Не удалось изменить обновление задач. Текущее состояние показано ниже." action-label="Обновить состояние" @alertaction=${this.load}></tg-alert>`;
    return nothing;
  }
  sprintsView(issue) {
    const rows = sprintRows(issue.sprints);
    if (rows === null) return html`<p class="sprint-unknown hint">${icon('help')} ${issue.sprints?.error ? 'Спринт не подтверждён. ' + issue.sprints.error : 'Данных о спринте пока нет'}</p>`;
    if (!rows.length) return html`<p class="sprint-none hint">${icon('event_busy')}Без спринта</p>`;
    return html`<ul class="issue-sprints" aria-label="Спринты задачи">${repeat(rows, row => row.id, row => html`<li data-sprint-state=${row.state}><span class="sprint-name">${icon('event')}${row.name}</span><span class=${`sprint-state ${row.state}`}>${icon(row.icon)}${row.label}</span></li>`)}</ul>`;
  }
  statusFilterView(portion) {
    const known = portion?.statuses ?? [], knownIds = new Set(known.map(row => row.id));
    const missing = (this.selectedStatuses ?? []).filter(id => !knownIds.has(id)).map(id => ({ id, name: `Статус ${id} — нет в текущем списке` }));
    const countsReady = this.countsKey === JSON.stringify([this.group, this.query]);
    return html`<fieldset class="monitor-status-filter"><legend>Показывать статусы</legend>
      <div class="status-filter-heading"><p class="hint">Отметьте нужные. Выбор сохраняется в этом браузере.</p><div class="actions">${uiButton({ label: 'Все статусы', variant: 'outlined', color: 'gray', compact: true, onClick: () => this.selectStatuses(null) })}${uiButton({ label: 'Снять всё', variant: 'outlined', color: 'gray', compact: true, onClick: () => this.selectStatuses([]) })}</div></div>
      <div class="status-filter-options">${repeat([...known, ...missing], row => row.id, row => html`<label class="status-filter-choice"><input type="checkbox" value=${row.id} .checked=${this.selectedStatuses === null || this.selectedStatuses.includes(row.id)} @change=${event => this.toggleStatus(row.id, event.target.checked)} /><span class="badge" style=${styleMap(statusBadge(row.color))}>${row.name}</span>${countsReady && Number.isInteger(row.count) ? html`<span class="status-filter-count">${row.count}</span>` : nothing}</label>`)}</div>
      ${this.preferenceError ? html`<tg-alert tone="warning" heading="Выбор статусов не сохранён" .message=${this.preferenceError}></tg-alert>` : nothing}
    </fieldset>`;
  }
  issueView(row, monitor, colors, creations, searches) {
    return html`<article class="monitor-row" role="listitem" data-jira-id=${row.issue.id} aria-labelledby=${`jira-title-${row.issue.id}`}>
      <div class="monitor-row-header"><a target="_blank" rel="noopener noreferrer" href=${`${monitor.account.baseUrl}/browse/${encodeURIComponent(row.issue.key)}`}>${row.issue.key}${icon('open_in_new')}</a><h3 id=${`jira-title-${row.issue.id}`}>${row.issue.title}</h3><span class="badge" style=${styleMap(statusBadge(colors.get(row.issue.statusId)))}>${row.issue.status}</span></div>
      <div class="issue-meta">${this.sprintsView(row.issue)}<span>${icon('person')}${row.issue.assigneeDisplayName ?? 'Не назначена'}</span><span class="hint">В наблюдении с ${date(row.firstObservedAt)} · Прочитано ${date(row.readAt)}</span></div>
      <tg-jira-worktree .global=${!!this.global} .legacyProject=${this.legacyProject ?? ''} .project=${this.project} .row=${row} .terminal=${!!this.snapshot?.statuses?.find(status => status.id === row.issue.statusId)?.terminal} .creation=${creations.get(row.issue.id) ?? null} .search=${searches.get(row.issue.id) ?? null} @jira-worktree-changed=${this.load}></tg-jira-worktree>
      ${row.error ? html`<tg-alert tone="warning" heading="Свежие данные задачи недоступны" .message=${row.error}></tg-alert>` : nothing}
    </article>`;
  }
  render() {
    const monitor = this.snapshot?.monitor, problem = monitor?.problem;
    const loading = monitor?.loading;
    const laneState = state => ({ paused: 'приостановлено', running: 'выполняется', queued: 'в очереди', scheduled: 'раз в час' })[state] ?? 'состояние пока не подтверждено';
    const laneBusy = state => state === 'queued' || state === 'running';
    const blocked = this.busy || !!this.pending;
    const portion = this.snapshot?.page, ready = this.snapshotKey === this.filterKey;
    const rules = this.snapshot?.statuses ?? [], colors = new Map(rules.map(rule => [rule.id, rule.color]));
    const creations = new Map((this.snapshot?.creations ?? []).map(row => [row.issueId, row]));
    const searches = new Map((this.snapshot?.searches ?? []).map(row => [row.issueId, row]));
    const rows = ready ? monitor?.items ?? [] : [], page = portion?.index ?? 0;
    return html`<section class="monitor-panel" aria-label="Наблюдение Jira" aria-busy=${this.snapshot === null && this.reading ? 'true' : 'false'}>
      <div class="toolbar monitor-heading"><div class="monitor-title"><h2>${icon('view_kanban')}Задачи Jira</h2>
         ${monitor ? html`<p class="hint">${monitor.account?.displayName ?? 'Аккаунт пока не подтверждён'} · ${problem || !monitor.enabled ? 'Автообновление приостановлено' : 'Поиск новых и обновление сохранённых — раз в час'}</p>` : nothing}</div>
        <div class="actions">${this.snapshot ? !monitor ? uiButton({ label: 'Начать наблюдение', icon: 'play_arrow', disabled: blocked, compact: true, onClick: () => this.act('start') }) : html`
           ${!problem ? monitor.enabled ? html`${uiButton({ label: 'Найти новые задачи', icon: 'search', variant: 'outlined', color: 'gray', compact: true, disabled: blocked || laneBusy(loading?.discovery), onClick: () => this.act('discover') })}${uiButton({ label: 'Обновить сохранённые', icon: 'refresh', variant: 'outlined', color: 'gray', compact: true, disabled: blocked || laneBusy(loading?.refresh), onClick: () => this.act('refreshKnown') })}` : uiButton({ label: 'Продолжить наблюдение', icon: 'play_arrow', variant: 'outlined', color: 'gray', compact: true, disabled: blocked, onClick: () => this.act('resume') }) : nothing}
          ${monitor.enabled && !problem && !this.pending ? uiButton({ label: 'Пауза', icon: 'pause', variant: 'outlined', color: 'gray', compact: true, disabled: blocked, onClick: () => this.act('pause') }) : nothing}` : nothing}
        </div></div>
      ${this.snapshot === null && this.reading ? html`<span class="preloader" role="status" aria-label="Загрузка наблюдения">Загрузка наблюдения</span>` : nothing}
       ${this.recoveryView()}
       ${monitor && loading ? html`<div class="monitor-loading" aria-label="Загрузка задач Jira"><p class="hint"><strong>Поиск новых:</strong> ${laneState(loading.discovery)} · Последняя проверка: ${date(loading.lastDiscoveryAt)}${loading.pendingNew > 0 ? html` · Ожидают загрузки: ${loading.pendingNew}` : nothing}</p><p class="hint"><strong>Сохранённые:</strong> ${laneState(loading.refresh)}${laneBusy(loading.refresh) && loading.refreshTotal != null ? html` · Обработано ${loading.refreshDone} из ${loading.refreshTotal}` : nothing} · Последнее успешное чтение: ${date(loading.lastRefreshAt)}</p></div>` : nothing}
       ${this.snapshot && !monitor ? html`<p class="monitor-intro">Начните наблюдение один раз: плагин найдёт новые назначения, затем будет отдельно обновлять сохранённые задачи по одной. Каждый результат появляется сразу, даже при закрытой вкладке. Завершающие статусы исключаются по вашим настройкам. Jira не изменяется.</p>` : nothing}
      ${monitor ? html`<div class="monitor-filters">
        <nav class="view-nav" aria-label="Назначения Jira">${[['mine', 'На мне', 'person', portion?.mine], ['previous', 'Ранее на мне', 'history', portion?.previous]].map(([group, label, glyph, count]) => uiButton({ label: `${label} · ${count}`, icon: glyph, variant: this.group === group ? 'fill-outlined' : 'outlined', color: this.group === group ? 'green' : 'gray', compact: true, onClick: () => this.filter('group', group) }))}</nav>
        <label class="monitor-search">Поиск задач Jira<input type="search" maxlength="300" .value=${this.query} @input=${event => this.filter('query', event.target.value, 250)} placeholder="Ключ, название или исполнитель" /></label>
        ${uiButton({ label: 'Порядок и цвета статусов', icon: 'palette', variant: 'outlined', color: 'gray', compact: true, onClick: () => this.dispatchEvent(new CustomEvent('monitor-status-settings', { bubbles: true, composed: true })) })}
      </div>
      ${this.statusFilterView(portion)}
      <section class="monitor-page" aria-label="Страница задач Jira" aria-busy=${!ready && this.reading}>
        ${!ready ? this.readError ? nothing : html`<span class="preloader" role="status" aria-label="Загрузка страницы задач"></span>` : html`
          <nav class="monitor-pagination" aria-label="Страницы задач Jira"><span class="hint">${portion.total ? `${page * portion.size + 1}–${page * portion.size + rows.length} из ${portion.total}` : 'Задач: 0'} · По статусу</span><div class="actions">${uiButton({ label: 'Предыдущие', icon: 'chevron_left', variant: 'outlined', color: 'gray', compact: true, disabled: page === 0, onClick: () => this.filter('page', page - 1) })}<span class="hint">${page + 1} / ${Math.max(1, Math.ceil(portion.total / portion.size))}</span>${uiButton({ label: 'Следующие', icon: 'chevron_right', variant: 'outlined', color: 'gray', compact: true, disabled: (page + 1) * portion.size >= portion.total, onClick: () => this.filter('page', page + 1) })}</div></nav>
          ${rows.length ? html`<div class="monitor-rows" role="list" aria-label="Задачи Jira">${repeat(rows, row => row.issue.id, row => this.issueView(row, monitor, colors, creations, searches))}</div>` : html`<p class="monitor-intro">${this.selectedStatuses?.length === 0 ? 'Статусы не выбраны. Отметьте нужные статусы или нажмите «Все статусы».' : this.query || this.selectedStatuses !== null ? 'Нет совпадений. Измените поиск или выбранные статусы.' : !monitor.lastReadAt ? 'Первое чтение задач ещё не подтверждено. Наблюдение сохранено; результат появится здесь.' : this.group === 'mine' ? 'В сохранённых наблюдениях сейчас нет задач на вас.' : 'Переназначенных задач в наблюдении пока нет.'}</p>`}`}
      </section>
      ` : nothing}
    </section>`;
  }
}
customElements.define('tg-jira-monitor', JiraMonitor);
