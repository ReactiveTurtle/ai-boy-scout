import { PluginWidget, html, nothing, icon } from '../../UI/sdk.mjs';
import { parsePatch } from 'diff';
import { repeat } from 'lit/directives/repeat.js';
import { taskDiffSyntax } from '../../../TodoGraph.WebApp/src/app/shared/git-diff/entities/task-diff-syntax.ts';
import { css, unsafeCSS } from 'lit';
import styles from './styles.scss';
import { address, navigationTree, folderCollapsed, toggleTreeFolder } from './file-navigation.mjs';
import { viewedKey, viewedVersion, lineLabel, sameCommentRequest, currentComment } from './file-review-state.mjs';
import { markdown } from '../../UI/markdown.mjs';
import { checkCommentLines, unknownLineRelevance } from './comment-line-relevance.mjs';
import './remarks-source.mjs';
import { navigateContribution } from '../../UI/navigation.mjs';
import '../../UI/contribution-slot.mjs';
import '../../UI/background-watches.mjs';
class Changes extends PluginWidget {
  static properties = { ...PluginWidget.properties, state: { state: true }, stale: { state: true }, loading: { state: true }, filter: { state: true }, draft: { state: true }, commentBusy: { state: true }, reviewPending: { state: true }, mode: { state: true }, selected: { state: true }, collapsed: { state: true }, statusFilter: { state: true }, sort: { state: true }, parentState: { state: true }, parentLoading: { state: true }, parentError: { state: true }, rangePreview: { state: true }, commentError: { state: true }, commentsIndex: { state: true }, commentsLoading: { state: true }, commentsError: { state: true }, fileComments: { state: true }, fileCommentsLoading: { state: true }, fileCommentsError: { state: true }, viewed: { state: true }, contexts: { state: true }, contextBusy: { state: true }, contextErrors: { state: true } };
  static styles = [PluginWidget.styles, css`${unsafeCSS(styles)}`];
  static { for (const name of ['observedAt','parentObservedAt','nextRefreshAt','parentNextRefreshAt','backgroundPending','parentBackgroundPending','contextLimitReached','refreshPending','snapshotError']) this.createProperty(name, { state: true }); }
  constructor() { super(); this.pluginId = 'git-changes'; this.state = null; this.loading = false; this.filter = ''; this.draft = null; this.commentBusy = false; this.reviewPending = null; this.mode = 'tree'; this.selected = null; this.collapsed = new Set(); this.statusFilter = 'all'; this.sort = 'path'; this.navWidth = 352; this.rowCounts = {}; this.patchCache = new Map(); this.parentState = null; this.parentLoading = false; this.parentError = ''; this.parentRevision = 0; this.contexts = {}; this.contextBusy = {}; this.contextErrors = {}; }
  contextKey(file) { return JSON.stringify([this.projectId, this.directory, file.id, file.version?.id]); }
  contextFor(file) { return this.contexts[this.contextKey(file)]; }
  contextStale(file) { return !!this.contextErrors[this.contextKey(file)]?.stale; }
  rowKey(row) { return row.kind === 'hunk' || row.kind === 'note' ? `${row.kind}:${row.rowIdentity ?? row.contextOrigin ?? row.text}` : `${row.kind}:${row.old ?? ''}:${row.next ?? ''}`; }
  async loadContext(file, comparison, requested = null, origin = 'tail') {
    const key = this.contextKey(file), prior = this.contextFor(file);
    if (this.contextBusy[key] || this.loading || this.stale || this.contextStale(file) || file.version?.kind !== 'ContentFingerprint' || comparison === 'Parent' && (this.parentLoading || this.parentError)) return false;
    const contextLines = requested ?? Math.min(1_000_000, (prior?.contextLines ?? 3) + 20), project = this.projectId, directory = this.directory;
    const current = this.currentFile(), body = this.renderRoot.querySelector('.viewer-body');
    const selected = current?.comparison === comparison && current.file.id === file.id;
    const anchor = selected && body ? [...body.querySelectorAll('[data-code-row]')].find(row => row.getBoundingClientRect().bottom > body.getBoundingClientRect().top) : null;
    const anchorKey = anchor?.dataset.codeRow, anchorTop = anchor?.getBoundingClientRect().top;
    const previousRows = this.rows(file).slice(0, this.rowCounts[comparison + ':' + file.id] ?? 80);
    const last = previousRows.filter(row => row.kind !== 'hunk' && row.kind !== 'note').at(-1);
    this.contextBusy = { ...this.contextBusy, [key]: origin };
    const errors = { ...this.contextErrors }; delete errors[key]; this.contextErrors = errors;
    try {
      const result = await this.request('context?' + new URLSearchParams({ directory, comparison, fileId: file.id, version: file.version.id, contextLines: String(contextLines) }));
      if (project !== this.projectId || directory !== this.directory || !this.snapshot(comparison)?.files.some(candidate => candidate.id === file.id && candidate.version?.id === file.version.id)) return false;
      if (result.fileId !== file.id || result.comparison !== comparison || result.version?.id !== file.version.id || result.version?.kind !== file.version.kind || result.contextLines !== contextLines || typeof result.patch !== 'string' || typeof result.complete !== 'boolean')
        throw new Error('Версия подгруженного контекста не подтверждена.');
      const contexts = { ...this.contexts }; delete contexts[key]; contexts[key] = result;
      if (Object.keys(contexts).length > 20) delete contexts[Object.keys(contexts)[0]];
      this.contexts = contexts;
      if (prior) this.patchCache.delete(file.version.id + ':context:' + prior.contextLines);
      const rows = this.rows(file), index = last ? rows.findIndex(row => this.rowKey(row) === this.rowKey(last)) : -1;
      if (index >= 0) this.rowCounts[comparison + ':' + file.id] = Math.max(previousRows.length, index + 1);
      await this.updateComplete;
      const now = this.currentFile();
      if (body && body === this.renderRoot.querySelector('.viewer-body') && now?.comparison === comparison && now.file.version?.id === file.version.id && anchorKey) {
        const same = body.querySelector(`[data-code-row="${anchorKey}"]`); if (same) body.scrollTop += same.getBoundingClientRect().top - anchorTop;
      }
      return true;
    } catch (error) {
      if (project === this.projectId && directory === this.directory) this.contextErrors = { ...this.contextErrors, [key]: { message: error.message, origin, stale: error.receipt?.code === 'FileVersionChanged' } };
      return false;
    } finally { const busy = { ...this.contextBusy }; delete busy[key]; this.contextBusy = busy; }
  }
  contextControls(file, comparison, count = null, origin = 'tail') {
    const key = this.contextKey(file), busy = !!this.contextBusy[key], blocked = busy || this.loading || this.stale || this.contextStale(file) || this.parentLoading && comparison === 'Parent';
    return html`<div class="context-controls" aria-busy=${busy}>${icon('unfold_more')}<span>${count == null ? 'Контекст за пределами показанных изменений' : `Скрыто неизменённых строк: ${count}`}</span>
      <button type="button" aria-label=${`Подгрузить ещё 20 строк контекста файла ${file.path}`} ?disabled=${blocked} @click=${() => this.loadContext(file, comparison, null, origin)}>Ещё 20 строк вокруг изменений</button>
      <button type="button" aria-label=${`Подгрузить весь контекст файла ${file.path}`} ?disabled=${blocked} @click=${() => this.loadContext(file, comparison, 1_000_000, origin)}>Весь контекст</button>
      ${this.contextBusy[key] === origin ? html`<span class="preloader" role="status" aria-label="Подгружаем контекст файла">Читаем строки…</span>` : nothing}
      ${this.contextErrors[key]?.origin === origin ? html`<span class="context-error" role="alert">${this.contextErrors[key].message}</span>${this.contextStale(file) ? html`<button type="button" @click=${this.load}>Перечитать группы</button>` : nothing}` : nothing}</div>`;
  }
  get navigationKey() { return `todograph:changes-navigation:v1:${this.projectId}:${this.directory}`; }
  get viewedStorageKey() { return `todograph:changes-viewed:v1:${this.projectId}:${this.directory}`; }
  restoreViewed() { try { const value = JSON.parse(localStorage.getItem(this.viewedStorageKey) ?? '{}'); this.viewed = value && !Array.isArray(value) && typeof value === 'object' ? value : {}; } catch { this.viewed = {}; this.notice = 'Не удалось прочитать отметки просмотра. Git и замечания не изменялись.'; } }
  isViewed(file, comparison) { return !!viewedVersion(file) && this.viewed?.[viewedKey(comparison, file)] === viewedVersion(file); }
  toggleViewed(file, comparison, checked) {
    const next = { ...this.viewed }; if (checked) next[viewedKey(comparison, file)] = viewedVersion(file); else delete next[viewedKey(comparison, file)];
    try { localStorage.setItem(this.viewedStorageKey, JSON.stringify(next)); this.viewed = next; } catch { this.notice = 'Отметка просмотра не сохранена: хранилище браузера недоступно.'; }
  }
  commentCount(path) { return this.commentsIndex?.[path]?.totalCount ?? 0; }
  commentOpenCount(path) { return this.commentsIndex?.[path]?.openCount ?? 0; }
  async loadCommentIndex() {
    const revision = this.commentsRevision = (this.commentsRevision ?? 0) + 1, directory = this.directory, project = this.projectId;
    this.commentsLoading = this.commentsIndex == null; if(this.commentsIndex == null)this.commentsError = '';
    try {
      const files = await this.request(`/api/plugins/git-changes/projects/${project}/review/comments/files?` + new URLSearchParams({ directory }));
      if (!Array.isArray(files)) throw new Error('Список файлов с замечаниями не подтверждён.');
      if (revision === this.commentsRevision && directory === this.directory && project === this.projectId) { this.commentsIndex = Object.fromEntries(files.map(file => [file.path, file]));this.commentsError=''; }
    } catch (error) { if (revision === this.commentsRevision) this.commentsError = error.message; }
    finally { if (revision === this.commentsRevision) this.commentsLoading = false; }
  }
  async loadFileComments(more = false) {
    const current = this.currentFile(); if (!current || more && (this.fileCommentsLoading || !this.fileComments?.nextBefore)) return;
    const revision = this.fileCommentsRevision = (this.fileCommentsRevision ?? 0) + 1, directory = this.directory, project = this.projectId, path = current.file.path;
    const before = more ? this.fileComments.nextBefore : null; this.fileCommentsLoading = true; this.fileCommentsError = '';
    try {
      const query = new URLSearchParams({ directory, path }); if (before != null) query.set('before', String(before));
      const page = await this.request(`/api/plugins/git-changes/projects/${project}/review/comments/file?` + query);
      if (!Array.isArray(page.items) || before != null && page.nextBefore != null && page.nextBefore >= before) throw new Error('Страница замечаний не подтверждена.');
      if (revision !== this.fileCommentsRevision || directory !== this.directory || project !== this.projectId || path !== this.currentFile()?.file.path) return;
      const items = [...new Map([...(this.fileComments?.items ?? []), ...page.items].map(item => [item.id, item])).values()].sort((a, b) => b.createdAt.localeCompare(a.createdAt));
      this.fileComments = { ...page, items, totalCount: Math.max(page.totalCount, items.length) };
      void this.checkLineRelevance();
    } catch (error) { if (revision === this.fileCommentsRevision) this.fileCommentsError = error.message; }
    finally { if (revision === this.fileCommentsRevision) this.fileCommentsLoading = false; }
  }
  async checkLineRelevance() {
    const revision = this.lineRelevanceRevision = (this.lineRelevanceRevision ?? 0) + 1, project = this.projectId, directory = this.directory;
    const path = this.currentFile()?.file.path, comments = this.fileComments?.items ?? [];
    this.lineRelevance = {}; this.lineRelevanceLoading = true; this.requestUpdate();
    try {
      const result = await checkCommentLines(comments, directory, id => this.request(`/api/plugins/git-changes/projects/${project}/review/comments/${id}`), request => this.request('line-sources', { method: 'POST', body: JSON.stringify(request) }));
      if (revision === this.lineRelevanceRevision && project === this.projectId && directory === this.directory && path === this.currentFile()?.file.path) this.lineRelevance = result;
    } finally { if (revision === this.lineRelevanceRevision) { this.lineRelevanceLoading = false; this.requestUpdate(); } }
  }
  openHistory(commentId = null) {
    const intent = { slot: 'worktree.tab', alias: 'comments', ...(commentId ? { query: { commentId } } : {}) };
    if (!navigateContribution(this, intent)) {
      this.navigationError = { commentId, message: 'Этот host не обработал переход к замечаниям. Черновик и исходные RequestId сохранены. Откройте вкладку «Замечания» через навигацию worktree или обновите совместимый host.' };
      this.requestUpdate(); return false;
    }
    // Handled means only that the host owns the outcome, including a visible refusal.
    // Never clear drafts/requests, assume success, install or enable a target here.
    this.navigationError = null; this.requestUpdate(); return true;
  }
  async copyFileName(file) { this.error='';this.notice='';try { await navigator.clipboard.writeText(file.path.split('/').at(-1)); this.notice = 'Имя файла скопировано.'; } catch { this.error = 'Не удалось скопировать имя файла.'; } }
  restoreNavigation() {
    try { const saved = JSON.parse(localStorage.getItem(this.navigationKey) ?? 'null'); this.mode = saved?.mode === 'list' ? 'list' : 'tree'; this.selected = saved?.selected ?? null; this.collapsed = new Set(Array.isArray(saved?.collapsed) ? saved.collapsed.filter(value => typeof value === 'string') : []); this.navWidth = Number.isFinite(saved?.width) ? Math.max(224, Math.min(720, saved.width)) : 352; }
    catch { this.mode = 'tree'; this.selected = null; this.collapsed = new Set(); this.navWidth = 352; }
    const sidebar = this.renderRoot.querySelector('.file-navigation'); if (sidebar) sidebar.style.width = '';
  }
  persistNavigation() { try { localStorage.setItem(this.navigationKey, JSON.stringify({ mode: this.mode, selected: this.selected, collapsed: [...this.collapsed], width: this.navWidth })); } catch { this.notice = 'Настройки просмотра не удалось сохранить; Git-действия не выполнялись.'; } }
  snapshot(comparison) { return comparison === 'Parent' ? this.parentState : comparison === 'Staged' ? this.state?.staged : this.state?.unstaged; }
  async loadParent() {
    const revision = ++this.parentRevision, directory = this.directory, project = this.projectId, epoch=this.refreshEpoch;
    this.parentLoading = !this.parentState && !this.parentError;
    try { const result = await this.request('snapshots?' + new URLSearchParams({ directory, part:'parent' })); if (revision === this.parentRevision && directory === this.directory && project === this.projectId && this.isConnected) { this.contextLimitReached=result.contextLimitReached;if(result.loaded){this.parentState = result.snapshot;this.parentObservedAt=result.observedAt;} this.parentError=result.error??result.storageError??'';this.parentLoading=!result.loaded&&!this.parentError;if(epoch===this.refreshEpoch&&!this.refreshPending){this.parentNextRefreshAt=result.nextRefreshAt;this.parentBackgroundPending=result.updating;} } }
    catch (error) { if (revision === this.parentRevision && directory === this.directory && project === this.projectId) {this.parentError = error.message;if(epoch===this.refreshEpoch){this.parentNextRefreshAt=null;this.parentBackgroundPending=false;}} }
    finally { if (revision === this.parentRevision && this.parentError) this.parentLoading = false; }
  }
  choose(comparison, file) { const changed = this.selected?.comparison !== comparison || this.selected?.id !== file.id; this.selected = { comparison, id: file.id, path: file.path }; this.persistNavigation(); if (changed) void this.updateComplete.then(() => { const body = this.renderRoot.querySelector('.viewer-body'); if (body) body.scrollTop = 0; }); }
  setMode(mode) { this.mode = mode; this.persistNavigation(); }
  toggleFolder(key) { const next = new Set(this.collapsed); next.has(key) ? next.delete(key) : next.add(key); this.collapsed = next; this.persistNavigation(); }
  currentFile() {
    if (this.selected) { const files = this.snapshot(this.selected.comparison)?.files; const file = files?.find(file => file.id === this.selected.id) ?? files?.find(file => file.path === this.selected.path); if (file) return { file, comparison: this.selected.comparison }; }
    for (const comparison of ['Staged', 'Unstaged', 'Parent']) { const file = this.snapshot(comparison)?.files[0]; if (file) return { file, comparison }; }
    return null;
  }
  firstUpdated() { this.resizeObserver = new ResizeObserver(entries => { if (matchMedia('(max-width:1000px)').matches) return; const width = entries[0]?.borderBoxSize?.[0]?.inlineSize; if (width && Math.abs(width - this.navWidth) > 1) { this.navWidth = width; this.renderRoot.querySelector('.separator')?.setAttribute('aria-valuenow', String(Math.round(width))); this.persistNavigation(); } }); }
  updated(changed) {
    super.updated(changed); const sidebar = this.renderRoot.querySelector('.file-navigation');
    const previousContext = changed.get('context');
    if (changed.has('context') && this.navigationError && (previousContext?.projectId !== this.projectId || previousContext?.directory !== this.directory)) {
      this.navigationError = null; this.requestUpdate();
    }
    if (sidebar && sidebar !== this.observedSidebar) { this.resizeObserver?.disconnect(); this.resizeObserver?.observe(sidebar); this.observedSidebar = sidebar; }
    const file = this.currentFile(), key = file ? JSON.stringify([this.projectId, this.directory, file.file.path]) : null;
    if (key !== this.commentFileKey) { this.commentFileKey = key; this.fileCommentsRevision = (this.fileCommentsRevision ?? 0) + 1; this.fileComments = null; this.fileCommentsError = ''; if (file) void this.loadFileComments(); }
    if (file && this.draft?.contextLines > 3 && this.draft.directory === this.directory && this.draft.comparison === file.comparison && this.draft.version?.id === file.file.version?.id &&
      !this.contextFor(file.file) && !this.contextBusy[this.contextKey(file.file)] && !this.contextErrors[this.contextKey(file.file)]) void this.loadContext(file.file, file.comparison, this.draft.contextLines, 'restore');
  }
  connectedCallback() { super.connectedCallback(); if(!this.backgroundPoll)this.backgroundPoll=setInterval(()=>{if(this.context?.active!==false)void this.load();},2500); }
  disconnectedCallback() { this.rangeGesture = null; this.rangePreview = null; super.disconnectedCallback(); this.resizeObserver?.disconnect(); queueMicrotask(()=>{if(!this.isConnected){clearInterval(this.backgroundPoll);this.backgroundPoll=null;this.revision++;this.parentRevision++;}}); }
  resizeFiles(width) { const workspace = this.renderRoot.querySelector('.workspace'), sidebar = this.renderRoot.querySelector('.file-navigation'); if (!workspace || !sidebar) return; this.navWidth = Math.max(224, Math.min(width, 720, workspace.clientWidth * .48)); sidebar.style.width = this.navWidth + 'px'; this.renderRoot.querySelector('.separator')?.setAttribute('aria-valuenow', String(Math.round(this.navWidth))); }
  resizeKey(event) { if (!['ArrowLeft', 'ArrowRight', 'Home', 'End'].includes(event.key)) return; event.preventDefault(); this.resizeFiles(event.key === 'Home' ? 224 : event.key === 'End' ? 720 : this.navWidth + (event.key === 'ArrowLeft' ? -24 : 24)); this.persistNavigation(); }
  startResize(event) { if (event.button !== 0) return; this.drag = { x: event.clientX, width: this.renderRoot.querySelector('.file-navigation').getBoundingClientRect().width }; event.currentTarget.setPointerCapture(event.pointerId); event.preventDefault(); }
  get reviewKey() { return `todograph:worktree-review-pending:v1:${this.projectId}`; }
  get draftKey() { return `todograph:plugin-line-draft:v1:${this.projectId}`; }
  saveDraft(draft) { this.draft = draft; try { if (draft) sessionStorage.setItem(this.draftKey, JSON.stringify(draft)); else sessionStorage.removeItem(this.draftKey); } catch { this.error = 'Черновик остаётся на экране, но не сохранён в хранилище вкладки.'; } }
  async load(event) {
    if(event?.type){void this.refreshSnapshots();return;}
    if (!this.directory) return;
    const revision = this.revision, directory = this.directory, project = this.projectId, epoch=this.refreshEpoch;
    if (this.address !== project+'\n'+directory) {
      this.address=project+'\n'+directory;this.state=null;this.parentState=null;this.parentError='';this.parentLoading=true;this.parentObservedAt=null;this.observedAt=null;this.nextRefreshAt=null;this.parentNextRefreshAt=null;this.backgroundPending=false;this.parentBackgroundPending=false;this.contextLimitReached=false;this.stale=true;this.error='';this.notice='';this.snapshotError='';this.filter='';this.draft=null;this.reviewPending=null;
      this.restoreNavigation();this.restoreViewed();this.commentsIndex=null;this.fileComments=null;this.contexts={};this.contextErrors={};
      try { const saved=JSON.parse(sessionStorage.getItem('todograph:changes-snapshot:v1:'+this.address)??'null');if(saved?.state?.staged&&saved?.state?.unstaged&&Number.isFinite(Date.parse(saved.observedAt))){this.state=saved.state;this.observedAt=saved.observedAt;}
        this.draft=JSON.parse(sessionStorage.getItem(this.draftKey)??'null');this.reviewPending=JSON.parse(sessionStorage.getItem(this.reviewKey)??'null');
      }catch{this.error='Не удалось прочитать сохранённый снимок или черновик. Исходные записи оставлены.';}
    }
    this.loading=!this.state&&!this.snapshotError&&!this.error;
    void this.loadParent();
    if(this.commentsIndex==null&&!this.commentsLoading)void this.loadCommentIndex();
    if(this.backgroundReading)return;
    this.backgroundReading=true;
    try {
      const result = await this.request('snapshots?' + new URLSearchParams({ directory, part:'local' }));
      if (revision === this.revision && directory === this.directory && project === this.projectId && this.isConnected) { this.contextLimitReached=result.contextLimitReached;if(result.loaded){this.state=result.snapshot;this.observedAt=result.observedAt;try{sessionStorage.setItem('todograph:changes-snapshot:v1:'+this.address,JSON.stringify({state:this.state,observedAt:this.observedAt}))}catch{/* Quota does not discard the displayed server snapshot. */}}this.stale=!!result.error||!result.loaded;this.snapshotError=result.error??result.storageError??'';if(epoch===this.refreshEpoch&&!this.refreshPending){this.nextRefreshAt=result.nextRefreshAt;this.backgroundPending=result.updating;}
        try{this.reviewPending = JSON.parse(sessionStorage.getItem(this.reviewKey) ?? 'null'); if (!this.draft) this.draft = JSON.parse(sessionStorage.getItem(this.draftKey) ?? 'null');}catch{this.error='Не удалось прочитать сохранённый черновик/RequestId. Исходная запись оставлена; не повторяйте действие с новым ID.';} }
    } catch (error) { if (revision === this.revision) { this.stale = true; this.snapshotError = error.message;if(epoch===this.refreshEpoch){this.nextRefreshAt=null;this.backgroundPending=false;} } } finally { this.backgroundReading=false;if (revision === this.revision) this.loading = !this.state&&!this.snapshotError&&!this.error; }
  }
  async refreshSnapshots(){
    if(this.refreshPending)return;this.refreshPending=true;this.refreshEpoch=(this.refreshEpoch??0)+1;
    const project=this.projectId,directory=this.directory,current=()=>this.isConnected&&project===this.projectId&&directory===this.directory;
    this.nextRefreshAt=null;this.parentNextRefreshAt=null;this.backgroundPending=true;this.parentBackgroundPending=true;this.notice='';void this.loadCommentIndex();
    try{const accepted=await Promise.all(['local','parent'].map(async part=>{
      try{const response=await this.request('snapshots/refresh',{method:'POST',body:JSON.stringify({directory,part})});if(!current())return;
        this.contextLimitReached=response.contextLimitReached;if(part==='local'){this.nextRefreshAt=response.nextRefreshAt;this.backgroundPending=response.updating;}else{this.parentNextRefreshAt=response.nextRefreshAt;this.parentBackgroundPending=response.updating;}return true;
      }catch(error){if(!current())return;if(part==='local'){this.snapshotError=error.message;this.stale=true;this.backgroundPending=false;}else{this.parentError=error.message;this.parentBackgroundPending=false;}}
    }));if(current()){this.notice=accepted.every(Boolean)?'Принудительное обновление запрошено. Результат и следующее время появятся после чтения.':'Не все запросы обновления подтверждены. Проверьте ошибки и повторите «Обновить».';await this.load();}}
    finally{this.refreshPending=false;}
  }
  freshness(label,observed,next,updating){return html`<span class="snapshot-freshness">${icon('schedule')}<span>${label}: ${observed?html`данные на <time data-observed datetime=${observed}>${new Date(observed).toLocaleString('ru-RU')}</time>`:'первый снимок ещё не получен'} · следующее обновление: ${next?html`<time data-next-refresh datetime=${next} title="Не раньше этого времени; очередь может задержать запуск">${new Date(next).toLocaleTimeString('ru-RU')}</time>`:updating?'после текущего чтения':'ожидается подтверждение'}</span></span>`;}
  fileActionContext(file,comparison){return {...this.context,file:{id:file.id,path:file.path,comparison,version:file.version}};}
  begin(file, comparison, side, number, text, extend = false) {
    const same = this.draft?.directory === this.directory && this.draft?.fileId === file.id && this.draft?.comparison === comparison && this.draft?.line.side === side && this.draft?.version?.id === file.version?.id;
    if (extend && !same) { this.error = 'Выберите диапазон на одной стороне того же файла и версии.'; return; }
    this.selectRange(file, comparison, side, extend ? this.draft.line.anchor ?? this.draft.line.number : number, number, extend);
  }
  selectRange(file, comparison, side, anchor, focus, extend = false) {
    if (this.stale || this.loading || this.contextStale(file) || this.commentBusy || this.reviewPending || comparison === 'Parent' && (this.parentLoading || this.parentError)) return;
    if (this.draft?.text?.trim() && !extend && !this.draft.reanchor) { this.error = 'Сохраните или отмените открытый черновик. Его текст и адрес сохранены.'; return; }
    const number = Math.min(anchor, focus), endNumber = Math.max(anchor, focus);
    if (endNumber - number >= 200) { this.error = 'Выберите не больше 200 последовательных строк.'; return; }
    const key = side === 'Old' ? 'old' : 'next', rows = this.rows(file).filter(row => row.kind !== 'hunk' && row[key] !== null && row[key] >= number && row[key] <= endNumber);
    if (rows.length !== endNumber - number + 1 || rows.some((row, index) => row[key] !== number + index)) { this.error = 'Диапазон пересекает скрытые строки между фрагментами Diff. Выберите последовательные показанные строки.'; return; }
    const text = rows.map(row => row.text).join('\n');
    if (rows.some(row => row.text.length > 8000) || text.length > 32000) { this.error = 'Цитата диапазона слишком велика. Выберите меньше строк.'; return; }
    this.error = ''; this.saveDraft({ directory: this.directory, fileId: file.id, path: file.path, comparison, version: file.version, contextLines: this.contextFor(file)?.contextLines ?? null,
       line: { side, number, ...(endNumber > number ? { endNumber } : {}), text, anchor }, text: extend || this.draft?.reanchor ? this.draft?.text ?? '' : '' });
    void this.updateComplete.then(() => { const editor = this.renderRoot.querySelector('.composer textarea'); editor?.scrollIntoView({ block: 'nearest' }); editor?.focus(); });
  }
  startLineRange(event, file, comparison, side, number) {
    this.suppressLineClick = false;
    if (event.button !== 0 || event.currentTarget.disabled) return;
    const same = this.draft?.directory === this.directory && this.draft?.fileId === file.id && this.draft?.comparison === comparison && this.draft?.line.side === side && this.draft?.version?.id === file.version?.id;
    if (this.draft?.text?.trim() && !this.draft.reanchor && !(event.shiftKey && same)) return;
    if (event.shiftKey && !same) return;
    this.rangeGesture = { file, comparison, side, anchor: event.shiftKey ? this.draft.line.anchor ?? this.draft.line.number : number, focus: number, extend: event.shiftKey, pointer: event.pointerId };
    event.currentTarget.setPointerCapture(event.pointerId);
  }
  moveLineRange(event) {
    const gesture = this.rangeGesture; if (!gesture || gesture.pointer !== event.pointerId) return;
    const button = this.renderRoot.elementFromPoint(event.clientX, event.clientY)?.closest('.line-comment-trigger');
    if (!button || button.disabled || button.dataset.side !== gesture.side) return;
    gesture.focus = Number(button.dataset.number);
    this.rangePreview = { fileId: gesture.file.id, comparison: gesture.comparison, side: gesture.side, number: Math.min(gesture.anchor, gesture.focus), endNumber: Math.max(gesture.anchor, gesture.focus) };
  }
  finishLineRange(event) {
    const gesture = this.rangeGesture; if (!gesture || gesture.pointer !== event.pointerId) return;
    this.rangeGesture = null; this.rangePreview = null; this.suppressLineClick = true;
    this.selectRange(gesture.file, gesture.comparison, gesture.side, gesture.anchor, gesture.focus, gesture.extend);
  }
  draftValid() {
    const draft = this.draft, group = this.snapshot(draft?.comparison);
    const file = group?.files.find(file => file.id === draft?.fileId);
    return !this.stale && !!draft && !this.loading && !this.contextStale(file ?? {}) && (draft.comparison !== 'Parent' || !this.parentLoading && !this.parentError && group?.state === 'Ready') && draft.directory === this.directory && file?.version?.id === draft.version?.id && file?.version?.kind === draft.version?.kind;
  }
  async saveComment(replay = false) {
    if (this.commentBusy || !replay && (!this.draftValid() || !this.draft.text.trim() || this.reviewPending)) return;
    const draft = this.draft;
    const pending = replay ? this.reviewPending : { kind: 'comment', request: { requestId: crypto.randomUUID(), directory: draft.directory, comparison: draft.comparison, fileId: draft.fileId,
       expectedVersion: draft.version, text: draft.text.trim(), ...(draft.contextLines != null ? { contextLines: draft.contextLines } : {}), line: { side: draft.line.side, number: draft.line.number, ...(draft.line.endNumber != null ? { endNumber: draft.line.endNumber } : {}) } } };
    if (pending?.kind !== 'comment') { this.error = 'Предыдущий запрос не является комментарием. Откройте историю и обработку замечаний.'; return; }
    const storageKey = this.reviewKey, projectId = this.projectId, draftKey = this.draftKey;
    try { sessionStorage.setItem(storageKey, JSON.stringify(pending)); } catch { this.error = 'RequestId не сохранён. Комментарий не отправлен.'; return; }
    this.reviewPending = pending; this.commentBusy = true; this.error = ''; this.commentError = '';
    try {
      const receipt = await this.request(`/api/plugins/git-changes/projects/${projectId}/review/comments`, { method: 'POST', body: JSON.stringify(pending.request) });
      const comment = receipt.comment;
      if (!comment?.id || comment.text !== pending.request.text || comment.target.fileId !== pending.request.fileId || comment.target.comparison !== pending.request.comparison ||
        comment.target.fileVersion.id !== pending.request.expectedVersion.id || comment.target.line?.side !== pending.request.line?.side || comment.target.line?.number !== pending.request.line?.number ||
        (comment.target.line?.endNumber ?? comment.target.line?.number) !== (pending.request.line?.endNumber ?? pending.request.line?.number)) throw new Error('Квитанция комментария не подтверждена.');
      sessionStorage.removeItem(storageKey);
      if (projectId === this.projectId) {
        const body = this.renderRoot.querySelector('.viewer-body'), scroll = body?.scrollTop;
        this.reviewPending = null;
        const clear = this.draft === draft && sameCommentRequest(draft, pending.request);
        if (clear) { sessionStorage.removeItem(draftKey); this.draft = null; }
        if (pending.request.directory === this.directory && this.currentFile()?.file.path === comment.target.path) {
          const items = this.fileComments?.items ?? [], exists = items.some(item => item.id === comment.id);
          this.fileComments = { items: [comment, ...items.filter(item => item.id !== comment.id)], totalCount: (this.fileComments?.totalCount ?? 0) + (exists ? 0 : 1), nextBefore: this.fileComments?.nextBefore ?? null };
          void this.checkLineRelevance();
        }
        this.notice = clear ? 'Замечание к строке сохранено. ИИ не запускался.' : 'Предыдущий вариант замечания сохранён. Текущий текст остался в черновике.';
        // Only owner comment data changed. The receipt updates this file and the
        // source refreshes on activation; a host epoch would reload every Git snapshot.
        void this.loadCommentIndex();
        if (body && scroll != null) void this.updateComplete.then(() => { if (body === this.renderRoot.querySelector('.viewer-body')) body.scrollTop = scroll; });
      }
    } catch (error) {
      if (!replay && [400,403,404,409].includes(error.status)) { sessionStorage.removeItem(storageKey); if (projectId === this.projectId) this.reviewPending = null; }
      if (projectId === this.projectId) this.commentError = this.error = error.message + (this.reviewPending ? ' Исход не подтверждён; повторяйте только исходный запрос.' : '');
    } finally { this.commentBusy = false; }
  }
  async move(file, comparison) {
    if (comparison !== 'Staged' && comparison !== 'Unstaged') return;
    if (this.stale || this.loading || this.contextStale(file)) return;
    if (this.draft?.text.trim()) { this.error = 'Сохраните или отмените комментарий до изменения index.'; return; }
    const directory = this.directory;
    const result = await this.mutate('index', { directory, expectedToken: this.state.token, action: comparison === 'Staged' ? 'unstage' : 'stage', fileId: file.id, expectedVersion: file.version });
    if(result)void this.refreshSnapshots();
    if (result && this.directory === directory) { const target = comparison === 'Staged' ? 'Unstaged' : 'Staged'; const moved = (target === 'Staged' ? this.state?.staged : this.state?.unstaged)?.files.find(candidate => candidate.path === file.path); this.choose(target, moved ?? file); }
  }
  rows(file) {
    const context = this.contextFor(file), patchText = context?.patch ?? file.patch;
    if (!patchText || file.kind !== 'Text') return [];
    const key = context ? file.version.id + ':context:' + context.contextLines : file.version?.id ?? patchText;
    if (this.patchCache.has(key)) return this.patchCache.get(key);
    try {
      const result = [];
      for (const patch of parsePatch(patchText)) {
        let previousOld = 0, previousNew = 0;
        for (const hunk of patch.hunks) {
        const oldGap = Math.max(0, hunk.oldStart - previousOld - 1), newGap = Math.max(0, hunk.newStart - previousNew - 1);
        if (oldGap > 0 && oldGap === newGap) result.push({ kind: 'note', old: null, next: null, text: `Скрыто строк: ${oldGap}`, hiddenCount: oldGap, contextOrigin: `${hunk.oldStart}:${hunk.newStart}` });
        result.push({ kind: 'hunk', text: `@@ −${hunk.oldStart},${hunk.oldLines} +${hunk.newStart},${hunk.newLines} @@` }); let old = hunk.oldStart, next = hunk.newStart;
        for (const line of hunk.lines) {
          const marker = line[0], text = line.slice(1);
          if (marker === '\\') { result.push({ kind: 'hunk', text: line, rowIdentity: `eof:${old}:${next}` }); continue; }
          result.push({ kind: marker === '+' ? 'added' : marker === '-' ? 'deleted' : 'context', marker, text, old: marker === '+' ? null : old++, next: marker === '-' ? null : next++ });
        }
        previousOld = hunk.oldStart + Math.max(0, hunk.oldLines - 1); previousNew = hunk.newStart + Math.max(0, hunk.newLines - 1);
      } }
      const syntax = taskDiffSyntax(file, result);
      if (this.patchCache.size > 1000) this.patchCache.clear(); this.patchCache.set(key, syntax.rows); return syntax.rows;
    } catch { return [{ kind: 'hunk', text: 'Не удалось разобрать Diff; комментарии к строкам недоступны.' }]; }
  }
  selectedLine(file, comparison) { return this.rangePreview?.fileId === file.id && this.rangePreview?.comparison === comparison ? this.rangePreview : this.draft?.directory === this.directory && this.draft?.fileId === file.id && this.draft?.comparison === comparison ? this.draft.line : null; }
  number(file, comparison, side, number, text) {
    const line = this.selectedLine(file, comparison);
    return number === null ? nothing : html`<button class="line-comment-trigger" data-side=${side} data-number=${number} aria-pressed=${!!line && line.side === side && number >= line.number && number <= (line.endNumber ?? line.number)} aria-label=${`Замечание к строке ${number} (${side === 'Old' ? 'Было' : 'Стало'}) файла ${file.path}`} title=${`Замечание · ${side === 'Old' ? 'Было' : 'Стало'} · строка ${number}. Shift+клик — диапазон`} ?disabled=${this.stale || this.loading || this.contextStale(file) || comparison === 'Parent' && (this.parentLoading || !!this.parentError) || this.commentBusy || !!this.reviewPending || file.version?.kind !== 'ContentFingerprint' || text.length > 8000}
      @pointerdown=${event => this.startLineRange(event, file, comparison, side, number)} @pointermove=${this.moveLineRange} @pointerup=${this.finishLineRange} @pointercancel=${() => { this.rangeGesture = null; this.rangePreview = null; }}
      @click=${event => { if (this.suppressLineClick && event.detail > 0) { this.suppressLineClick = false; return; } this.suppressLineClick = false; this.begin(file, comparison, side, number, text, event.shiftKey); }}>${icon('add_comment')}<span>${number}</span></button>`;
  }
  lineComposer() { const line = this.draft.line; return html`<form class="composer" aria-busy=${!!this.commentBusy} @submit=${event => { event.preventDefault(); void this.saveComment(); }}>
    <div class="composer-heading">${icon('add_comment')}<strong>${line.endNumber > line.number ? `Замечание к строкам ${line.number}–${line.endNumber}` : `Замечание к строке ${line.number}`}</strong><span class="line-side">${line.side === 'Old' ? 'Было' : 'Стало'}</span></div>
    <pre>${line.text}</pre><p class="hint range-help">Протяните по номерам строк или нажмите Shift+клик, чтобы выбрать диапазон.</p>
    <label>Текст замечания<textarea aria-label="Текст замечания worktree" placeholder="Что нужно исправить или уточнить?" maxlength="8000" rows="3" .value=${this.draft.text} @input=${event => this.saveDraft({ ...this.draft, text: event.target.value })} ?disabled=${this.commentBusy}></textarea></label>
    ${this.commentBusy ? html`<div class="preloader" role="status" aria-label="Сохраняем замечание">Проверяем сохранение замечания…</div>` : this.reviewPending ? html`<div class="comment-recovery"><p role="alert">Результат предыдущей отправки не подтверждён. Новая отправка и отмена временно недоступны.</p>${!sameCommentRequest(this.draft, this.reviewPending.request) ? html`<p>Проверим предыдущий вариант. Текущий текст останется в черновике.</p>` : nothing}<button type="button" @click=${() => this.saveComment(true)}>Проверить отправку комментария</button></div>` : this.commentError ? html`<p class="error" role="alert">${this.commentError}</p>` : nothing}
    ${!this.commentBusy && !this.loading && !this.parentLoading && !this.draftValid() ? html`<p class="error">Версия или адрес не подтверждены. Текст сохранён; перечитайте изменения и выберите строку заново.</p>` : nothing}
    <div class="actions"><button class="primary" ?disabled=${!this.draftValid() || !this.draft.text.trim() || this.commentBusy || !!this.reviewPending}>Сохранить замечание</button><button type="button" @click=${() => this.saveDraft(null)} ?disabled=${this.commentBusy || !!this.reviewPending}>Отмена</button></div></form>`; }
  inlineComment(comment, historical = false, reveal = false) {
    const relevance = comment.target.line ? this.lineRelevance?.[comment.id] ?? unknownLineRelevance() : null;
    return html`<article class="inline-comment" data-comment-id=${comment.id} aria-label=${`Замечание: ${lineLabel(comment.target.line)}`}>
    <header>${icon('comment')}<strong>Замечание</strong><span class="comment-anchor">${lineLabel(comment.target.line)}</span><span class="comment-state">${comment.resolved ? 'Закрыто' : 'Открыто'}</span>${historical ? html`<span class="comment-version">Исходная версия · ${comment.target.comparison}</span>` : nothing}</header>
    <p class="comment-text">${comment.text}</p>${historical && comment.target.line ? html`<details><summary>Исходные строки</summary><pre>${comment.target.line.text}</pre></details>` : nothing}
    ${relevance ? html`<span class=${'line-relevance ' + relevance.state.toLowerCase()} aria-busy=${!!this.lineRelevanceLoading} title=${relevance.reason}>${this.lineRelevanceLoading ? html`<span class="preloader" role="status" aria-label="Проверяем актуальность строки">Проверяем строку</span>` : html`${icon(relevance.state === 'Current' ? 'check_circle' : relevance.state === 'Outdated' ? 'history' : 'help_outline')}${relevance.label}${relevance.currentNumber && relevance.currentNumber !== comment.target.line.number ? ` · L${relevance.currentNumber}` : ''}`}</span>` : nothing}
    ${comment.latestReply ? html`<details ?open=${!comment.resolved}><summary>Ответ на замечание</summary>${comment.latestReply.reply ? markdown(comment.latestReply.reply) : html`<p class="comment-text">${comment.latestReply.error ?? 'Ответ ещё не получен.'}</p>`}</details>` : nothing}
    <div class="actions">${reveal ? html`<button type="button" @click=${() => this.revealComment(comment)}>Показать строку в Diff</button>` : nothing}<button type="button" @click=${() => this.openHistory(comment.id)}>${comment.latestReply?.reply ? 'Ответить / принять предложение' : 'История и обработка замечания'}</button></div>
    ${this.navigationError?.commentId === comment.id ? html`<p class="error" role="alert">${this.navigationError.message}</p>` : nothing}</article>`; }
  async revealComment(comment) {
    const current = this.currentFile(); if (!current || !currentComment(comment, current.file, current.comparison)) return;
    const line = comment.target.line, key = line?.side === 'Old' ? 'old' : 'next';
    let index = this.rows(current.file).findIndex(row => row.kind !== 'hunk' && row[key] === (line?.endNumber ?? line?.number));
    if (index < 0 && line) {
      const numbers = this.rows(current.file).filter(row => Number.isInteger(row[key])).map(row => row[key]);
      const distance = Math.max(...[line.number, line.endNumber ?? line.number].map(target => numbers.length ? Math.min(...numbers.map(number => Math.abs(number - target))) : target));
      const depth = Math.min(1_000_000, (this.contextFor(current.file)?.contextLines ?? 3) + distance);
      if (!await this.loadContext(current.file, current.comparison, depth, 'reveal')) return;
      if (this.currentFile()?.file.version?.id !== current.file.version?.id || this.currentFile()?.comparison !== current.comparison) return;
      index = this.rows(current.file).findIndex(row => row[key] === (line.endNumber ?? line.number));
    }
    if (index < 0) return; const rowKey = current.comparison + ':' + current.file.id;
    this.rowCounts[rowKey] = Math.max(this.rowCounts[rowKey] ?? 80, index + 1); this.requestUpdate();
    void this.updateComplete.then(() => this.renderRoot.querySelector(`[data-comment-id="${comment.id}"]`)?.scrollIntoView({ block: 'nearest' }));
  }
  stats(file) { const rows = this.rows(file); return { added: rows.filter(row => row.kind === 'added').length, deleted: rows.filter(row => row.kind === 'deleted').length }; }
  deltas(file) { const stats = this.stats(file); return file.kind === 'Text' && file.patch ? html`<span class="delta" aria-label=${`Добавлено ${stats.added}, удалено ${stats.deleted}`}><span class="plus">+${stats.added}</span><span class="minus">−${stats.deleted}</span></span>` : nothing; }
  visibleFiles(snapshot) { return (snapshot?.files ?? []).filter(file => file.path.toLocaleLowerCase().includes(this.filter.trim().toLocaleLowerCase()) && (this.statusFilter === 'all' || this.statusFilter === 'comments' && (this.commentsIndex == null || this.commentCount(file.path) > 0) || this.statusFilter === 'conflicts' && file.status === 'Conflicted' || this.statusFilter === 'text' && file.kind === 'Text')).slice().sort((a,b) => this.sort === 'changes' ? (this.stats(b).added + this.stats(b).deleted) - (this.stats(a).added + this.stats(a).deleted) || a.path.localeCompare(b.path,'ru') : a.path.localeCompare(b.path,'ru')); }
  entry(file, comparison, name) {
    const selected = this.currentFile(), active = selected?.comparison === comparison && selected.file.id === file.id;
    const extension = file.path.split('.').at(-1)?.toLowerCase(), symbol = ({ ts:'code',tsx:'code',js:'javascript',json:'data_object',cs:'code',md:'markdown',scss:'palette',css:'css',xml:'code_blocks' })[extension] ?? 'draft';
    const tail = name.length > 26 ? name.slice(-12) : name.lastIndexOf('.') > 0 ? name.slice(name.lastIndexOf('.')) : '', start = tail ? name.slice(0, -tail.length) : name;
    const status = ({Added:['add_box','Добавлен'],Deleted:['indeterminate_check_box','Удалён'],Modified:['edit_square','Изменён'],Renamed:['drive_file_rename_outline','Переименован'],Copied:['file_copy','Скопирован'],TypeChanged:['difference','Изменён тип'],Conflicted:['warning','Конфликт']})[file.status] ?? ['draft', file.status];
    return html`<article class=${'file-entry' + (active ? ' selected' : '')} aria-label=${`${comparison}: ${file.path}`}>
      ${comparison === 'Parent' ? html`<span class="read-only-file" aria-hidden="true"></span>` : html`<input class="stage-check" type="checkbox" aria-label=${comparison === 'Staged' ? 'Убрать из staged' : 'Добавить в staged'} title=${comparison === 'Staged' ? 'Убрать из staged' : 'Добавить в staged'} .checked=${comparison === 'Staged'} ?disabled=${this.stale || this.busy || !!this.pending || this.loading || this.contextStale(file) || !file.version || file.status === 'Conflicted'} @change=${event => { event.target.checked = comparison === 'Staged'; void this.move(file, comparison); }}>`}
      <button class="file-select" aria-label=${`Открыть ${comparison}: ${file.path}`} aria-pressed=${active} title=${file.path} @click=${() => this.choose(comparison, file)}>${icon(symbol, 'file-symbol file-type-' + (['ts','tsx','js','json','cs','md','scss','css','xml'].includes(extension) ? extension : 'other'))}<span class="file-name"><span class="name-start">${start}</span>${tail ? html`<span class="name-end">${tail}</span>` : nothing}</span>${this.deltas(file)}${this.commentCount(file.path) > 0 ? html`<span class="file-comments-badge" role="img" aria-label=${`Замечаний к файлу: ${this.commentCount(file.path)}, открыто: ${this.commentOpenCount(file.path)}`} title=${`Замечаний: ${this.commentCount(file.path)} · открыто: ${this.commentOpenCount(file.path)}`}>${icon('comment')}<span>${this.commentCount(file.path)}</span></span>` : nothing}<span class=${'viewed-indicator' + (this.isViewed(file, comparison) ? ' viewed' : '')} role="img" aria-label=${this.isViewed(file, comparison) ? 'Просмотрено' : 'Не просмотрено'} title=${this.isViewed(file, comparison) ? 'Эта версия просмотрена' : 'Не просмотрено'}>${icon(this.isViewed(file, comparison) ? 'task_alt' : 'radio_button_unchecked')}</span><span class=${'file-state status-' + file.status} role="img" aria-label=${status[1]} title=${status[1]}>${icon(status[0])}</span></button>
    </article>`;
  }
  tree(nodes, comparison) { return html`<ul class="tree">${nodes.map(node => node.file ? html`<li>${this.entry(node.file, comparison, node.name)}</li>` : html`<li><button class="folder-toggle" aria-expanded=${!folderCollapsed(node, comparison, this.collapsed)} aria-label=${node.path} @click=${() => { this.collapsed = toggleTreeFolder(node, comparison, this.collapsed); this.persistNavigation(); }} title=${node.path}>${icon(folderCollapsed(node, comparison, this.collapsed) ? 'chevron_right' : 'expand_more', 'disclosure')}${icon(folderCollapsed(node, comparison, this.collapsed) ? 'folder' : 'folder_open', 'folder-icon')}<span class="folder-name">${node.name}</span><span class="folder-count">${node.count}</span></button>${folderCollapsed(node, comparison, this.collapsed) ? nothing : this.tree(node.children, comparison)}</li>`)}</ul>`; }
  file(file, comparison) {
    const allRows = this.rows(file), rowKey = comparison + ':' + file.id;
    const context = this.contextFor(file), contextKey = this.contextKey(file), contextError = this.contextErrors[contextKey];
    const fileBlocked = this.stale || this.loading || this.contextStale(file) || comparison === 'Parent' && (this.parentLoading || !!this.parentError);
    const rows = allRows.slice(0, this.rowCounts[rowKey] ?? 80), draft = this.draft?.directory === this.directory && this.draft?.fileId === file.id && this.draft?.comparison === comparison;
    const selectedLine = this.selectedLine(file, comparison);
    const selectedRow = row => { const number = selectedLine?.side === 'Old' ? row.old : row.next; return !!selectedLine && row.kind !== 'hunk' && number !== null && number >= selectedLine.number && number <= (selectedLine.endNumber ?? selectedLine.number); };
    const draftRow = row => draft && row.kind !== 'hunk' && (this.draft.line.side === 'Old' ? row.old : row.next) === (this.draft.line.endNumber ?? this.draft.line.number);
    const comments = this.fileComments?.items ?? [];
    const commentRow = (comment, row) => row.kind !== 'hunk' && currentComment(comment, file, comparison) && !!comment.target.line &&
      (comment.target.line.side === 'Old' ? row.old : row.next) === (comment.target.line.endNumber ?? comment.target.line.number);
    const looseComments = comments.filter(comment => !rows.some(row => commentRow(comment, row)));
    const status = ({Added:'Добавлен',Deleted:'Удалён',Modified:'Изменён',Renamed:'Переименован',Copied:'Скопирован',TypeChanged:'Изменён тип',Conflicted:'Конфликт'})[file.status] ?? file.status;
    const hidden = !this.visibleFiles(this.snapshot(comparison)).some(candidate => candidate.id === file.id);
    return html`<article class="file-viewer" aria-label=${`Просмотр ${comparison}: ${file.path}`}>
      <div class="file-header"><div class="file-title"><div class="file-name-heading"><h3>${file.path.split('/').at(-1)}</h3><button class="copy-file-name" aria-label="Скопировать имя файла" title="Скопировать имя файла" @click=${() => this.copyFileName(file)}>${icon('content_copy')}</button></div><p class="path file-path" title=${this.directory + '/' + file.path}>${this.directory}/${file.path}</p></div>
       <div class="file-details"><button type="button" class=${'viewed-toggle' + (this.isViewed(file, comparison) ? ' viewed' : '')} role="checkbox" aria-label="Файл просмотрен" aria-checked=${this.isViewed(file, comparison)} title=${this.isViewed(file, comparison) ? 'Снять отметку просмотра этой версии' : 'Отметить эту версию просмотренной'} ?disabled=${fileBlocked || file.version?.kind !== 'ContentFingerprint'} @click=${() => this.toggleViewed(file, comparison, !this.isViewed(file, comparison))}>${icon(this.isViewed(file, comparison) ? 'task_alt' : 'radio_button_unchecked')}<span>${this.isViewed(file, comparison) ? 'Просмотрено' : 'Не просмотрено'}</span></button><span class="file-status">${status}</span>${this.deltas(file)}<button @click=${async () => { this.error='';this.notice='';try { await navigator.clipboard.writeText(file.patch ?? ''); this.notice = 'Diff скопирован.'; } catch { this.error = 'Не удалось скопировать Diff.'; } }} ?disabled=${!file.patch} title="Скопировать Diff">${icon('content_copy')}Скопировать Diff</button></div></div>
      <tg-contribution-slot slot-name="changes.file-actions" .context=${this.fileActionContext(file,comparison)}></tg-contribution-slot>
      ${draft&&this.draft.version?.id!==file.version?.id?html`<p class="hint">Версия файла обновилась в фоне. Исходная цитата и текст черновика сохранены; сохранение в другую версию автоматически не выполняется.</p><button ?disabled=${this.commentBusy||!!this.reviewPending} @click=${()=>this.saveDraft({...this.draft,reanchor:true})}>Выбрать новый диапазон, сохранив текст</button>`:nothing}
      ${this.draft?.reanchor?html`<p class="notice">Выберите диапазон в текущей версии. Текст замечания будет перенесён только после вашего выбора.</p>`:nothing}
      ${hidden ? html`<p class="hint selected-hidden">Выбранный файл скрыт фильтром; его версия и группа не менялись.</p>` : nothing}
      <div class="viewer-body" aria-busy=${!!this.contextBusy[contextKey]}>
      ${file.oldPath ? html`<p class="path">Раньше: ${file.oldPath}</p>` : nothing}
      ${file.message ? html`<p class="hint">${file.message}</p>` : nothing}
      ${this.contextBusy[contextKey] && ['restore','reveal'].includes(this.contextBusy[contextKey]) ? html`<div class="preloader" role="status" aria-label="Подгружаем контекст файла">Читаем строки выбранного замечания…</div>` : nothing}
      ${contextError && ['restore','reveal'].includes(contextError.origin) ? html`<p class="error" role="alert">${contextError.message}</p>` : nothing}
      ${rows.length ? html`<div class="code-scroll"><table aria-label=${`Строки изменений ${comparison} ${file.path}`}><colgroup><col class="number"><col class="number"><col class="marker"><col></colgroup><thead><tr><th>Было</th><th>Стало</th><th></th><th>Код</th></tr></thead><tbody>${repeat(rows, row => this.rowKey(row), row => row.kind === 'note' ? html`<tr class="context-gap"><td colspan="4">${this.contextControls(file, comparison, row.hiddenCount, row.contextOrigin)}</td></tr>` : row.kind === 'hunk' ? html`<tr class="hunk"><td colspan="4">${row.text}</td></tr>` : html`<tr data-code-row=${this.rowKey(row)} class=${row.kind + (selectedRow(row) ? ' comment-target' : '')}><td class="number">${this.number(file, comparison, 'Old', row.old, row.text)}</td><td class="number">${this.number(file, comparison, 'New', row.next, row.text)}</td><td>${row.marker}</td><td>${row.tokens ? row.tokens.map(token => html`<span class=${token.classes}>${token.text}</span>`) : row.text}</td></tr>${draftRow(row) ? html`<tr class="line-composer"><td colspan="4">${this.lineComposer()}</td></tr>` : nothing}${comments.some(comment => commentRow(comment, row)) ? html`<tr class="line-discussion"><td colspan="4">${repeat(comments.filter(comment => commentRow(comment, row)).slice().reverse(), comment => comment.id, comment => this.inlineComment(comment))}</td></tr>` : nothing}`)}</tbody></table></div>` : html`<p class="hint">${file.message ?? 'Текстовый Diff для этого файла недоступен.'}</p>`}
      ${allRows.length > rows.length ? html`<button @click=${() => { this.rowCounts[rowKey] = rows.length + 400; this.requestUpdate(); }}>Показать ещё 400 строк · ${comparison}</button>` : nothing}
      ${rows.length && file.kind === 'Text' && file.version?.kind === 'ContentFingerprint' && !['Added','Deleted'].includes(file.status) && !context?.complete ? this.contextControls(file, comparison) : nothing}
      ${context?.complete ? html`<p class="hint context-complete">Контекст файла полностью загружен.</p>` : nothing}
      ${draft && !rows.some(draftRow) ? this.lineComposer() : nothing}
      <section class="file-discussions" aria-label="Замечания в файле" aria-busy=${!!this.fileCommentsLoading}>
        ${this.fileComments?.totalCount > 0 ? html`<button class="refresh-file-comments" ?disabled=${this.fileCommentsLoading} @click=${() => this.loadFileComments()}>${icon('refresh')}Обновить замечания файла</button>` : nothing}
        ${this.fileCommentsLoading ? html`<div class="preloader" role="status" aria-label="Читаем замечания файла">Читаем замечания…</div>` : nothing}
        ${this.fileCommentsError ? html`<p class="error" role="alert">${this.fileCommentsError}</p><button @click=${() => this.loadFileComments()}>Перечитать замечания файла</button>` : nothing}
        ${looseComments.length ? html`<h4>Другие замечания к файлу</h4>${repeat(looseComments, comment => comment.id, comment => this.inlineComment(comment, !currentComment(comment, file, comparison), currentComment(comment, file, comparison) && !!comment.target.line))}` : nothing}
        ${this.fileComments?.nextBefore != null ? html`<button ?disabled=${this.fileCommentsLoading} @click=${() => this.loadFileComments(true)}>Ещё замечания · ${comments.length} из ${this.fileComments.totalCount}</button>` : nothing}
      </section>
      </div></article>`;
  }
  group(name, snapshot) {
    const files = this.visibleFiles(snapshot);
    const collapsed = this.collapsed.has(name + ':');
    const empty = name !== 'Parent' && snapshot?.state === 'Ready' && !snapshot.files.length && !this.loading;
    return html`<section class=${'group' + (empty ? ' empty-group' : '')} aria-busy=${name === 'Parent' ? this.parentLoading : this.loading} aria-label=${name === 'Parent' ? 'Относительно родителя' : name === 'Staged' ? 'Staged · В индексе' : 'Unstaged · В рабочем дереве'}><h2 class="group-title">${empty ? html`<div class="empty-group-label">${icon(name === 'Staged' ? 'check_box' : 'check_box_outline_blank', 'disclosure')}<span>${name}</span><span class="empty-group-caption">${name === 'Staged' ? 'Индекс' : 'Рабочие файлы'}</span><span class="badge">0</span></div>` : html`<button class="group-toggle" aria-expanded=${!collapsed} @click=${() => this.toggleFolder(name + ':')}>${icon(collapsed ? 'chevron_right' : 'expand_more', 'disclosure')}${name === 'Parent' ? 'Относительно родителя' : name} <span class="badge">${snapshot?.state === 'Ready' ? snapshot.files.length : '—'}</span></button>`}</h2>
      ${name === 'Parent' ? html`<p class="hint parent-summary">${this.parentState?.baseRef ? html`<code title=${this.parentState.baseRef}>${this.parentState.baseRef.replace(/^refs\/(heads|remotes)\//, '')}</code><br>База <code title=${this.parentState.baseCommit ?? ''}>${this.parentState.baseCommit?.slice(0, 8) ?? '—'}</code> · ${this.parentState.parentDetection === 'ReflogRebase' ? 'по rebase в reflog' : this.parentState.parentDetection === 'ReflogCreation' ? 'по созданию в reflog' : 'по графу коммитов'}` : 'Родительская ветка определяется по истории Git.'}</p>${this.parentLoading ? html`<div class="preloader" role="status" aria-label="Читаем изменения родительской ветки">Определяем базу и читаем изменения…</div>` : nothing}${this.parentError ? html`<p class="error" role="alert">${this.parentError}</p>` : nothing}${this.parentState?.parentCandidates?.length > 1 ? html`<details class="parent-candidates"><summary>Возможные родительские ветки</summary>${this.parentState.parentCandidates.map(reference => html`<p class="path">${reference}</p>`)}</details>` : nothing}` : nothing}
      ${snapshot && snapshot.state !== 'Ready' ? html`<p class="error">${snapshot.message ?? 'Diff недоступен; не считается пустым.'}</p>` : snapshot?.warning ? html`<p class="hint">${snapshot.warning}</p>` : nothing}
      ${collapsed ? nothing : this.mode === 'tree' ? this.tree(navigationTree(files), name) : repeat(files, file => address(name,file), file => this.entry(file,name,file.path))}
      ${snapshot?.state === 'Ready' && !files.length && !empty ? html`<p>${this.filter || this.statusFilter !== 'all' ? 'Нет файлов по фильтру.' : name === 'Parent' ? 'Нет изменений относительно родительской ветки.' : name === 'Staged' ? 'В индексе нет изменений.' : 'В рабочем дереве нет изменений.'}</p>` : nothing}
    </section>`;
  }
  render() { const selected = this.currentFile(); return html`<div class="changes-overview"><h2 title=${this.directory}>${icon('folder_copy')}Изменения в рабочей директории</h2><div class="counts"><span>Staged: ${this.state?.staged?.state === 'Ready' ? this.state.staged.files.length : '—'}</span><span>Unstaged: ${this.state?.unstaged?.state === 'Ready' ? this.state.unstaged.files.length : '—'}</span><button title=${this.parentState?.baseRef ?? 'Родительская ветка определяется по истории Git'} @click=${() => { const group = this.renderRoot.querySelector('.parent-summary')?.closest('.group'); group?.scrollIntoView({ block: 'nearest' }); group?.querySelector('.group-toggle')?.focus(); }}>Родительская ветка: ${this.parentLoading ? 'читается' : this.parentState?.state === 'Ready' ? this.parentState.files.length : 'не определена'}</button></div>${this.state?.head ? html`<span class="hint" title=${this.state.head}>HEAD: ${this.state.head.slice(0,8)}</span>` : nothing}<div class="actions"><button type="button" @click=${() => this.openHistory()}>История и обработка замечаний</button></div></div>
    <div class="background-toolbar"><div class="actions"><button ?disabled=${this.refreshPending} @click=${()=>this.refreshSnapshots()} title="Принудительно перечитать оба снимка и перенести следующие фоновые запуски">${icon('refresh')}${this.refreshPending?'Запрашиваем…':'Обновить'}</button><tg-contribution-slot slot-name="changes.toolbar" .context=${this.context}></tg-contribution-slot></div><div class="snapshot-times hint">${this.freshness('Staged / Unstaged',this.observedAt,this.nextRefreshAt,this.backgroundPending)}${this.freshness('Родитель',this.parentObservedAt,this.parentNextRefreshAt,this.parentBackgroundPending)}</div>${this.contextLimitReached||[this.snapshotError,this.parentError].some(error=>error?.includes('лимит 64'))?html`<tg-background-watches plugin-id="git-changes" .context=${this.context}></tg-background-watches>`:nothing}</div>
    ${this.navigationError && this.navigationError.commentId === null ? html`<p class="error" role="alert">${this.navigationError.message}</p>` : nothing}
    ${this.loading ? html`<div class="preloader" role="status" aria-label="Читаем Staged и Unstaged">Читаем группы изменений…</div>` : nothing}${this.stale ? html`<p class="hint">Состояние не подтверждено. Предыдущие данные не считаются актуальными, изменение index заблокировано.</p>` : nothing}${this.snapshotError?html`<p class="error" role="alert">${this.snapshotError} Повторить можно кнопкой «Обновить».</p>`:nothing}${this.messages()}
    ${this.draft && (this.draft.directory !== this.directory || this.draft.fileId !== selected?.file.id || this.draft.comparison !== selected?.comparison) ? html`<section class="composer outside-draft"><p>Сохранён черновик: ${this.draft.path} · ${this.draft.comparison}, строка ${this.draft.line.number}</p><pre>${this.draft.text}</pre><div class="actions">${this.draft.directory === this.directory ? html`<button @click=${() => this.choose(this.draft.comparison,{id:this.draft.fileId,path:this.draft.path})}>Вернуться к черновику</button>` : nothing}<button @click=${() => this.saveDraft(null)} ?disabled=${this.commentBusy || !!this.reviewPending}>Отменить черновик</button></div></section>` : nothing}
    ${this.reviewPending && !(this.draft?.directory === this.directory && this.draft?.fileId === selected?.file.id && this.draft?.comparison === selected?.comparison) ? html`${this.commentBusy ? html`<div class="preloader" role="status" aria-label="Сохраняем замечание">Проверяем сохранение замечания…</div>` : html`<p class="error">Есть неподтверждённая отправка замечания. Проверьте её результат.</p><button @click=${() => this.saveComment(true)}>Проверить отправку комментария</button>`}` : nothing}
    <div class="workspace" style=${`--files-width:${this.navWidth}px`}><aside class="file-navigation" aria-label="Файлы изменений"><div class="file-tools"><div class="search">${icon('search')}<input type="search" aria-label="Фильтр файлов" placeholder="Поиск по файлам" .value=${this.filter} @input=${event => this.filter = event.target.value}></div><div class="navigation-controls"><div class="view-switch" role="group" aria-label="Вид списка файлов"><button aria-pressed=${this.mode === 'tree'} @click=${() => this.setMode('tree')}>${icon('account_tree')}Дерево</button><button aria-pressed=${this.mode === 'list'} @click=${() => this.setMode('list')}>${icon('view_list')}Список</button></div><select aria-label="Сортировка файлов" .value=${this.sort} @change=${event => this.sort=event.target.value}><option value="path">По пути</option><option value="changes">По изменениям</option></select><select aria-label="Тип файлов" .value=${this.statusFilter} @change=${event => this.statusFilter=event.target.value}><option value="all">Все файлы</option><option value="text">Текстовые</option><option value="conflicts">Конфликты</option><option value="comments" ?disabled=${this.commentsIndex == null || this.commentsLoading || !!this.commentsError}>Файлы с комментариями</option></select></div><div class="comments-index-status" aria-busy=${!!this.commentsLoading}>${this.commentsLoading ? html`<div class="preloader" role="status" aria-label="Читаем файлы с комментариями">Читаем отметки замечаний…</div>` : nothing}${this.commentsError ? html`<p class="error" role="alert">Не удалось подтвердить список замечаний. Фильтр временно недоступен.</p><button @click=${this.loadCommentIndex}>Перечитать отметки замечаний</button>` : nothing}</div></div><div class="file-scroll">${this.group('Staged', this.state?.staged)}${this.group('Unstaged', this.state?.unstaged)}${this.group('Parent', this.parentState)}</div></aside>
    <div class="separator" tabindex="0" role="separator" aria-label="Ширина списка файлов" aria-orientation="vertical" aria-valuemin="224" aria-valuemax="720" aria-valuenow=${Math.round(this.navWidth)} @keydown=${this.resizeKey} @pointerdown=${this.startResize} @pointermove=${event => { if(this.drag) this.resizeFiles(this.drag.width+event.clientX-this.drag.x); }} @pointerup=${() => { this.drag=null; this.persistNavigation(); }} @pointercancel=${() => { this.drag=null; this.persistNavigation(); }} @lostpointercapture=${() => this.drag=null}></div>
    ${selected ? this.file(selected.file,selected.comparison) : html`<section class="file-viewer" aria-busy=${this.loading || this.parentLoading}><div class="empty-view">${this.loading || this.parentLoading ? html`<div class="preloader" role="status" aria-label="Загружаем изменения">Загружаем изменения…</div>` : html`<h3>${this.stale ? 'Состояние не подтверждено' : 'Нет выбранного файла'}</h3><p>Выберите файл слева. Staged и Unstaged показаны одновременно.</p>`}</div></section>`}</div>`; }
}
customElements.define('tg-git-changes', Changes);
