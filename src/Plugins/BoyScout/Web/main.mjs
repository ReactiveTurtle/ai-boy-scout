import { PluginWidget, html, nothing, icon } from 'todograph:ui/sdk.mjs';
import { markdown } from 'todograph:ui/markdown.mjs';
import 'todograph:ui/ai-profile.mjs';
import { css, unsafeCSS } from 'lit';
import { repeat } from 'lit/directives/repeat.js';
import styles from './styles.scss';

const labels = { open: 'Открыт', accepted: 'Принят', planned: 'Запланирован', resolved: 'Исправлен', dismissed: 'Отклонён' };
const states = { Requested: 'В очереди', Queued: 'В очереди', CreatingChat: 'Создание чата', Awaiting: 'Проверка', Completed: 'Проверен', Failed: 'Проверка завершилась с ошибкой' };
const date = value => value ? new Date(value).toLocaleString('ru-RU') : '';
class Scout extends PluginWidget {
  static styles = [PluginWidget.styles, css`${unsafeCSS(styles)}`];
  static properties = { ...PluginWidget.properties, projects: { state: true }, selectedProject: { state: true }, projectError: { state: true },
    list: { state: true }, processing: { state: true }, detail: { state: true }, selectedId: { state: true }, query: { state: true }, filter: { state: true },
    loading: { state: true }, errors: { state: true }, composing: { state: true }, draft: { state: true }, statusDraft: { state: true }, historyView: { state: true },
    profileReady: { state: true }, importing: { state: true }, importFile: { state: true } };
  constructor() {
    super(); this.pluginId = 'boy-scout'; this.projects = null; this.selectedProject = ''; this.projectError = '';
    this.list = null; this.processing = null; this.detail = null; this.selectedId = ''; this.query = ''; this.filter = '';
    this.loading = {}; this.errors = {}; this.composing = false; this.draft = {}; this.statusDraft = 'open'; this.historyView = false;
    this.profileReady = false; this.epoch = 0; this.tickets = {}; this.importing = false; this.importFile = null;
  }
  get projectId() { return this.context?.projectId || this.selectedProject; }
  connectedCallback() {
    super.connectedCallback();
    this.timer = setInterval(() => { if (!document.hidden && this.projectId) for (const area of ['reports', 'processing', ...(this.selectedId ? ['detail'] : [])]) if (!this.loading[area]) void this.read(area); }, 6000);
  }
  disconnectedCallback() { clearInterval(this.timer); this.epoch++; super.disconnectedCallback(); }
  updated(changed) {
    if (changed.has('context')) {
      if (this.context.projectId) void this.choose(this.context.projectId);
      else if (this.context.application && this.projects === null) void this.loadProjects();
    }
    const projectChoice = this.renderRoot.querySelector('.project-select select');
    if (projectChoice && projectChoice.value !== this.projectId) projectChoice.value = this.projectId;
  }
  async loadProjects() {
    try {
      const projects = await this.request('/api/projects'); if (!this.isConnected) return;
      if (!Array.isArray(projects)) throw new Error('Список проектов не подтверждён.');
      this.projects = projects; this.projectError = '';
      let saved; try { saved = localStorage.getItem('todograph:boy-scout:project'); } catch { /* selection only */ }
      if (!this.selectedProject && projects.length) await this.choose(projects.some(row => row.id === saved) ? saved : projects[0].id);
    } catch (error) { this.projectError = error.message; }
  }
  async choose(project) {
    this.epoch++; this.selectedProject = project; this.selectedId = ''; this.detail = null; this.list = null; this.processing = null;
    this.loading = {}; this.errors = {}; this.query = ''; this.filter = ''; this.composing = false; this.historyView = false; this.importing = false; this.importFile = null;
    this.profileReady = false; this.error = ''; this.notice = ''; this.pending = null; this.busy = false;
    try {
      localStorage.setItem('todograph:boy-scout:project', project);
      this.draft = JSON.parse(sessionStorage.getItem(this.key + ':draft') ?? '{}');
      this.pending = JSON.parse(sessionStorage.getItem(this.key) ?? 'null');
      if (this.pending && (!this.pending.path?.startsWith(this.url('')) || !/^[0-9a-f-]{36}$/i.test(this.pending.body?.requestId ?? ''))) throw new Error('Некорректное ожидающее действие.');
    } catch { this.pending = { invalid: true }; this.error = 'Не удалось прочитать черновик/исходный requestId. Запись заблокирована, восстановите хранилище вкладки.'; }
    for (const area of ['reports', 'processing']) void this.read(area);
    if (this.pending && !this.pending.invalid) void this.reconcile();
  }
  async read(area, more = false) {
    if (!this.projectId || area === 'detail' && !this.selectedId || this.loading[area]) return;
    const project = this.projectId, epoch = this.epoch, id = this.selectedId;
    const ticket = (this.tickets[area] ?? 0) + 1; this.tickets[area] = ticket;
    const current = () => this.isConnected && this.projectId === project && this.epoch === epoch && this.tickets[area] === ticket && (area !== 'detail' || this.selectedId === id);
    this.loading = { ...this.loading, [area]: true };
    const params = new URLSearchParams({ limit: '40' }); if (this.query.trim()) params.set('query', this.query.trim()); if (this.filter) params.set('status', this.filter);
    if (area === 'reports' && (more || this.list?.items?.length > 40)) params.set('limit', String(Math.min(100, (this.list?.items?.length ?? 0) + (more ? 40 : 0))));
    // Paging beyond 100 remains explicit; normal refresh merges the already visible window without losing rows.
    if (more && this.list?.items?.length >= 100 && this.list.nextBefore) { params.set('before', String(this.list.nextBefore)); params.set('limit', '40'); }
    try {
      const data = await this.request(area === 'detail' ? `reports/${encodeURIComponent(id)}` : area === 'reports' ? 'reports?' + params : 'processing');
      if (!current()) return;
      if (area === 'reports') {
        if (!Array.isArray(data.items)) throw new Error('Список отчётов не подтверждён.');
        if (params.has('before')) this.list = { ...data, items: [...this.list.items, ...data.items.filter(row => !this.list.items.some(old => old.id === row.id))] };
        else if (!more && this.list?.items.length > 100) this.list = { ...data, nextBefore: this.list.nextBefore, items: [...data.items, ...this.list.items.filter(row => !data.items.some(fresh => fresh.id === row.id))] };
        else this.list = data;
        if (!this.selectedId && !this.composing && data.items.length) this.select(data.items[0].id);
      } else if (area === 'detail') this.detail = data;
      else this.processing = data;
      this.errors = { ...this.errors, [area]: '' };
    } catch (error) { if (current()) this.errors = { ...this.errors, [area]: error.message }; }
    finally { if (current()) this.loading = { ...this.loading, [area]: false }; }
  }
  select(id) { this.tickets.detail = (this.tickets.detail ?? 0) + 1; this.loading = { ...this.loading, detail: false }; this.selectedId = id; this.detail = null; this.composing = false; this.historyView = false; this.statusDraft = this.list?.items.find(row => row.id === id)?.status ?? 'open'; void this.read('detail'); }
  search() { this.tickets.reports = (this.tickets.reports ?? 0) + 1; this.tickets.detail = (this.tickets.detail ?? 0) + 1; this.loading = { ...this.loading, reports: false, detail: false }; this.list = null; this.selectedId = ''; this.detail = null; void this.read('reports'); }
  edit(field, value) { this.draft = { ...this.draft, [field]: value }; try { sessionStorage.setItem(this.key + ':draft', JSON.stringify(this.draft)); } catch { this.error = 'Черновик не сохранился. Не закрывайте форму до подтверждения результата.'; } }
  async write(path, body) {
    if (this.busy || this.pending) return;
    const key = this.key, epoch = this.epoch, project = this.projectId;
    const pending = { path: this.url(path), body: { ...body, requestId: crypto.randomUUID() } };
    try { sessionStorage.setItem(key, JSON.stringify(pending)); } catch { this.error = 'requestId не сохранился. Запрос не отправлен.'; return; }
    this.pending = pending; this.busy = true; this.error = ''; this.notice = '';
    try {
      const receipt = await this.request(pending.path, { method: 'POST', body: JSON.stringify(pending.body) });
      await this.complete(key, project, epoch, pending, receipt);
      if (path === 'reports' && this.key === key && JSON.stringify(this.draft) === JSON.stringify(body)) { this.draft = {}; this.composing = false; sessionStorage.removeItem(key + ':draft'); this.select(receipt.result.id); }
    } catch (error) {
      if ([400, 403, 404, 409].includes(error.status)) { sessionStorage.removeItem(key); if (this.key === key) this.pending = null; }
      if (this.key === key) this.error = error.message + (this.pending ? ' Исход не подтверждён. Проверьте исходную квитанцию без повторной отправки.' : '');
    } finally { if (this.key === key && this.epoch === epoch) this.busy = false; }
  }
  async complete(key, project, epoch, pending, receipt) {
    if (receipt.requestId !== pending.body.requestId || receipt.state !== 'Completed') throw new Error('Квитанция не подтверждена.');
    sessionStorage.removeItem(key);
    if (this.key !== key || this.projectId !== project || this.epoch !== epoch) return;
    this.pending = null; this.notice = 'Сохранено'; this.error = '';
    for (const area of ['reports', 'processing', ...(this.selectedId ? ['detail'] : [])]) void this.read(area);
  }
  async reconcile() {
    if (!this.pending || this.pending.invalid || this.busy) return;
    const key = this.key, epoch = this.epoch, project = this.projectId, pending = this.pending; this.busy = true;
    try { const receipt = await this.request('receipts/' + pending.body.requestId); await this.complete(key, project, epoch, pending, receipt); }
    catch (error) { if (this.key === key) this.error = error.message + ' Автоматический повтор не выполнялся.'; }
    finally { if (this.key === key && this.epoch === epoch) this.busy = false; }
  }
  loader(label) { return html`<span class="preloader" role="status" aria-label=${label}>${label}</span>`; }
  feedback(area) { return this.errors[area] ? html`<div class="error" role="alert">${icon('error')}<span>${this.errors[area]}</span><button @click=${() => this.read(area)}>Повторить чтение</button></div>` : nothing; }
  async file(event) {
    const file = event.target.files?.[0]; if (!file) return;
    const epoch = this.epoch;
    try { if (file.size > 16 * 1024 * 1024) throw new Error('Архив больше 16 МиБ. Частичный импорт запрещён.'); const data = JSON.parse(await file.text()); if (this.epoch === epoch) { this.importFile = data; this.error = ''; } }
    catch (error) { if (this.epoch === epoch) { this.importFile = null; this.error = error.message; } }
  }
  async download() {
    try { const archive = await this.request('archive'); const link = document.createElement('a'); const url = URL.createObjectURL(new Blob([JSON.stringify(archive, null, 2)], { type: 'application/json' })); link.href = url; link.download = `boy-scout-legacy-${this.projectId}.json`; link.click(); URL.revokeObjectURL(url); }
    catch (error) { this.error = error.message; }
  }
  processingPanel() {
    const p = this.processing;
    return html`<section class="processing" aria-label="Фоновая проверка" aria-busy=${!p && this.loading.processing ? 'true' : 'false'}><div class="toolbar"><h2>${icon('psychology')}Фоновая проверка</h2>${p ? html`<span class=${'badge ' + (p.error ? 'warning' : p.enabled ? 'success' : '')}>${icon(p.error ? 'warning' : p.enabled ? 'play_circle' : 'pause_circle')}${p.error ? 'Требуется решение' : p.enabled ? 'Включена' : 'На паузе'}</span>` : nothing}</div>
      ${!p && this.loading.processing ? this.loader('Загрузка состояния обработки') : nothing}${this.feedback('processing')}
      <tg-ai-profile .address=${{ projectId: this.projectId, pluginId: this.pluginId, purpose: 'triage' }} @profilechange=${event => this.profileReady = event.detail.ready}></tg-ai-profile>
      ${p ? html`<div class="actions"><button class=${p.enabled ? '' : 'primary'} ?disabled=${this.busy || !!this.pending || !p.enabled && !this.profileReady} @click=${() => this.write('processing', { enabled: !p.enabled, expectedRevision: p.revision })}>${icon(p.enabled ? 'pause' : 'play_arrow')}${p.enabled ? 'Приостановить' : 'Включить проверку'}</button><span class="hint">В очереди: ${p.queued} · Выполняется: ${p.running}</span></div><p class="hint">Включение разрешает read-only проверку открытых отчётов этого проекта и его worktree. ИИ не исправляет код и не создаёт задачи.</p><p class="snapshot">Обновлено ${date(p.observedAt)}</p>` : nothing}
      ${p?.error ? html`<div class="decision"><strong>${icon('warning')}Фоновая проверка остановлена</strong><p>${p.error}</p><p>Настройте недостающую возможность и продолжите исходную проверку либо отложите её. Очередь и история сохранятся; новые права не выдаются.</p><div class="actions">${[['continue', 'Продолжить исходную проверку'], ['defer', 'Отложить'], ['cancel', 'Отменить обработку']].map(([optionId, label]) => html`<button ?disabled=${this.busy || !!this.pending || !p.decisionId} @click=${() => this.write('processing/decision', { decisionId: p.decisionId, optionId })}>${label}</button>`)}</div><p class="hint">${p.decisionStatus?.startsWith('Undelivered') ? 'Обращение не доставлено: ' + p.decisionStatus : p.decisionId ? 'Обращение AInbox №' + p.decisionId : 'Публикуем это обращение в AInbox. Решение ещё не принято.'}</p><button @click=${() => this.read('processing')}>Проверить состояние обращения</button></div>` : nothing}
    </section>`;
  }
  listPanel() {
    return html`<section class="reports" aria-label="Отчёты" aria-busy=${!this.list && this.loading.reports ? 'true' : 'false'}><div class="toolbar"><h2>Отчёты</h2><button @click=${() => this.read('reports')} ?disabled=${this.loading.reports}>${icon('refresh')}Обновить</button></div><form class="filters" @submit=${event => { event.preventDefault(); this.search(); }}><label>Поиск<input type="search" .value=${this.query} @input=${event => this.query = event.target.value} placeholder="Текст, место или номер отчёта" /></label><label>Статус<select .value=${this.filter} @change=${event => { this.filter = event.target.value; this.search(); }}><option value="">Все статусы</option>${Object.entries(labels).map(([id, label]) => html`<option value=${id}>${label}</option>`)}</select></label><button>Найти</button></form>
      ${!this.list && this.loading.reports ? this.loader('Загрузка отчётов') : nothing}${this.feedback('reports')}
      ${this.list ? html`<p class="snapshot">${this.list.total} отчётов · Обновлено ${date(this.list.observedAt)}</p><div class="rows">${repeat(this.list.items, row => row.id, row => html`<button class=${'row ' + (this.selectedId === row.id ? 'selected' : '')} @click=${() => this.select(row.id)} aria-pressed=${String(this.selectedId === row.id)}><span class="row-meta"><code>${row.id}</code><span class=${'badge ' + (row.status === 'resolved' ? 'success' : '')}>${labels[row.status]}</span></span><strong>${row.title}</strong><span class="hint">${row.location || 'Место не указано'}</span></button>`)}</div>${!this.list.items.length ? html`<div class="empty">${icon('fact_check')}<h3>${this.query || this.filter ? 'Нет совпадений' : 'Отчётов пока нет'}</h3><p>${this.query || this.filter ? 'Измените поиск или статус.' : 'Добавьте наблюдение здесь или через MCP. Проверка не разрешает исправление.'}</p></div>` : nothing}${this.list.nextBefore ? html`<button class="more" ?disabled=${this.loading.reports} @click=${() => this.read('reports', true)}>Загрузить ещё</button>` : nothing}` : nothing}
    </section>`;
  }
  detailPanel() {
    const d = this.detail;
    return html`<section class="detail" aria-label="Карточка отчёта" aria-busy=${!d && this.loading.detail ? 'true' : 'false'}>
      ${this.composing ? html`<h2>Новое наблюдение</h2><form @submit=${event => { event.preventDefault(); void this.write('reports', this.draft); }}>${[['title', 'Название', 300], ['observation', 'Проверенное наблюдение', 16000], ['location', 'Место в коде', 4096], ['impact', 'Последствия', 16000], ['suggestedAction', 'Предлагаемый следующий шаг', 16000]].map(([key, label, maximum]) => html`<label>${label}<textarea rows=${key === 'observation' ? 5 : 2} maxlength=${maximum} ?required=${key === 'title' || key === 'observation'} .value=${this.draft[key] ?? ''} @input=${event => this.edit(key, event.target.value)}></textarea></label>`)}<div class="actions"><button class="primary" ?disabled=${this.busy || !!this.pending}>Сохранить наблюдение</button><button type="button" @click=${() => this.composing = false}>К карточке</button></div></form>` : html`${!d && this.loading.detail ? this.loader('Загрузка карточки отчёта') : nothing}${this.feedback('detail')}${d ? html`<div class="row-meta"><code>${d.id}</code><span class="badge">${labels[d.status]}</span></div><h2>${d.title}</h2><p class="hint">${d.location || 'Место не указано'} · ${date(d.createdAt)}</p><p class="path">${d.project}</p><nav class="actions"><button aria-pressed=${String(!this.historyView)} @click=${() => this.historyView = false}>Наблюдение и проверка</button><button aria-pressed=${String(this.historyView)} @click=${() => this.historyView = true}>История</button></nav>
        ${this.historyView ? html`<h3>История статусов</h3>${d.history.map(row => html`<p>${labels[row.status]} · ${date(row.at)}</p>`)}<h3>Проверки ИИ</h3>${d.reviews.map(row => html`<article class="review"><strong>${states[row.state] ?? row.state} · ${date(row.createdAt)}</strong><p class="hint">${row.model} ${row.variant}</p>${row.answer ? markdown(row.answer) : html`<p>${row.error || 'Заключение пока не получено.'}</p>`}</article>`)}${d.legacy ? html`<h3>Сохранённая прежняя история</h3><p class="hint">Исходные поля, предложения, BST-задачи и решения сохранены без переписывания.</p><pre>${JSON.stringify(d.legacy, null, 2)}</pre>` : nothing}<button @click=${this.download}>Скачать полный архив импорта проекта</button>` : html`<h3>Наблюдение</h3><p class="prose">${d.observation}</p>${d.impact ? html`<h3>Последствия</h3><p class="prose">${d.impact}</p>` : nothing}${d.suggestedAction ? html`<h3>Предлагаемый следующий шаг</h3><p class="prose">${d.suggestedAction}</p>` : nothing}<section class="review"><h3>${icon('psychology')}Заключение ИИ</h3>${d.reviews.length ? html`<p class="hint">${states[d.reviews.at(-1).state] ?? d.reviews.at(-1).state} · ${date(d.reviews.at(-1).createdAt)}</p>${d.reviews.at(-1).answer ? markdown(d.reviews.at(-1).answer) : html`<p>Проверка ещё не завершена. Состояние и необходимые действия — в панели фоновой обработки.</p>`}` : html`<p>Пока не проверено. Включите фоновую обработку в панели выше.</p>`}</section><div class="actions"><label>Новый статус<select .value=${this.statusDraft} @change=${event => this.statusDraft = event.target.value}>${Object.entries(labels).map(([id, label]) => html`<option value=${id}>${label}</option>`)}</select></label><button ?disabled=${this.busy || !!this.pending || this.statusDraft === d.status} @click=${() => this.write(`reports/${encodeURIComponent(d.id)}/status`, { status: this.statusDraft, expectedUpdatedAt: d.updatedAt })}>Сохранить статус</button><button ?disabled=${this.busy || !!this.pending || d.reviews.some(row => ['Requested', 'Queued', 'CreatingChat', 'Awaiting'].includes(row.state))} @click=${() => this.write(`reports/${encodeURIComponent(d.id)}/review`, { expectedUpdatedAt: d.updatedAt })}>Проверить заново</button></div><p class="hint">Заключение не меняет статус автоматически. Исправление выполняется только по отдельному поручению.</p>`}` : !this.loading.detail ? html`<div class="empty">${icon('description')}<h2>Выберите отчёт</h2><p>Здесь появятся исходное наблюдение, заключение ИИ и история.</p></div>` : nothing}`}
    </section>`;
  }
  render() {
    return html`<header class="page-heading"><p class="hint">Наблюдения за пределами текущей задачи. Ничего не исправляется автоматически.</p><div class="actions"><button class="primary" ?disabled=${!this.projectId} @click=${() => { this.composing = true; this.historyView = false; }}>${icon('add')}Новое наблюдение</button><button ?disabled=${!this.projectId} @click=${() => this.importing = !this.importing}>${icon('upload_file')}Импорт прежних данных</button></div></header>
      ${!this.context.projectId ? html`${this.projectError ? html`<p class="error" role="alert">${this.projectError}<button @click=${this.loadProjects}>Повторить чтение проектов</button></p>` : nothing}${this.projects === null ? this.loader('Загрузка проектов') : this.projects.length ? html`<label class="project-select">Проект<select aria-label="Проект Boy Scout" .value=${this.selectedProject} @change=${event => this.choose(event.target.value)}>${this.projects.map(project => html`<option value=${project.id}>${project.name}</option>`)}</select></label>` : html`<p>Сначала добавьте проект в TodoGraph. <a href="/">Открыть проекты</a></p>`}` : nothing}
      ${this.projectId ? html`${this.error ? html`<p class="error" role="alert">${icon('error')}${this.error}</p>` : nothing}${this.notice ? html`<p class="notice" role="status">${icon('check_circle')}${this.notice}</p>` : nothing}${this.pending ? html`<div class="decision"><p>Ожидает подтверждения requestId: <code>${this.pending.body?.requestId ?? 'повреждённая запись'}</code>. Новый запрос не отправляется.</p><button ?disabled=${this.busy || this.pending.invalid} @click=${this.reconcile}>Проверить исходную квитанцию</button></div>` : nothing}
        ${this.importing ? html`<section class="import"><h2>Импорт прежних отчётов</h2><p>Выберите проектный JSON из сохранённого экспорта SQLite. Исходная база не удаляется. Корень проекта проверяется сервером; тексты, номера и история не перезаписываются.</p><label>Архив проекта<input type="file" accept="application/json,.json" @change=${this.file} /></label>${this.importFile ? html`<p>Источник: ${this.importFile.sourcePath} · ${this.importFile.items?.length ?? '?'} отчётов</p><button ?disabled=${this.busy || !!this.pending} @click=${() => this.write('import', { ...this.importFile, requestId: undefined })}>Импортировать с сохранением истории</button>` : nothing}<p class="hint">Экспорт: <code>node src/Plugins/BoyScout/Tools/export-legacy.mjs --database &lt;reports.db&gt; --output &lt;новый-каталог&gt;</code></p></section>` : nothing}
        ${this.processingPanel()}<div class="workspace">${this.listPanel()}${this.detailPanel()}</div>` : nothing}`;
  }
}
customElements.define('tg-boy-scout', Scout);
