import { LitElement, html, css, unsafeCSS, nothing } from 'lit';
import { repeat } from 'lit/directives/repeat.js';
import { icon } from 'todograph:ui/sdk.mjs';
import { ContributionSlotController } from 'todograph:ui/contributions.mjs';
import baseStyles from 'todograph:ui/styles.scss';
import styles from './main.scss';
import { ProjectScreenController } from './controller.mjs';
import { visiblePlugins, pluginCounts, statusLabel } from './model.mjs';

class ProjectScreen extends LitElement {
  static properties = { context: { attribute: false }, records: { state: true }, discovery: { state: true }, copyNotice: { state: true } };
  static styles = [css`${unsafeCSS(baseStyles)}`, css`${unsafeCSS(styles)}`];
  constructor() {
    super(); this.context = {}; this.records = []; this.discovery = {}; this.mounts = new Map(); this.copyNotice = '';
    this.repository = document.createElement('div'); this.repository.className = 'repository';
  }
  connectedCallback() {
    super.connectedCallback();
    this.vm ??= new ProjectScreenController(() => this.requestUpdate(), { broadcast: projectId => {
      this.channel?.postMessage(projectId); void this.repositoryController?.refresh();
    } });
    if (!this.channel && typeof BroadcastChannel !== 'undefined') {
      this.channel = new BroadcastChannel('todograph-project-plugins');
      this.channel.onmessage = event => {
        if (event.data === this.context.projectId) { void this.vm?.readPlugins(); void this.repositoryController?.refresh(); }
      };
    }
    this.timer ??= setInterval(() => {
      if (this.context.active === false) return;
      void this.vm?.readPlugins(); void this.vm?.readNavigation(); void this.repositoryController?.refresh();
    }, 15000);
    this.requestUpdate('context');
  }
  disconnectedCallback() {
    super.disconnectedCallback();
    // State-preserving moves may temporarily disconnect a custom element.
    queueMicrotask(() => {
      if (this.isConnected) return;
      clearInterval(this.timer); this.timer = null; this.channel?.close(); this.channel = null;
      this.vm?.dispose(); this.vm = null; this.repositoryController?.dispose(); this.repositoryController = null;
      this.repository.replaceChildren(); this.mounts.clear(); this.records = []; this.discovery = {};
    });
  }
  updated(changed) {
    if (!this.vm) return;
    if (changed.has('context')) {
      if (changed.get('context')?.projectId !== this.context.projectId) this.copyNotice = '';
      this.vm.setContext(this.context);
      if (!this.repositoryController) this.repositoryController = new ContributionSlotController({ slot: 'repository.content',
        containerFor: record => {
          let container = this.mounts.get(record.id);
          if (!container) { container = document.createElement('div'); this.mounts.set(record.id, container); this.repository.append(container); }
          return container;
        }, onChange: (records, discovery) => {
          this.records = records; this.discovery = discovery;
          const desired = new Set(records.map(record => record.id));
          for (const [id, container] of this.mounts) if (!desired.has(id)) { container.remove(); this.mounts.delete(id); }
          records.forEach((record, index) => { const container = this.mounts.get(record.id); if (container) container.style.order = String(index); });
        } });
      this.repositoryController.setContext(this.context);
    }
  }
  select(section) { this.vm.section = section; this.requestUpdate(); }
  async copyPath() {
    const vm = this.vm, project = vm?.project.value;
    if (!project) return;
    try { await navigator.clipboard.writeText(project.fullPath); if (this.vm === vm && this.context.projectId === project.id) this.copyNotice = 'Путь к проекту скопирован.'; }
    catch { if (this.vm === vm && this.context.projectId === project.id) this.copyNotice = 'Не удалось записать в буфер обмена. Разрешите доступ или выделите путь и скопируйте его вручную.'; }
  }
  async toggle(plugin) {
    if (plugin.id === 'project-screen' && plugin.configuredEnabled && !confirm('Отключить представление «Проект» для этого проекта? Этот экран закроется. Повторно включить его можно через настройки проекта или общий каталог. Данные и остальные проекты сохранятся.')) return;
    await this.vm.toggle(plugin.id);
  }
  problem(state, label, retry) {
    return state.error ? html`<div class="problem" role="alert">${icon('error_outline')}<div><strong>${label}</strong><p>${state.error}</p>${state.value !== null ? html`<p class="hint">Показаны последние подтверждённые данные.</p>` : nothing}</div><button @click=${retry} ?disabled=${state.reading}>${icon('refresh')}Повторить чтение</button></div>` : nothing;
  }
  time(state, label) { return state.updatedAt ? html`<p class="hint freshness">${icon('schedule')}${label}: <time datetime=${state.updatedAt}>${new Date(state.updatedAt).toLocaleString('ru-RU')}</time></p>` : nothing; }
  renderPlugins() {
    const vm = this.vm, state = vm.plugins, counts = pluginCounts(state.value), plugins = visiblePlugins(state.value, vm.query, vm.filter);
    return html`<section class="plugins card" aria-labelledby="plugins-heading" aria-busy=${state.value === null && state.reading}>
      <header class="toolbar"><div><h2 id="plugins-heading">${icon('extension')}Плагины проекта</h2><p>Настройка действует для всего проекта и всех его worktree. Данные не удаляются.</p></div><div class="actions"><button @click=${() => vm.readPlugins()} ?disabled=${state.reading || !!vm.busy}>${icon('refresh')}Перечитать плагины</button><a class="button" href="/plugins">${icon('folder_open')}Общий каталог</a></div></header>
      ${state.value === null && state.reading ? html`<span class="preloader" role="status" aria-label="Загрузка списка плагинов">Загружаем плагины проекта</span>` : nothing}
      ${this.problem(state, 'Не удалось подтвердить плагины', () => vm.readPlugins())}
      ${vm.notice ? html`<p class="notice" role="status">${icon('check_circle')}${vm.notice}</p>` : nothing}
      <div class="plugin-tools"><label class="search">${icon('search')}<input type="search" aria-label="Поиск плагинов по названию, ID или версии" placeholder="Поиск плагинов…" .value=${vm.query} @input=${event => { vm.query = event.target.value; this.requestUpdate(); }}></label>
      <div class="filters" role="group" aria-label="Состояние плагинов">${[['all','Все'],['enabled','Включённые'],['inactive','Неактивные']].map(([key,label]) => html`<button aria-pressed=${vm.filter === key} @click=${() => { vm.filter = key; this.requestUpdate(); }}>${label}${counts ? ` (${counts[key]})` : ''}</button>`)}</div></div>
      ${state.value !== null ? html`<p class="hint results" role="status">Показано ${plugins.length} из ${state.value.length}</p><div class="plugin-list">${repeat(plugins, plugin => plugin.id, plugin => html`<article class="plugin-row" data-plugin=${plugin.id}>
        <div class="identity"><span class="package-icon">${icon('extension')}</span><div><h3>${plugin.name}</h3><p class="hint"><code>${plugin.id}</code> · ${plugin.version}</p></div></div>
        <div class="availability" id=${`state-${plugin.id}`}><p class=${`status-badge ${plugin.enabled ? 'enabled' : 'inactive'}`}>${icon(plugin.enabled ? 'check_circle' : 'info')}${statusLabel(plugin)}</p>${!plugin.enabled && plugin.reason ? html`<p class="hint">${plugin.reason}</p>` : nothing}</div>
        <div class="plugin-setting"><button class="switch" role="switch" aria-label=${`Плагин проекта: ${plugin.name}`} aria-checked=${plugin.configuredEnabled} aria-describedby=${`state-${plugin.id}`} ?disabled=${!!vm.busy || state.reading || !!state.error || vm.uncertain || !plugin.available} @click=${() => this.toggle(plugin)}><span class="switch-track"><span></span></span>${vm.busy === plugin.id ? html`<span role="status">Сохраняем…</span>` : plugin.configuredEnabled ? 'Включён' : 'Выключен'}</button></div>
      </article>`)}</div>${!plugins.length ? html`<div class="empty">${icon(state.value.length ? 'search_off' : 'extension')}<p>${state.value.length ? 'Плагины по этому запросу не найдены.' : 'Установленных плагинов пока нет.'}</p>${state.value.length ? html`<button @click=${() => { vm.query = ''; vm.filter = 'all'; this.requestUpdate(); }}>Сбросить поиск и фильтр</button>` : html`<a href="/plugins">Открыть общий каталог</a>`}</div>` : nothing}` : nothing}
      ${this.time(state, 'Последнее успешное чтение плагинов')}
      <p class="hint">Незагруженные пакеты подключаются в общем каталоге. Проектная настройка не устанавливает код и не прерывает начатые операции. <a href=${`/projects/${encodeURIComponent(this.context.projectId)}/settings#plugins`}>Восстановление через настройки проекта</a></p>
    </section>`;
  }
  render() {
    const vm = this.vm; if (!vm) return nothing;
    const base = `/projects/${encodeURIComponent(this.context.projectId ?? '')}`, project = vm.project.value;
    return html`<div class="project-screen">
      <header class="project-heading" aria-busy=${project === null && vm.project.reading}><div><p class="eyebrow">ПРОЕКТ</p><h1>${project?.name ?? 'Проект'}</h1>${project ? html`<div class="project-path">${icon('folder_open')}<code>${project.fullPath}</code><button aria-label="Скопировать путь к репозиторию" @click=${this.copyPath}>${icon('content_copy')}</button></div>` : vm.project.reading ? html`<span class="preloader" role="status" aria-label="Загрузка сведений о проекте">Читаем название и путь</span>` : nothing}${this.copyNotice ? html`<p class="hint" role="status">${this.copyNotice}</p>` : nothing}</div><a class="button" href="/">${icon('grid_view')}Все проекты</a></header>
      ${this.problem(vm.project, 'Сведения о проекте недоступны', () => vm.readProject())}
      <nav class="project-nav" aria-label="Разделы проекта" aria-busy=${vm.navigation.value === null && vm.navigation.reading}><button aria-pressed=${vm.section === 'worktrees'} @click=${() => this.select('worktrees')}>${icon('account_tree')}Worktree</button><button aria-pressed=${vm.section === 'plugins'} @click=${() => this.select('plugins')}>${icon('extension')}Плагины</button><a class="button" href=${base + '/settings'}>${icon('settings')}Настройки проекта</a><a class="button" href=${base + '/rules'}>${icon('rule')}Правила ревью</a>
      ${vm.navigation.value === null && vm.navigation.reading ? html`<span class="preloader" role="status" aria-label="Загрузка дополнительных разделов">Дополнительные разделы</span>` : nothing}
      ${(vm.navigation.value ?? []).map(link => {
        const plugin = vm.plugins.value?.find(plugin => plugin.id === link.pluginId);
        return plugin?.enabled ? html`<a class="button" title=${link.pluginName} href=${`${base}/extensions/${encodeURIComponent(link.pluginId)}/${encodeURIComponent(link.element)}`}>${link.title}</a>` : html`<span class="unavailable-tab" title=${plugin?.reason ?? 'Перечитайте состояние плагинов'}>${link.title} · недоступно</span>`;
      })}</nav>
      ${this.problem(vm.navigation, 'Дополнительные разделы недоступны', () => vm.readNavigation())}
      ${this.time(vm.navigation, 'Последнее успешное чтение разделов')}
      <div ?hidden=${vm.section !== 'worktrees'} class="worktrees" aria-busy=${!this.discovery.loaded && !this.discovery.error}>
        ${!this.discovery.loaded && !this.discovery.error ? html`<span class="preloader" role="status" aria-label="Загрузка представления worktree">Подключаем представление worktree</span>` : nothing}
        ${this.discovery.error ? html`<div class="problem" role="alert"><p>${this.discovery.error}</p><button @click=${() => this.repositoryController?.refresh()}>Повторить подключение worktree</button></div>` : nothing}
        ${this.repository}
        ${this.records.filter(record => record.state === 'loading').map(record => html`<span class="preloader" role="status" aria-label=${`Загрузка: ${record.title}`}>${record.title}</span>`)}
        ${this.records.filter(record => record.error).map(record => html`<div class="problem" role="alert"><div><strong>${record.title}</strong><p>${record.error}</p><p>Плагины и остальные разделы проекта доступны независимо.</p></div><button @click=${() => this.repositoryController?.retry(record.pluginId)}>Повторить подключение</button><button @click=${() => this.select('plugins')}>Плагины проекта</button></div>`)}
        ${this.discovery.loaded && !this.records.length ? html`<section class="card empty" role="status">${icon('extension')}<h2>Представление worktree не подключено</h2><p>Включите установленный плагин в разделе «Плагины». Если подходящего пакета нет, потребуется его явное подключение. Открытие проекта код не устанавливает; данные не удалены.</p><button @click=${() => this.select('plugins')}>Плагины проекта</button><a href="/plugins">Общий каталог плагинов</a></section>` : nothing}
      </div>
      <div ?hidden=${vm.section !== 'plugins'}>${this.renderPlugins()}</div>
    </div>`;
  }
}
customElements.define('tg-project-screen', ProjectScreen);
