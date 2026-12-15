import { LitElement, html, css, unsafeCSS, nothing, render } from 'lit';
import { repeat } from 'lit/directives/repeat.js';
import { ContributionSlotController } from 'todograph:ui/contributions.mjs';
import { RemarkSourceConnection, remarkSourceSlot } from 'todograph:ui/remark-source.mjs';
import { icon } from 'todograph:ui/sdk.mjs';
import baseStyles from 'todograph:ui/styles.scss';
import styles from './main.scss';
import { remarkRows, matchesRemark, remarkCounts, sourcePresentation } from './model.mjs';
import './card.mjs';

/** Independent UI-only consumer. Sources retain all writes, permissions and drafts. */
class Remarks extends LitElement {
  static properties = { context: { attribute: false }, filter: { state: true }, showLocal: { state: true }, records: { state: true }, discovery: { state: true }, revision: { state: true } };
  static styles = [css`${unsafeCSS(baseStyles)}`, css`${unsafeCSS(styles)}`];
  constructor() {
    super(); this.context = {}; this.filter = 'open'; this.showLocal = true; this.records = []; this.revision = 0;
    this.discovery = { loaded: false, loading: false, error: null, updatedAt: null };
    this.sources = new Map(); this.shells = new Map(); this.sourceControls = document.createElement('div'); this.sourceControls.className = 'source-controls';
    this.activity = new Map(); this.focusedAddress = ''; this.lastTabStatus = '';
  }
  connectedCallback() {
    super.connectedCallback();
    if (!this.channel && typeof BroadcastChannel !== 'undefined') {
      this.channel = new BroadcastChannel('todograph-project-plugins');
      this.channel.onmessage = event => { if (event.data === this.context.projectId) void this.controller?.refresh(); };
    }
    if (!this.catalogTimer) this.catalogTimer = setInterval(() => { if (this.context.active !== false) void this.controller?.refresh(); }, 15000);
    this.requestUpdate('context');
  }
  disconnectedCallback() {
    super.disconnectedCallback();
    queueMicrotask(() => {
      if (this.isConnected) return;
      clearInterval(this.catalogTimer); this.catalogTimer = null; this.channel?.close(); this.channel = null;
      this.controller?.dispose(); this.controller = null;
      for (const source of this.sources.values()) source.connection.dispose(); this.sources.clear(); this.activity.clear();
      for (const shell of this.shells.values()) { render(nothing, shell.header); render(nothing, shell.footer); shell.root.remove(); } this.shells.clear();
      this.records = []; this.discovery = { loaded: false, loading: false, error: null, updatedAt: null }; this.lastTabStatus = '';
    });
  }
  ensureController() {
    if (this.controller) return;
    this.controller = new ContributionSlotController({ slot: remarkSourceSlot,
      containerFor: record => this.shell(record).mount,
      onUnmount: record => this.removeSource(record.id),
      onChange: (records, discovery) => this.acceptCatalog(records, discovery) });
  }
  shell(record) {
    let shell = this.shells.get(record.id);
    if (!shell) {
      const root = document.createElement('section'), header = document.createElement('div'), mount = document.createElement('div'), footer = document.createElement('footer');
      root.className = 'source-box'; root.dataset.sourceId = record.id; mount.className = 'source-mount'; footer.className = 'source-footer'; root.append(header, mount, footer);
      shell = { root, header, mount, footer }; this.shells.set(record.id, shell); this.sourceControls.append(root);
    }
    return shell;
  }
  removeSource(id) {
    const source = this.sources.get(id);
    if (source) { source.element.removeEventListener('plugintabstatus', source.statusListener); source.connection.dispose(); this.sources.delete(id); }
    this.activity.delete(id); this.revision++;
  }
  acceptCatalog(records, discovery) {
    this.records = records; this.discovery = discovery;
    const desired = new Set(records.map(record => record.id));
    for (const id of [...this.sources.keys()]) if (!desired.has(id)) this.removeSource(id);
    for (const [id, shell] of this.shells) if (!desired.has(id)) { render(nothing, shell.header); render(nothing, shell.footer); shell.root.remove(); this.shells.delete(id); }
    for (const record of records) {
      this.shell(record);
      let source = this.sources.get(record.id);
      if (source && source.element !== record.elementNode) { this.removeSource(record.id); source = null; }
      if (!source && record.state === 'ready' && record.elementNode) {
        const scope = { projectId: this.context.projectId, directory: this.context.directory, epoch: this.context.epoch ?? 0 };
        const connection = new RemarkSourceConnection(record.id, scope, record.elementNode, read => {
          const state = this.sources.get(record.id); if (state?.connection !== connection) return;
          state.snapshot = read.snapshot; state.error = read.error; this.revision++; this.requestUpdate();
        });
        const statusListener = event => {
          if (event.target !== record.elementNode) return;
          event.stopPropagation();
          const status = event.detail;
          if (typeof status?.busy === 'boolean' && typeof status.attention === 'boolean') {
            this.activity.set(record.id, { busy: status.busy, attention: status.attention }); this.requestUpdate();
          }
        };
        source = { id: record.id, title: record.title, element: record.elementNode, connection, snapshot: null, error: null, statusListener };
        this.sources.set(record.id, source); record.elementNode.addEventListener('plugintabstatus', statusListener); connection.connect();
      }
      if (source) source.title = record.title;
    }
    // State-preserving DOM moves keep source controllers alive across priority changes.
    let next = this.sourceControls.firstElementChild;
    for (const [index, record] of records.entries()) {
      const node = this.shell(record).root;
      node.style.order = String(index);
      if (node !== next) {
        if (typeof this.sourceControls.moveBefore === 'function') this.sourceControls.moveBefore(node, next);
        // Older engines retain live controllers using flex priority rather than
        // detach/reconnect a source and destroy its pending forms.
      }
      next = node.nextElementSibling;
    }
    this.requestUpdate();
  }
  async recheck(record) {
    if (record) {
      void this.controller?.retry(record.pluginId);
      await this.sources.get(record.id)?.connection.refresh();
    } else {
      for (const source of this.sources.values()) void source.connection.refresh();
      void this.controller?.refresh();
    }
  }
  renderSourceHeader(record) {
    const source = this.sources.get(record.id), snapshot = source?.snapshot;
    const error = record.error || source?.error || snapshot?.error;
    const presentation = source ? sourcePresentation(source) : { icon: 'extension', tone: 'neutral' };
    return html`<header class="source-heading"><div class="source-title"><span class="source-icon" data-tone=${presentation.tone}>${icon(presentation.icon)}</span><h3>${record.title}</h3></div><div class="actions">
      <button @click=${() => this.recheck(record)} ?disabled=${record.state === 'loading' || snapshot?.loading}>${icon('refresh')}Перечитать источник</button>
    </div></header>
    ${record.state === 'loading' || source && !snapshot?.loaded && !error ? html`<span class="preloader" role="status" aria-label=${`Загрузка источника: ${record.title}`}>${record.title}</span>` : nothing}
    ${error ? html`<div class="source-problem" role="alert">${icon('error_outline')}<div><strong>Источник недоступен: ${record.title}</strong><p>${error}</p><p class="hint">Другие источники и их действия остаются доступны.</p>
      ${snapshot?.loaded ? html`<p class="hint">Показаны последние успешно прочитанные данные. Время не обновлено.</p>` : nothing}
      ${record.state === 'unavailable' ? html`<p class="hint">Данные владельца не удалены. Проверьте подключение и включение источника в настройках проекта, затем перечитайте источник.</p><a href=${`/projects/${encodeURIComponent(this.context.projectId)}/settings`}>Настройки проекта</a>` : nothing}
      </div><button @click=${() => this.recheck(record)} ?disabled=${record.state === 'loading' || snapshot?.loading}>Повторить чтение ${record.title}</button></div>` : nothing}
    ${snapshot?.hasMore ? html`<p class="hint">Показана часть замечаний этого источника.</p><button @click=${() => source.connection.refresh(true)} ?disabled=${snapshot.loading}>Предыдущие замечания: ${record.title}</button>` : nothing}`;
  }
  updated(changed) {
    if (changed.has('context') || !this.controller) {
      this.ensureController(); this.controller.setContext(this.context);
    }
    for (const record of this.records) {
      const shell = this.shell(record), source = this.sources.get(record.id);
      shell.root.setAttribute('aria-busy', String(record.state === 'loading' || !!source && !source.snapshot?.loaded && !source.error && !source.snapshot?.error));
      render(this.renderSourceHeader(record), shell.header);
      render(source?.snapshot?.updatedAt ? html`<span class="source-time">${icon('schedule')}Последнее успешное чтение: <time datetime=${source.snapshot.updatedAt}>${new Date(source.snapshot.updatedAt).toLocaleString('ru-RU')}</time></span>` : nothing, shell.footer);
    }
    const status = { busy: [...this.activity.values()].some(value => value.busy), attention: !!this.discovery.error || this.records.some(record => record.error) ||
      [...this.sources.values()].some(source => source.error || source.snapshot?.error) || [...this.activity.values()].some(value => value.attention) };
    const signature = JSON.stringify(status);
    if (signature !== this.lastTabStatus) { this.lastTabStatus = signature; this.dispatchEvent(new CustomEvent('plugintabstatus', { detail: status, bubbles: true, composed: true })); }
    this.focusDeepLink();
  }
  focusDeepLink() {
    const address = JSON.stringify([this.context.projectId, this.context.directory, this.context.epoch ?? 0]);
    if (this.focusedAddress === address) return;
    const commentId = new URL(location.href).searchParams.get('commentId');
    if (!commentId || commentId.length > 512) return;
    const rows = remarkRows([...this.sources.values()]).filter(row => row.item.key === commentId);
    if (rows.length !== 1) return;
    this.focusedAddress = address; this.filter = 'all'; this.showLocal = true;
    void this.updateComplete.then(() => {
      const node = [...this.renderRoot.querySelectorAll('tg-remarks-card')].find(card => card.row?.id === rows[0].id);
      node?.scrollIntoView({ block: 'center' }); node?.focus({ preventScroll: true });
    });
  }
  render() {
    const sources = [...this.sources.values()], rows = remarkRows(sources);
    const counts = remarkCounts(this.records, sources, this.discovery, this.showLocal);
    let ordinal = 0; const visible = rows.filter(row => matchesRemark(row, this.filter, this.showLocal));
    return html`<section class="remarks" aria-label="Замечания рабочей копии">
      <header class="remarks-toolbar"><div class="remarks-title"><h2>${icon('forum')}Замечания</h2><span class="hint">Сравните исходный комментарий с ответом ИИ, затем выберите действие.</span></div></header>
      <div class="remarks-filters"><label>Фильтр замечаний<select aria-label="Фильтр замечаний" .value=${this.filter} @change=${event => { this.filter = event.target.value; }}>
        <option value="open">Открытые у нас · ${counts.known ? counts.open : '—'}</option><option value="closed">Закрытые у нас · ${counts.known ? counts.closed : '—'}</option><option value="all">Все · ${counts.known ? counts.total : '—'}</option>
      </select></label><label class="local-toggle"><input type="checkbox" .checked=${this.showLocal} @change=${event => { this.showLocal = event.target.checked; }}>Показывать локальные</label>
       <span class="hint filter-summary" role="status">${counts.known || sources.some(source => source.snapshot?.loaded) ? html`Показано: ${visible.length}${!counts.known ? ' · итог по всем источникам пока не подтверждён' : ''}` : 'Данные источников ещё не подтверждены'}</span><button class="refresh-all" @click=${() => this.recheck()}>${icon('refresh')}Перечитать данные</button></div>
      <section aria-label="Источники замечаний" class="sources" aria-busy=${!this.discovery.loaded && this.discovery.loading}>
        ${!this.discovery.loaded && this.discovery.loading ? html`<div class="preloader" role="status" aria-label="Обнаружение источников замечаний">Обнаружение источников</div>` : nothing}
        ${this.discovery.error ? html`<p class="error" role="alert">${this.discovery.error}</p><button @click=${() => this.controller?.refresh()}>Повторить обнаружение источников</button>` : nothing}
        ${this.sourceControls}
        ${this.discovery.loaded && !this.records.length && !this.discovery.error ? html`<div class="empty"><h3>Источники замечаний не подключены</h3><p>Подключите совместимый источник в настройках плагинов проекта. Установка пакета — отдельное действие.</p><a href=${`/projects/${encodeURIComponent(this.context.projectId)}/settings`}>Настройки проекта</a><button @click=${() => this.controller?.refresh()}>Проверить источники</button></div>` : nothing}
      </section>
      ${counts.known && !visible.length && this.records.length ? html`<p class="empty">По выбранному фильтру замечаний нет. Выберите «Все» или включите локальные замечания.</p>` : nothing}
      <div class="remark-list" aria-label="Список замечаний">${repeat(rows, row => row.id, row => {
        const shown = matchesRemark(row, this.filter, this.showLocal); if (shown) ordinal++;
        return html`<tg-remarks-card .row=${row} .ordinal=${shown ? ordinal : 0} ?hidden=${!shown} tabindex="-1"></tg-remarks-card>`;
      })}</div>
    </section>`;
  }
}
customElements.define('tg-remarks', Remarks);
