import { PluginWidget, html, nothing, icon, uiButton } from 'todograph:ui/sdk.mjs';
import { css, unsafeCSS } from 'lit';
import styles from './styles.scss';

const queueLabels={new:'В очереди',active:'Назначено',waiting:'Нужен ответ',review:'На проверке',done:'В main'};
const nativeLabels={Running:'Выполняется',Idle:'Ожидает',Archived:'Архив',NotAssigned:'Не назначена',Unavailable:'Недоступна'};
const processorLabels={Running:'Обработчик работает',Degraded:'Обработчик требует внимания',Starting:'Обработчик запускается',Stopping:'Обработчик останавливается',Stopped:'Обработчик не работает',Paused:'Обработчик на паузе',Unknown:'Состояние обработчика не подтверждено'};
const date=value=>value?new Date(value).toLocaleString('ru-RU'):null;

class Wishes extends PluginWidget {
  static properties={...PluginWidget.properties,data:{state:true},loading:{state:true},manual:{state:true},listError:{state:true},sessions:{state:true},filter:{state:true},offset:{state:true},copyNotice:{state:true}};
  static styles=[PluginWidget.styles,css`${unsafeCSS(styles)}`];
  constructor(){super();this.pluginId='wishes';this.data=null;this.loading=false;this.manual=false;this.listError='';this.sessions={};this.filter='';this.offset=0;this.ticket=0;this.epoch=0;this.copyNotice='';}
  updated(changed){if(changed.has('context')){this.cancel();this.data=null;this.sessions={};this.offset=0;if(this.projectId)void this.load();}}
  disconnectedCallback(){this.cancel();super.disconnectedCallback();}
  cancel(){clearTimeout(this.timer);this.controller?.abort();this.nativeController?.abort();this.ticket++;this.epoch++;this.readingSessions=false;this.loading=false;this.manual=false;this.sessions=Object.fromEntries(Object.entries(this.sessions).map(([id,state])=>[id,{...state,busy:false}]));}
  async load(manual=false){
    if(this.loading||!this.projectId)return;
    clearTimeout(this.timer);this.controller?.abort();const controller=this.controller=new AbortController();
    const ticket=++this.ticket,project=this.projectId;const current=()=>this.isConnected&&this.projectId===project&&ticket===this.ticket;
    this.loading=true;this.manual=manual;this.listError='';
    try{
      const params=new URLSearchParams({limit:'20',offset:String(this.offset)});if(this.filter)params.set('status',this.filter);
      const data=await this.request('queue?'+params,{signal:controller.signal});
      if(!current())return;if(data.contract!=='wish-queue-status-v1'||!Array.isArray(data.tasks))throw new Error('Ответ очереди не подтверждён. Повторите чтение.');
      this.data=data;
      // The queue is usable immediately; every native session finishes independently.
      if(!this.readingSessions){
        const epoch=this.epoch,native=this.nativeController=new AbortController();this.readingSessions=true;
        this.sessionRefresh=this.readSessions(data.tasks,epoch,native.signal).finally(()=>{if(epoch===this.epoch)this.readingSessions=false;});
      }
    }catch(error){if(current()&&error.name!=='AbortError')this.listError=error.message;}
    finally{if(current()){this.loading=false;this.manual=false;this.timer=setTimeout(()=>{if(!document.hidden)void this.load();else this.timer=setTimeout(()=>void this.load(),15000);},15000);}}
  }
  async readSessions(rows,ticket,signal){
    const candidates=rows.filter(row=>row.session?.startsWith('ses_')&&row.worktree);let index=0;
    const worker=async()=>{while(index<candidates.length&&!signal.aborted){const row=candidates[index++];await this.readSession(row,ticket,signal);}};
    await Promise.all(Array.from({length:Math.min(3,candidates.length)},worker));
  }
  async readSession(row,ticket=this.epoch,signal=this.nativeController?.signal){
    const prior=this.sessions[row.id];if(prior?.busy)return;
    this.sessions={...this.sessions,[row.id]:{...prior,busy:true,error:''}};
    try{
      const state=await this.request(`queue/${row.id}/session`,{signal});
      if(ticket===this.epoch&&!signal?.aborted&&this.isConnected)this.sessions={...this.sessions,[row.id]:{...state,busy:false,error:''}};
    }catch(error){if(ticket===this.epoch&&!signal?.aborted&&this.isConnected)this.sessions={...this.sessions,[row.id]:{...prior,busy:false,error:error.message}};}
    finally{if(signal?.aborted&&ticket===this.epoch)this.sessions={...this.sessions,[row.id]:{...prior,busy:false}};}
  }
  selectFilter(event){this.cancel();this.filter=event.target.value;this.offset=0;void this.load(true);}
  page(offset){this.cancel();this.offset=offset;void this.load(true);}
  async copy(row){try{await navigator.clipboard.writeText(row.session);this.copyNotice=`ID сессии задачи №${row.id} скопирован`;}catch{this.copyNotice='Не удалось скопировать ID. Его можно выделить в строке сессии.';}}
  session(row){
    if(!row.session?.startsWith('ses_')||!row.worktree)return html`<span class="muted">Не назначена</span>`;
    const state=this.sessions[row.id];
    return html`<div class="native" aria-busy=${String(!state||state.busy&&!state.state)}>
      ${state?.state?html`<span class=${'state '+state.state}>${icon(state.state==='Running'?'play_arrow':'schedule')}${nativeLabels[state.state]??'Статус неизвестен'}</span>`
        :state?.error?html`<span class="state Unavailable">${icon('warning')}Статус недоступен</span>`:html`<span class="preloader" role="status" aria-label=${`Читаем сессию задачи №${row.id}`}>Проверяем сессию</span>`}
      ${state?.observedAt?html`<time>Проверено: ${date(state.observedAt)}</time>`:nothing}
      ${state?.error?html`<p class="error" role="status">${state.error}</p>${uiButton({label:'Повторить чтение сессии',variant:'outlined',color:'gray',compact:true,busy:state.busy,busyLabel:'Читаем сессию',onClick:()=>this.readSession(row)})}`:nothing}
      <code class="session-id">${row.session}</code>${state?.model?html`<span class="muted">${state.model}</span>`:nothing}
      ${uiButton({label:'Скопировать ID',icon:'content_copy',variant:'outlined',color:'gray',compact:true,onClick:()=>this.copy(row)})}
    </div>`;
  }
  render(){const data=this.data,processor=data?.processor;return html`
    <header class="heading"><div><h2>Пожелания</h2><p class="muted">Очередь задач и состояние фоновых исполнителей</p></div>
      ${uiButton({label:'Обновить',icon:'refresh',variant:'outlined',color:'gray',busy:this.manual,busyLabel:'Проверяем состояния',disabled:this.loading,onClick:()=>this.load(true)})}</header>
    ${this.loading&&!data?html`<section aria-busy="true"><span class="preloader" role="status" aria-label="Читаем очередь пожеланий">Читаем очередь</span></section>`:nothing}
    ${this.listError?html`<tg-alert tone="error" heading="Очередь не обновлена" .message=${this.listError} action-label="Повторить чтение очереди" @alertaction=${()=>this.load(true)}></tg-alert>`:nothing}
    ${data?html`<section class="processor" aria-label="Обработчик пожеланий">
      <strong class=${'state '+processor.state}>${icon(processor.state==='Running'?'check_circle':processor.state==='Paused'?'pause_circle':'warning')}${processorLabels[processor.state]??processor.state}</strong>
      <span>${data.supervision?.installed&&data.supervision?.state!=='Disabled'?'Автовосстановление включено':data.supervision?.installed?'Автовосстановление на паузе':data.supervisionError?'Автовосстановление не подтверждено':'Автовосстановление не настроено'}</span>
      ${processor.updatedAt?html`<time>Последний ответ: ${date(processor.updatedAt)}</time>`:nothing}
      ${processor.error?html`<p class="error">${processor.error}</p>`:nothing}
      ${processor.issues?.map(issue=>html`<p class="error">${issue}</p>`)}
      ${data.supervisionError?html`<p class="error">${data.supervisionError} Повторите обновление после восстановления доступа к Планировщику Windows.</p>`:nothing}
      ${processor.state==='Stopped'?html`<p class="error">Фонового исполнения сейчас нет. ${data.supervision?.installed?'Запустите задание Планировщика Windows '+data.supervision.taskName+', затем обновите состояние.':'Настройте автозапуск в основной копии проекта: pwsh -NoProfile -File scripts/wish-pool-task.ps1 -Action Install; затем обновите состояние.'}</p>`:nothing}
      ${processor.state==='Paused'?html`<p class="muted">Пауза сохранена. Для явного возобновления в основной копии проекта: <code>pwsh -NoProfile -File scripts/wish-pool-task.ps1 -Action Start</code>.</p>`:nothing}
    </section>
    <section class="slots" aria-label="Слоты исполнителей">${data.slots.map(slot=>html`<div><strong>${slot.agent}</strong><span>${slot.taskIds.length?`Назначено: ${slot.taskIds.map(id=>'№'+id).join(', ')}`:'Свободен'}</span></div>`)}</section>
    <div class="toolbar"><label>Задачи<select .value=${this.filter} @change=${this.selectFilter}><option value="">Все</option><option value="new">В очереди</option><option value="active">Назначенные</option><option value="waiting">Нужен ответ</option><option value="review">На проверке</option><option value="done">В main</option></select></label>
      <span>В очереди: ${data.counts.new} · Назначено: ${data.counts.active} · Нужен ответ: ${data.counts.waiting}</span><time>Список получен: ${date(data.observedAt)}</time></div>
    ${this.copyNotice?html`<p class="muted" role="status">${this.copyNotice}</p>`:nothing}
    ${data.tasks.length?html`<div class="table"><table><thead><tr><th>Задача</th><th>Очередь</th><th>Сессия</th></tr></thead><tbody>${data.tasks.map(row=>html`<tr data-task-id=${row.id}>
      <td class="task"><strong>№${row.id} · ${row.title}</strong>${row.branch?html`<code>${row.branch}</code>`:nothing}${row.worktree?html`<code class="path">${row.worktree}</code><a href=${`/projects/${encodeURIComponent(this.projectId)}/worktree?directory=${encodeURIComponent(row.worktree)}`}>Открыть worktree ${icon('open_in_new')}</a>`:nothing}</td>
      <td><span class=${'state '+row.status}>${icon(row.status==='waiting'?'help':row.status==='done'?'check_circle':row.status==='new'?'schedule':'assignment')}${queueLabels[row.status]??row.status}</span>${row.agent?html`<p class="muted">${row.agent}</p>`:nothing}</td><td>${this.session(row)}</td>
    </tr>`)}</tbody></table></div>`:html`<p class="empty">${this.filter?'Задач с таким статусом нет.':'Пожеланий пока нет.'}</p>`}
    <nav class="pagination" aria-label="Страницы очереди">${this.offset?uiButton({label:'Предыдущие',variant:'outlined',color:'gray',disabled:this.loading,onClick:()=>this.page(Math.max(0,this.offset-20))}):nothing}
      <span>Показано ${data.tasks.length} из ${data.total}</span>${data.nextOffset!==null?uiButton({label:'Следующие',variant:'outlined',color:'gray',disabled:this.loading,onClick:()=>this.page(data.nextOffset)}):nothing}</nav>`:nothing}`;}
}
customElements.define('tg-wishes',Wishes);
