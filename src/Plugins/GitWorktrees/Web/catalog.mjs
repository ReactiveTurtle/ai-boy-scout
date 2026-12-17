import { PluginWidget, html, nothing, icon } from '../../UI/sdk.mjs';
import { css, unsafeCSS } from 'lit';
import { repeat } from 'lit/directives/repeat.js';
import '../../UI/contribution-slot.mjs';
import '../../UI/contribution-boundary.mjs';
import '../../UI/background-watches.mjs';
import { rows, selection, samePath, pathKey, worktreeName, stateChoices, typeChoices, sortChoices } from './catalog-model.mjs';
import { PinnedItems } from '../../../ui/pinned-items.ts';
import styles from './catalog.scss';
import { observeQueue, refreshQueue } from './removal-queue.mjs';
import { formatSize, sizeFor } from './size-model.mjs';
import { sizeAlertMessage } from './size-alert.mjs';
import { catalogErrorReason } from './catalog-error.mjs';
import { refreshInterval } from './refresh-interval.mjs';
import { withArchives, archiveHint, archivePresentation, archiveResultsChanged } from './archive-model.mjs';
import { registerTooltip, uiButton } from 'todograph:ui/sdk.mjs';

registerTooltip();
const pageSize = 10;
const searchKey = value => value.trim().toLocaleLowerCase('ru');

class WorktreeCatalog extends PluginWidget {
  static properties = { ...PluginWidget.properties, visibleLimit:{state:true},inventory:{state:true},selected:{state:true},observedAt:{state:true},nextRefreshAt:{state:true},refreshPending:{state:true},contextLimitReached:{state:true},fromCache:{state:true},filters:{state:true},loaded:{state:true},removing:{state:true},removalDetails:{state:true},readError:{state:true},queueReadError:{state:true},queueRetrying:{state:true},queueItems:{state:true},sizes:{state:true},sizeError:{state:true},sizeRefreshPending:{state:true},sizeLimitReached:{state:true},activeSizePath:{state:true},sizeRefreshing:{state:true},sizeRefreshErrors:{state:true},expandedRows:{state:true},pinState:{state:true},pinMessage:{state:true} };
  static styles=[PluginWidget.styles,css`${unsafeCSS(styles)}`];
  constructor(){super();this.pluginId='git-worktrees';this.visibleLimit=pageSize;this.inventory=null;this.selected=selection(null);this.loaded=false;this.filters=false;this.removing=new Set();this.removalDetails=new Set();this.expandedRows=new Set();this.observeActivity=e=>{if(e.detail?.action!=='remove-worktree')return;const path=e.composedPath().find(n=>n?.dataset?.tree)?.dataset.tree;if(!path)return;for(const [field,active] of [['removing',!!e.detail.busy],['removalDetails',!!e.detail.needsRowSpace]]){if(this[field].has(path)===active)continue;const next=new Set(this[field]);if(active)next.add(path);else next.delete(path);this[field]=next;}};}
  connectedCallback(){super.connectedCallback();this.pins?.connect();this.pins?.refresh();this.addEventListener('pluginchange',this.changedRead??=event=>{if(event.detail==='archive-state')void this.refreshArchiveInventory();else void this.load(event.detail!=='worktree-access')});this.addEventListener('pluginactivity',this.observeActivity);this.watchQueue();this.startPoll();}
  willUpdate(changed){if(changed.has('context')){const before=changed.get('context');if((before?.projectId??'')!==this.projectId||!samePath(before?.repositoryPath,this.context.repositoryPath))this.visibleLimit=pageSize;if(before?.projectId!==this.projectId||before?.repositoryPath!==this.context.repositoryPath){this.expandedRows=new Set();this.removalDetails=new Set();this.activeSizePath=null;}}}
  startPoll(){if(!this.poll)this.poll=setInterval(()=>{void this.load();void this.loadSizes();},2500);}
  disconnectedCallback(){super.disconnectedCallback();queueMicrotask(()=>{if(!this.isConnected){this.pins?.dispose();clearInterval(this.poll);this.poll=null;this.removeEventListener('pluginactivity',this.observeActivity);this.unsubscribeQueue?.();this.unsubscribeQueue=null;this.queueAddress=null;this.address=null;}});}
  updated(changed){if(changed.has('context')){this.watchQueue();const address=this.projectId;if(address!==this.address){this.address=address;this.inventory=null;this.observedAt=null;this.nextRefreshAt=null;this.readError='';this.notice='';this.loaded=false;this.preparePins();this.restore();this.watchPins();void this.load();}if(this.inventory&&this.context.repositoryPath&&!samePath(this.context.repositoryPath,this.inventory.repositoryPath)){this.inventory=null;this.observedAt=null;this.nextRefreshAt=null;this.loaded=false;this.fromCache=false;void this.load();}const sizeAddress=this.projectId+'\n'+(this.context.repositoryPath??'');if(this.sizeAddress!==sizeAddress){this.sizeAddress=sizeAddress;this.sizeSequence=(this.sizeSequence??0)+1;this.sizes=null;this.sizeError='';this.sizeReading=false;this.sizeRefreshPending=false;this.sizeLimitReached=false;void this.loadSizes();}}}
  watchQueue(){if(this.queueAddress===this.projectId)return;this.unsubscribeQueue?.();this.queueAddress=this.projectId;this.queueReadError='';this.queueItems=null;if(!this.projectId)return;const project=this.projectId;this.unsubscribeQueue=observeQueue(project,observer=>{if(this.isConnected&&this.projectId===project){const before=this.queueItems;this.queueReadError=observer.error;this.queueItems=observer.items;if(archiveResultsChanged(before,this.queueItems))void this.refreshArchiveInventory();}});}
  async refreshArchiveInventory(){if(this.archiveRefreshing)return;this.archiveRefreshing=true;const project=this.projectId;try{await this.request('catalog/refresh',{method:'POST'});if(project===this.projectId)await this.load();}catch(error){if(project===this.projectId)this.readError=error.message;}finally{this.archiveRefreshing=false;}}
  async retryQueue(){if(this.queueRetrying)return;this.queueRetrying=true;try{await refreshQueue(this.projectId);}finally{this.queueRetrying=false;}}
  get selectionKey(){return `todograph.worktree-selection.v1.${encodeURIComponent(this.projectId)}`;}
  get snapshotKey(){return `todograph.worktree-catalog.v2.${encodeURIComponent(this.projectId)}`;}
  preparePins(){this.pins?.dispose();this.pinMessage='';this.pinState={pinned:new Set(),loaded:false,error:null};this.pins=new PinnedItems(`git-worktrees:${this.projectId}`,()=>{this.pinState=this.pins.snapshot;});this.pins.connect();}
  watchPins(){this.pins?.watch((this.inventory?.worktrees??[]).map(tree=>pathKey(tree.path)));}
  async togglePin(tree){this.pinMessage='';if(!this.pins?.set(pathKey(tree.path),!tree.pinned))return;this.pinMessage=tree.pinned?'Закрепление worktree снято.':'Worktree закреплена вверху списка.';await this.updateComplete;[...this.renderRoot.querySelectorAll('[data-tree]')].find(row=>samePath(row.dataset.tree,tree.path))?.querySelector('.pin-action')?.focus({preventScroll:true});}
  restore(){try{this.selected=selection(JSON.parse(localStorage.getItem(this.selectionKey)??'null'));const saved=JSON.parse(localStorage.getItem(this.snapshotKey)??localStorage.getItem(`todograph.worktree-snapshot.v1.${encodeURIComponent(this.projectId)}`)??'null');const inventory=saved?.snapshot??saved?.inventory;if(Array.isArray(inventory?.worktrees)&&inventory.worktrees.every(t=>typeof t.path==='string'&&typeof t.exists==='boolean')&&Number.isFinite(Date.parse(saved?.observedAt??inventory.observedAt))){this.inventory=inventory;this.observedAt=saved.observedAt??inventory.observedAt;this.fromCache=true;this.loaded=true;}}catch{this.selected=selection(null);}}
  select(change){
    const before=this.selected,next=selection({...before,...change});
    if(searchKey(before.search)!==searchKey(next.search)||before.type!==next.type||before.sort!==next.sort||before.states.join()!==next.states.join())this.visibleLimit=pageSize;
    this.selected=next;try{localStorage.setItem(this.selectionKey,JSON.stringify(this.selected))}catch{/* In-memory filters remain usable. */}
  }
  async showMore(matchedCount){
    const limit=this.visibleLimit;
    if(limit>=matchedCount)return;
    const list=this.renderRoot.querySelector('.worktree-list');
    const mounted=new Set(list.children);
    const nextLimit=this.visibleLimit=Math.min(limit+pageSize,matchedCount);
    await this.updateComplete;
    if(this.isConnected&&list.isConnected&&this.visibleLimit===nextLimit)[...list.children].find(row=>!mounted.has(row))?.focus();
  }
  async load(force=false){if(!this.projectId||!force&&this.reading||force&&this.refreshPending)return;if(force)void this.loadSizes(true);this.reading=true;const project=this.projectId,sequence=this.readSequence=(this.readSequence??0)+1;if(force){this.refreshPending=true;this.nextRefreshAt=null;this.notice='';}this.requestUpdate();
    try{const response=await this.request(force?'catalog/refresh':'catalog',force?{method:'POST'}:{});if(!this.isConnected||project!==this.projectId||sequence!==this.readSequence)return;
      this.activeGitPath=response.activePath??null;
      if(refreshInterval(response.intervalSeconds))this.catalogIntervalSeconds=response.intervalSeconds;
      this.readError=response.error??response.storageError??'';this.contextLimitReached=response.contextLimitReached;if(response.loaded&&(!this.context.repositoryPath||samePath(this.context.repositoryPath,response.snapshot.repositoryPath))){this.inventory=response.snapshot;this.observedAt=response.observedAt;this.fromCache=false;this.loaded=true;this.watchPins();try{localStorage.setItem(this.snapshotKey,JSON.stringify({snapshot:this.inventory,observedAt:this.observedAt}))}catch{/* A quota does not discard the displayed server snapshot. */}}this.backgroundPending=response.updating;this.nextRefreshAt=response.nextRefreshAt;if(force)this.notice='Принудительное обновление запрошено.';
    }catch(error){if(project===this.projectId&&sequence===this.readSequence){this.readError=error.message;this.nextRefreshAt=null;this.backgroundPending=false;this.activeGitPath=null;}}finally{if(sequence===this.readSequence)this.reading=false;if(force)this.refreshPending=false;this.requestUpdate();}}
  async loadSizes(force=false){
    if(!this.projectId||!force&&this.sizeReading||force&&this.sizeRefreshPending)return;this.sizeReading=true;if(force)this.sizeRefreshPending=true;
    const project=this.projectId,address=this.sizeAddress,sequence=this.sizeSequence=(this.sizeSequence??0)+1;
    try{const response=await this.request(force?'sizes/refresh':'sizes',force?{method:'POST'}:{});
      if(!this.isConnected||project!==this.projectId||address!==this.sizeAddress||sequence!==this.sizeSequence)return;
      this.sizeError=response.error??response.storageError??'';this.sizeIntervalSeconds=response.intervalSeconds;this.sizeLimitReached=response.contextLimitReached;this.activeSizePath=response.activePath??null;
      if(response.loaded&&(!this.context.repositoryPath||samePath(this.context.repositoryPath,response.snapshot.repositoryPath)))this.sizes=response.snapshot;
    }catch(error){if(project===this.projectId&&address===this.sizeAddress&&sequence===this.sizeSequence){this.sizeError=error.message;this.activeSizePath=null;}}
    finally{if(sequence===this.sizeSequence){this.sizeReading=false;this.sizeRefreshPending=false;}}
  }
  async refreshSize(tree){
    const key=this.sizeAddress+'\n'+pathKey(tree.path),row=sizeFor(this.sizes,tree.path);
    if(tree.available===false||tree.exists===false||tree.prunable||row?.pending||this.sizeRefreshing?.has(key))return;
    const project=this.projectId,address=this.sizeAddress;
    const current=()=>this.isConnected&&this.projectId===project&&this.sizeAddress===address;
    this.sizeRefreshing=new Set(this.sizeRefreshing??[]).add(key);const errors=new Map(this.sizeRefreshErrors??[]);errors.delete(key);this.sizeRefreshErrors=errors;
    try{
      await this.request('sizes/refresh?'+new URLSearchParams({directory:tree.path}),{method:'POST',signal:AbortSignal.timeout(15000)});
      if(current())await this.loadSizes(); // Read the latest projection; never apply a delayed POST snapshot.
    }catch(error){if(current()){const next=new Map(this.sizeRefreshErrors??[]);next.set(key,error.name==='TimeoutError'?'Подтверждение запроса не получено за 15 секунд. Проверьте состояние замера; повтор не отправлен автоматически.':error.message);this.sizeRefreshErrors=next;}}
    finally{const next=new Set(this.sizeRefreshing??[]);next.delete(key);this.sizeRefreshing=next;}
  }
  renderGitProgress(tree){
    const active=tree.gitPending&&this.activeGitPath&&samePath(this.activeGitPath,tree.path);
    if(tree.gitPending===undefined)return nothing;
    return html`<span class="worktree-git-progress" role="group" aria-label="Проверка Git" aria-busy=${!!active}>
      ${active?html`<span class="status-badge">${tree.summary?.state!=='Ready'?html`<span class="size-spinner" role="status" aria-label="Проверяем Git этой копии"></span>`:icon('sync')}Git: проверяем</span>`:tree.gitPending?html`<span class="status-badge">${icon('schedule')}Git: в очереди</span>`:nothing}
      ${tree.gitError?html`<span class="status-badge attention" title=${tree.gitError}>${icon('warning')}Git не обновлён</span><span class="hint">${tree.gitError}</span>`:nothing}
      ${tree.summary?.state==='Ready'?html`<time class="hint" datetime=${tree.summary.observedAt}>Git проверен: ${new Date(tree.summary.observedAt).toLocaleString('ru-RU')}</time>`:nothing}
    </span>`;
  }
  renderSize(tree){
    const row=sizeFor(this.sizes,tree.path),label=formatSize(row?.bytes),key=this.sizeAddress+'\n'+pathKey(tree.path);
    const available=tree.available!==false&&tree.exists!==false&&!tree.prunable,active=available&&this.activeSizePath&&samePath(this.activeSizePath,tree.path);
    const sending=this.sizeRefreshing?.has(key),pending=available&&row?.pending,error=this.sizeRefreshErrors?.get(key)??(available?row?.error:null);
    const details='Сумма размеров файлов, включая игнорируемые. Без .git, вложенных зарегистрированных worktree и перехода по ссылкам; не физический объём на диске.';
    const reason=!available?'Восстановите доступ к пути и нажмите «Обновить» над списком.':sending?'Запрос обновления размера отправляется.':active?'Размер этой папки сейчас измеряется.':pending?'Размер этой папки уже в очереди.':'Пересчитать размер только этого worktree.';
    return html`<span class=${'status-badge size-tag'+(!available||error?' attention':'')} role="group" aria-label=${'Размер worktree '+worktreeName(tree.path)} aria-busy=${!!active||!!sending}>
      <span class="size-tag-copy"><span class="worktree-size" title=${details}>${!label&&active?html`<span class="size-spinner" role="status" aria-label="Подсчёт размера worktree"></span>`:icon(available?'hard_drive':'folder_off')}${!available?'Размер недоступен':label?'Размер: '+label:active?'Размер: считаем':pending||!this.sizes?'Размер: в очереди':'Размер: не измерен'}</span>
      ${!available&&label?html`<span>Последний замер: ${label}</span>`:nothing}
      ${row?.observedAt&&label?html`<time datetime=${row.observedAt} title="Последний успешный замер размера">Замер: ${new Date(row.observedAt).toLocaleString('ru-RU',{day:'2-digit',month:'2-digit',year:'numeric',hour:'2-digit',minute:'2-digit'})}</time>`:nothing}
      ${label&&available&&(active||pending||sending)?html`<span>${sending?'Запрашиваем':active?'Считаем':'В очереди'}</span>`:nothing}
      <button class="size-retry" title=${reason} aria-label=${'Обновить размер worktree '+worktreeName(tree.path)} ?disabled=${!available||sending||active||pending} @click=${()=>this.refreshSize(tree)}>${icon('refresh')}Обновить</button></span>
      ${error?html`<span class="size-warning">${icon('warning')}${label?'Размер не обновлён. ':''}${error}</span>`:nothing}
    </span>`;
  }
  rowContext(tree){return {...this.context,directory:tree.path,worktreeObservedAt:this.observedAt,tree:{path:tree.path,branch:tree.branch,head:tree.head,main:tree.isMainWorktree,available:tree.available,exists:tree.exists,locked:tree.locked,missingConfirmed:tree.missingConfirmed===true,savedArchives:tree.savedArchives??[]}};}
  async copy(text){this.error='';this.notice='';try{await navigator.clipboard.writeText(text??'');this.notice='Скопировано.'}catch{this.error='Не удалось скопировать. Разрешите доступ к буферу обмена.'}}
  async folder(tree){this.error='';this.notice='';try{await this.request('open-folder',{method:'POST',body:JSON.stringify({directory:tree.path})});this.notice='Запрос открытия папки отправлен.'}catch(e){this.error=e.message;}}
  toggleInformation(path){const next=new Set(this.expandedRows);if(next.has(path))next.delete(path);else next.add(path);this.expandedRows=next;}
  renderArchiveRow(t){const file=t.archive,view=archivePresentation(file);return html`<article class="worktree-card archived-card" tabindex="-1" data-archive-id=${file.id} aria-label=${'Архив worktree '+t.branchLabel+' '+t.path}>
    <span class="branch-icon">${icon('folder_copy')}</span><div class="row-summary"><h3 class="branch-value"><span class="worktree-name">${worktreeName(t.path)}</span> <span class="branch-name">(${icon('account_tree')} ${t.branchLabel})</span></h3>
      <div class="row-tags"><tg-tooltip .message=${view.message}><span class=${'status-badge archive-badge '+view.tone}>${icon(view.icon)}${view.label}</span></tg-tooltip>${view.hasFile&&file.bytes!=null?html`<span class="status-badge">ZIP: ${formatSize(file.bytes)}</span>`:nothing}${view.hasFile?html`<tg-tooltip .message=${archiveHint(file)}><span class="status-badge">${icon('schedule')}${file.availability?.state==='Present'&&['Scheduled','Ready','Deleting'].includes(file.retention?.state)?'Автоудаление после':'Срок хранения до'} <time datetime=${file.keepUntil}>${new Date(file.keepUntil).toLocaleDateString('ru-RU')}</time></span></tg-tooltip>`:nothing}</div></div>
    <div class="row-footer archive-row-body"><p class="hint path">Прежний путь: ${t.path}</p>
      ${file.retention?.state==='Protected'||file.retention?.deliveryError?html`<p class="hint">${file.retention.message}${file.retention.deliveryError?' '+file.retention.deliveryError:''}</p>`:nothing}
      <tg-worktree-archive-actions .context=${{...this.context,directory:t.path,removalId:file.removalId,archiveId:file.id,worktreeExists:false,worktreeObservedAt:this.observedAt}}></tg-worktree-archive-actions>
    </div></article>`;}
  renderRow(t){const needsDecision=(this.queueItems??[]).some(job=>samePath(job.directory,t.path)&&['AwaitingDecision','AwaitingDelivery','Deferred','Unknown'].includes(job.state)),expanded=this.expandedRows.has(t.path),key=encodeURIComponent(t.path),context=this.rowContext(t);return html`<article class="worktree-card" tabindex="-1" data-tree=${t.path} aria-label=${'Worktree '+t.branchLabel+' '+t.path}>
    <span class="branch-icon">${icon('folder_copy')}</span>
    <div class="row-summary"><h3 class="branch-value"><button type="button" class="copy-value pin-action" aria-pressed=${t.pinned} aria-label=${(t.pinned?'Открепить worktree ':'Закрепить worktree ')+t.branchLabel} title=${t.pinned?'Открепить':'Закрепить'} ?disabled=${!this.pinState?.loaded} @click=${()=>this.togglePin(t)}>${icon('push_pin')}</button><span class="worktree-name">${worktreeName(t.path)}</span> <span class="branch-name">(${icon('account_tree')} ${t.branchLabel}${t.branch?html`<button type="button" class="copy-value branch-copy" aria-label=${'Копировать ветку '+t.branch} title="Копировать ветку" @click=${()=>this.copy(t.branch)}>${icon('content_copy')}</button>`:nothing})</span>${t.changedFiles?html` <tg-tooltip class="changed-files-tooltip" .message=${t.changedFiles.description}><span class="status-badge attention changed-files-chip" aria-label=${t.changedFiles.description}>${icon('edit_note')}${t.changedFiles.label}</span></tg-tooltip>`:nothing}</h3>
    <div class="row-tags" role="group" aria-label=${'Статусы worktree '+t.branchLabel}>${t.isMainWorktree?html`<span class="status-badge main-badge">Основная</span>`:nothing}${t.badges.map(b=>html`<span class=${'status-badge '+b.tone} title=${b.title}>${b.label}</span>`)}${this.renderGitProgress(t)}${t.savedArchives?.length?html`<span class="status-badge">${icon('inventory_2')}Архив сохранён</span>${t.savedArchives.some(file=>file.restoredAt)?html`<span class="status-badge">${icon('check_circle')}Worktree восстановлен</span>`:nothing}`:nothing}${this.renderSize(t)}<tg-contribution-slot-v2 slot-name="repository.row-tags" .context=${context}></tg-contribution-slot-v2></div></div>
    <div class="row-actions">${t.available&&!this.removing.has(t.path)?html`<a class="button open-action" href=${`/projects/${encodeURIComponent(this.projectId)}/worktree?directory=${encodeURIComponent(t.path)}`} aria-label=${'Открыть worktree '+t.branchLabel}>Открыть ${icon('north_east')}</a>`:html`<button class="open-action" disabled title="Путь недоступен или выполняется удаление">Открыть</button>`}<button class="information-action" aria-label=${'Информация о worktree '+t.branchLabel} aria-expanded=${expanded} aria-controls=${'info-'+key} @click=${()=>this.toggleInformation(t.path)}>${icon('info')}Информация</button><button class="menu-action" aria-label=${'Дополнительные действия worktree '+t.branchLabel} title="Дополнительные действия" popovertarget=${'menu-'+key}>${icon('more_vert')}</button></div>
    <div class="row-menu" id=${'menu-'+key} popover="auto" role="group" aria-label=${'Дополнительные действия worktree '+t.branchLabel}>
      <button @click=${()=>this.copy(t.path)}>${icon('content_copy')}Копировать путь</button><button @click=${()=>this.copy(t.head)} ?disabled=${!t.head}>${icon('tag')}Копировать хеш</button><button class="folder-action" @click=${()=>this.folder(t)} ?disabled=${!t.available||!this.inventory.canOpenFolder||this.removing.has(t.path)}>${icon('folder_open')}Открыть папку</button><tg-contribution-slot-v2 slot-name="repository.row-menu" .context=${context}></tg-contribution-slot-v2>
    </div>
    <div class=${'row-footer'+(needsDecision?' has-decision':'')+(this.removalDetails.has(t.path)?' has-action-details':'')}><div class="tree-tools" role="group" aria-label=${'Действия worktree '+t.branchLabel}><tg-contribution-slot-v2 class="removal-actions" slot-name="repository.row-actions" .context=${context}></tg-contribution-slot-v2></div></div>
    <div class="row-information" id=${'info-'+key} ?hidden=${!expanded} role="region" aria-label=${'Информация о worktree '+t.branchLabel}>${expanded?html`<dl class="information-values"><div><dt>Ветка</dt><dd><code>${t.branchLabel}</code></dd></div><div class="tree-path"><dt>Путь</dt><dd><code>${t.path}</code><button class="copy-value" aria-label=${'Копировать путь '+t.branchLabel} title="Копировать путь" @click=${()=>this.copy(t.path)}>${icon('content_copy')}</button></dd></div><div class="commit-meta"><dt>Коммит</dt><dd><code>${t.head??'Неизвестен'}</code></dd></div><div><dt>Дата коммита</dt><dd>${t.time?new Date(t.time).toLocaleString('ru-RU'):'Неизвестна'}</dd></div></dl><tg-contribution-slot-v2 slot-name="repository.row-details" .context=${context}></tg-contribution-slot-v2>`:nothing}</div>
    </article>`;}
  render(){const inventory=withArchives(this.inventory,this.queueItems),matched=rows(inventory,this.selected,this.pinState?.pinned),total=inventory?.worktrees.length;
    const visible=matched.slice(0,this.visibleLimit),filtered=!!(searchKey(this.selected.search)||this.selected.states.length||this.selected.type!=='all');
    return html`<section class="catalog" aria-label="Список worktree"><tg-contribution-boundary .projectId=${this.projectId}>
    <header class="catalog-header"><div class="catalog-title"><h2>Worktree ${this.loaded?html`<span class="catalog-count" aria-label=${'Всего worktree: '+total}>${total}</span>`:nothing}</h2></div><div class="catalog-actions"><tg-contribution-slot-v2 slot-name="repository.toolbar" .context=${this.context}></tg-contribution-slot-v2></div></header>
    <div class="catalog-controls"><div class="search">${icon('search')}<input type="search" aria-label="Поиск worktree" placeholder="Поиск по ветке, пути, задаче или хешу…" .value=${this.selected.search} @input=${e=>this.select({search:e.target.value})}></div><button @click=${()=>this.filters=!this.filters} aria-expanded=${this.filters}>${icon('filter_alt')}Фильтры ${this.selected.states.length||this.selected.type!=='all'?'· включены':''}</button><select aria-label="Сортировка worktree" .value=${this.selected.sort} @change=${e=>this.select({sort:e.target.value})}>${sortChoices.map(s=>html`<option value=${s.id}>${s.label}</option>`)}</select></div>
    ${this.filters?html`<div class="filter-panel"><div class="states">${stateChoices.map(s=>html`<label><input type="checkbox" .checked=${this.selected.states.includes(s.id)} @change=${()=>this.select({states:this.selected.states.includes(s.id)?this.selected.states.filter(x=>x!==s.id):[...this.selected.states,s.id]})}>${s.label}</label>`)}</div><label>Тип worktree<select .value=${this.selected.type} @change=${e=>this.select({type:e.target.value})}>${typeChoices.map(t=>html`<option value=${t.id}>${t.label}</option>`)}</select></label></div>`:nothing}
    ${this.pinState?.error?html`<tg-alert class="pin-error" tone="warning" heading="Закрепления недоступны" .message=${this.pinState.error} action-label="Перечитать закрепления" @alertaction=${()=>this.pins.refresh()}></tg-alert>`:nothing}
    <span class="pin-announcement" role="status">${this.pinMessage??''}</span>
    <div class="freshness"><div role="group" aria-label="Обновление списка и актуальность данных">${uiButton({label:'Обновить',icon:'refresh',variant:'outlined',color:'gray',compact:true,busy:!!this.refreshPending,busyLabel:'Запрашиваем…',className:'catalog-refresh',onClick:()=>this.load(true),title:'Принудительно перечитать список и перенести следующий фоновый запуск'})}${this.observedAt?html`<span>${icon('schedule')}${this.inventory?.incrementalGit?'Список на':'Данные на'} <time data-observed datetime=${this.observedAt}>${new Date(this.observedAt).toLocaleString('ru-RU')}</time>${this.fromCache?' · сохранённый снимок':''}</span>`:nothing}<span data-refresh-interval>Автообновление списка: ${refreshInterval(this.catalogIntervalSeconds)??'интервал пока неизвестен'}</span></div>${this.loaded?html`<div class="selection"><span class="hint" role="status">Показано ${visible.length} из ${matched.length}${filtered?` по фильтрам · всего ${total}`:''}</span>${this.selected.search||filtered?html`<button @click=${()=>this.select({search:'',states:[],type:'all'})}>Сбросить поиск и фильтры</button>`:nothing}</div>`:nothing}</div>
    ${this.contextLimitReached||this.sizeLimitReached||this.readError?.includes('лимит 64')||this.sizeError?.includes('лимит 64')?html`<tg-background-watches plugin-id="git-worktrees" .context=${this.context}></tg-background-watches>`:nothing}
    ${this.sizeError?html`<tg-alert class="size-read-error" tone="warning" heading="Размеры не обновлены" .message=${sizeAlertMessage(this.sizeError,this.sizes)} action-label="Повторить обновление" busy-label="Запрашиваем обновление" .busy=${!!this.sizeRefreshPending} @alertaction=${()=>this.loadSizes(true)}></tg-alert>`:nothing}
    ${this.notice?html`<p class="notice" role="status">${this.notice}</p>`:nothing}${this.readError?html`<div class="error catalog-read-error" role="alert"><p>Не удалось обновить список worktree. ${this.loaded?this.observedAt?html`Показаны данные на <time datetime=${this.observedAt}>${new Date(this.observedAt).toLocaleString('ru-RU')}</time>.`:'Показан последний сохранённый список.':''} Нажмите «Обновить», чтобы попробовать ещё раз.</p><p class="hint" title=${this.readError}>${catalogErrorReason(this.readError)}</p></div>`:nothing}${this.error?html`<p class="error" role="alert">${this.error}</p>`:nothing}
    ${!this.loaded&&!this.readError?html`<div class="preloader" role="status" aria-label="Загрузка списка worktree" aria-busy="true">Ожидаем первый фоновый снимок…</div>`:nothing}
    ${this.queueReadError?html`<div class="error queue-read-error" role="alert">${icon('warning')}<div><strong>Очередь удаления недоступна</strong><p>${this.queueReadError}. Удаление недоступно до проверки очереди; список и остальные действия доступны.</p></div><button @click=${this.retryQueue} ?disabled=${this.queueRetrying}>${icon('refresh')}${this.queueRetrying?'Проверяем…':'Повторить'}</button></div>`:nothing}
     ${this.loaded?html`<div class="worktree-list">${repeat(visible,t=>t.key??t.path,t=>t.archive?this.renderArchiveRow(t):this.renderRow(t))}</div>
      ${visible.length<matched.length?html`<div class="catalog-more">${uiButton({label:'Загрузить ещё',variant:'outlined',color:'gray',onClick:()=>this.showMore(matched.length)})}</div>`:nothing}
      ${!matched.length?html`<p class="empty">${total?'Worktree не найдены по выбранным фильтрам.':'Зарегистрированных worktree и сохранённых архивов нет.'}</p>`:nothing}<p class="hint catalog-footnote">Фон обновляется и после ухода со страницы. Git-статусы — относительно локального upstream, без fetch; перед изменением Git выполняется отдельная проверка.</p>`:nothing}
    <a class="legacy-link" href=${`/projects/${encodeURIComponent(this.projectId)}/tasks`}>История до перехода на worktree</a></tg-contribution-boundary></section>`;}
}
customElements.define('tg-worktree-catalog',WorktreeCatalog);
