import {PluginWidget, html, nothing, icon} from 'todograph:ui/sdk.mjs';
import 'todograph:ui/ai-profile.mjs';
import {css, unsafeCSS} from 'lit';
import styles from './styles.scss';

const states = {Queued:'Подготовка контекста',Planning:'Агент готовит план',Question:'Нужно уточнение',Planned:'План готов к подтверждению',ExecuteQueued:'Ожидает выполнения',BackingUp:'Сохранение резервной ссылки',Starting:'Выполняется rebase',Conflict:'Конфликт — работает агент',Staging:'Проверка разрешённых файлов',Continuing:'Продолжение rebase',Waiting:'Ожидает решения',Unknown:'Исход не подтверждён',ReviewRequired:'Git завершён — нужны проверки',Completed:'Завершено по отчёту человека',Cancelled:'Автоматизация отменена',Declined:'Отказ',Deferred:'Отложено',Failed:'Не выполнено',Stale:'План устарел'};
const terminal = s => ['Completed','Cancelled','Declined','Deferred','Failed','Stale'].includes(s);
const attention = s => ['Planned','Waiting','Question','Unknown','ReviewRequired'].includes(s);
const running = s => !terminal(s) && !attention(s);
class SafeRebase extends PluginWidget {
  static properties = {...PluginWidget.properties, items:{state:true}, loaded:{state:true}, loading:{state:true}, listError:{state:true}, capabilities:{state:true}, capabilityError:{state:true}, text:{state:true}, drafts:{state:true}, profile:{state:true}, confirmed:{state:true}, conflicts:{state:true}, updatedAt:{state:true}, inbox:{state:true}, inboxError:{state:true}, historyId:{state:true}, fullDiff:{state:true}};
  static styles = [PluginWidget.styles, css`${unsafeCSS(styles)}`];
  constructor() {
    super(); this.pluginId='safe-rebase'; this.items=[]; this.loaded=false; this.loading=false; this.listError=''; this.capabilities=null; this.capabilityError=''; this.text=''; this.drafts={}; this.profile={ready:false}; this.confirmed=false; this.conflicts=false; this.address=''; this.updatedAt=null; this.inbox=null; this.inboxError=''; this.historyId=''; this.fullDiff=false; this.inflight=0;
  }
  connectedCallback() {
    super.connectedCallback(); clearInterval(this.timer);
    this.timer=setInterval(()=>{if(this.context.active!==false&&!this.listPending&&this.projectId) void this.loadItems();},3000);
  }
  disconnectedCallback() {clearInterval(this.timer); this.abortReads(); super.disconnectedCallback();}
  abortReads() {this.listAbort?.abort();this.capAbort?.abort();this.inboxAbort?.abort();this.inflight++;this.listPending=false;this.loading=false;}
  updated(changed) {
    if(changed.has('context')) {
      const address=this.key;
      if(this.address!==address) {
        this.abortReads(); this.address=address; this.items=[]; this.loaded=false; this.profile={ready:false}; this.capabilities=null; this.confirmed=false; this.conflicts=false; this.error=''; this.listError=''; this.capabilityError=''; this.updatedAt=null; this.inbox=null; this.inboxError=''; this.inboxKey=''; this.historyId=''; this.fullDiff=false;
        try {
          const draft=JSON.parse(localStorage.getItem(`${address}:draft`)??'{}');
          this.text=typeof draft.text==='string'?draft.text:'';
          this.drafts=draft.operations&&typeof draft.operations==='object'&&!Array.isArray(draft.operations)?draft.operations:{};
        } catch {this.text='';this.drafts={};this.error='Черновик недоступен. Действия не отправлялись.';}
      }
      if(this.context.active===false) this.abortReads();
    }
    super.updated(changed);
    if(changed.has('items')||changed.has('loading')) {
      const current=this.items.filter(x=>!terminal(x.state));
      this.dispatchEvent(new CustomEvent('plugintabstatus',{bubbles:true,composed:true,detail:{busy:current.some(x=>running(x.state)),attention:current.some(x=>attention(x.state)),count:current.length}}));
    }
  }
  persist() {
    try{localStorage.setItem(`${this.key}:draft`,JSON.stringify({text:this.text,operations:this.drafts}));}
    catch{this.error='Не удалось сохранить черновик. Не закрывайте вкладку до сохранения текста.';}
  }
  draft(op,field,value) {this.drafts={...this.drafts,[op.id]:{...this.drafts[op.id],[field]:value}};this.persist();}
  value(op,field) {const value=this.drafts[op.id]?.[field];return typeof value==='string'?value:'';}
  load() {if(this.context.active===false||!this.isConnected)return;void this.loadItems();void this.loadCapabilities();}
  async loadCapabilities() {
    this.capAbort?.abort();const abort=new AbortController();this.capAbort=abort;const address=this.key;
    try {const value=await this.request('capabilities',{signal:abort.signal});if(this.key===address&&!abort.signal.aborted){this.capabilities=value;this.capabilityError='';}}
    catch(error){if(this.key===address&&!abort.signal.aborted)this.capabilityError=error.message;}
  }
  async loadItems() {
    if(this.listPending||this.context.active===false||!this.isConnected)return;
    const address=this.key,sequence=++this.inflight,abort=new AbortController();this.listAbort=abort;this.listPending=true;if(!this.loaded)this.loading=true;
    try {
      const value=await this.request(`operations?directory=${encodeURIComponent(this.directory)}`,{signal:abort.signal});
      if(this.key!==address||sequence!==this.inflight||abort.signal.aborted)return;
      if(!Array.isArray(value.items))throw new Error('Список операций не подтверждён. Повторите чтение.');
      const old=this.items[0];this.items=value.items;this.loaded=true;this.listError='';this.updatedAt=new Date().toISOString();
      if(old?.id!==this.items[0]?.id||old?.snapshot?.token!==this.items[0]?.snapshot?.token){this.confirmed=false;this.conflicts=false;this.fullDiff=false;}
      if(old&&old.state!==this.items[0]?.state&&['ReviewRequired','Completed'].includes(this.items[0]?.state))this.changed();
      const op=this.items.find(x=>['Question','Waiting'].includes(x.state));
      if(op)void this.loadInbox(op);else{this.inboxAbort?.abort();this.inbox=null;this.inboxKey='';this.inboxError='';}
    } catch(error){if(this.key===address&&sequence===this.inflight&&!abort.signal.aborted)this.listError=error.message;}
    finally{if(this.key===address&&sequence===this.inflight){this.loading=false;this.listPending=false;}}
  }
  async loadInbox(op,force=false) {
    const key=JSON.stringify([this.key,op.id,op.state,op.inboxId,op.cycle,op.message,op.question]);
    if(!force&&this.inboxKey===key)return;
    this.inboxAbort?.abort();const abort=new AbortController();this.inboxAbort=abort;this.inboxKey=key;this.inbox=null;this.inboxError='';
    try{const value=await this.request(`operations/${op.id}/inbox`,{signal:abort.signal});if(this.inboxKey===key&&!abort.signal.aborted)this.inbox={...value,operationId:op.id};}
    catch(error){if(this.inboxKey===key&&!abort.signal.aborted){this.inboxError=error.message;this.inboxKey='';}}
  }
  get ready() {return this.context.active!==false&&this.loaded&&!this.listError&&!this.capabilityError&&this.capabilities?.missing?.length===0&&!this.busy&&!this.pending;}
  async plan() {if(!this.ready||!this.profile.ready||!this.text.trim()||this.items.some(x=>!terminal(x.state)))return;await this.mutate('plan',{directory:this.directory,text:this.text,model:this.profile.model,variant:this.profile.variant});}
  async confirmPlan(op) {if(!this.ready||!this.confirmed||op.state!=='Planned')return;await this.mutate(`operations/${op.id}/confirm`,{expectedToken:op.snapshot.token,confirmed:true,resolveConflicts:this.conflicts});}
  async cancelPlan(op) {if(this.ready)await this.mutate(`operations/${op.id}/control`,{expectedRevision:op.revision,action:'cancel'});}
  async saveReport(op) {const text=this.value(op,'report');if(this.ready&&text.trim())await this.mutate(`operations/${op.id}/checks-report`,{expectedRevision:op.revision,text});}
  async reply(op,value) {
    if(!this.ready||!op.inboxId||!value.trim())return;
    const result=await this.mutate(`operations/${op.id}/inbox-reply`,{expectedRevision:op.revision,inboxId:op.inboxId,kind:op.state==='Question'?'text':'choice',value});
    if(result?.requestedValueObserved===false)this.notice='В AInbox уже зафиксирован ответ из другого канала. Он не заменён вашим ответом; состояние перечитывается.';
  }
  spinner(label) {return html`<span class="spinner" role="status" aria-label=${label}></span>`;}
  renderInbox(op) {
    const projection=this.inbox?.operationId===op.id?this.inbox:null;
    return html`<section class="attention" aria-label="Решение по остановленной операции"><h4>${icon('help')} ${op.state==='Question'?'Уточните план':'Нужно ваше решение'}</h4>
      <p class="preserve">${projection?.message??(op.state==='Question'?op.question:op.message)}</p>
      ${!projection?html`<p>Проект: <code>${this.projectId}</code><br>Worktree: <code>${this.directory}</code></p><p>${op.state==='Question'?'Ответ уточняет план, но не разрешает Git-действия.':'Сверка не выдаёт прав и не повторяет неизвестную Git-команду. Отмена сохраняет файлы и не выполняет rebase --abort.'}</p>`:nothing}
      ${op.inboxId?html`<p class="meta">То же обращение AInbox №${op.inboxId}; ответ здесь и во внешнем канале учитывается единым сервисом.</p>`:html`<p role="status">Обращение ещё не опубликовано. Содержание запроса показано выше; ответ станет доступен после подтверждения адреса.</p>`}
      ${op.state==='Question'?html`<label>Ответ агенту<textarea rows="3" maxlength="8000" .value=${this.value(op,'answer')} @input=${e=>this.draft(op,'answer',e.target.value)}></textarea></label><div class="actions"><button class="primary" @click=${()=>this.reply(op,this.value(op,'answer'))} ?disabled=${!this.ready||!op.inboxId||!this.value(op,'answer').trim()}>Ответить через AInbox</button><button @click=${()=>this.cancelPlan(op)} ?disabled=${!this.ready}>Отменить подготовку плана</button></div>`:html`<div class="actions"><button class="primary" @click=${()=>this.reply(op,'recheck')} ?disabled=${!this.ready||!op.inboxId}>Условия проверены — сверить состояние</button><button @click=${()=>this.reply(op,'defer')} ?disabled=${!this.ready||!op.inboxId}>Отложить</button><button @click=${()=>this.reply(op,'cancel')} ?disabled=${!this.ready||!op.inboxId}>Отменить автоматизацию, сохранить Git</button></div>`}
      ${this.inboxError?html`<p class="error" role="alert">${this.inboxError}</p><button @click=${()=>this.loadInbox(op,true)}>Повторить чтение обращения</button>`:nothing}
      ${op.deliveryError?html`<p class="error" role="alert">${op.deliveryError}</p><p>Восстановите штатное подключение AInbox. Ответ не считается принятым до подтверждения сервиса; черновик сохранён.</p>`:nothing}
    </section>`;
  }
  renderOperation(op) {
    return html`<article class="operation"><header><h3>${icon(attention(op.state)?'warning':terminal(op.state)?'task_alt':'sync')} ${states[op.state]??op.state}</h3><span class="meta">${new Date(op.createdAt).toLocaleString()}</span></header>
      ${running(op.state)?this.spinner('Операция выполняется на сервере'):nothing}
      ${op.message&&!['Question','Waiting'].includes(op.state)?html`<p class="preserve">${op.message}</p>`:nothing}
      ${['Question','Waiting'].includes(op.state)?this.renderInbox(op):nothing}
      ${op.plan?html`<section class="plan"><h4>Точный план переноса</h4><dl><dt>Ветка</dt><dd><code>${op.snapshot.branch}</code></dd><dt>Исходный HEAD</dt><dd><code>${op.snapshot.head}</code></dd><dt>Старая база</dt><dd><code>${op.plan.oldBaseSha}</code></dd><dt>Новая база</dt><dd><code>${op.plan.baseRef}</code><br><code>${op.plan.baseSha}</code></dd></dl><p class="preserve">${op.plan.reason}</p>
        ${op.state==='Planned'?html`<label class="check"><input type="checkbox" .checked=${this.confirmed} @change=${e=>this.confirmed=e.target.checked} ?disabled=${!this.ready}>Подтверждаю этот worktree, SHA и диапазон. Разрешаю локальный rebase с учётом правил и разрешений проекта.</label><label class="check"><input type="checkbox" .checked=${this.conflicts} @change=${e=>this.conflicts=e.target.checked} ?disabled=${!this.ready}>При конфликте разрешаю запуск агента для указанных конфликтных файлов и проверяемое продолжение. Push не разрешаю.</label><div class="actions"><button class="primary" @click=${()=>this.confirmPlan(op)} ?disabled=${!this.ready||!this.confirmed}>Выполнить подтверждённый rebase</button><button @click=${()=>this.cancelPlan(op)} ?disabled=${!this.ready}>Отменить план</button></div>`:nothing}</section>`:nothing}
      ${op.conflict?html`<section class="attention"><h4>Текущий конфликт</h4><p>Коммит <code>${op.conflict.commit}</code></p><ul>${op.conflict.paths.map(path=>html`<li><code>${path}</code></li>`)}</ul><p>Исполнитель: ${op.conflict.assignmentId??'подготавливается'} · ${op.conflict.assignmentState??'ещё не допущен'}</p><p>Без автоматического ours/theirs, skip и abort.</p>${op.conflict.summary?html`<h4>Отчёт исполнителя</h4><p class="preserve">${op.conflict.summary}</p><p class="preserve">${op.conflict.evidence}</p>`:nothing}</section>`:nothing}
      ${op.backupRef?html`<section><h4>Резервная ссылка</h4><p><code>${op.backupRef}</code></p>${op.finalHead?html`<p>Итоговый HEAD: <code>${op.finalHead}</code></p>`:nothing}</section>`:nothing}
      ${op.rangeDiff!=null?html`<section><button @click=${()=>this.fullDiff=!this.fullDiff}>${this.fullDiff?'Скрыть полный range-diff':'Сравнить собственные коммиты — полный range-diff'}</button>${this.fullDiff?html`<pre>${op.rangeDiff||'Различий в range-diff нет.'}</pre>`:nothing}</section>`:nothing}
      ${op.state==='ReviewRequired'?html`<section><h4>Проверка результата</h4><p>Git завершён, но сохранение поведения ещё не доказано. Проверьте range-diff и выполните разрешённые проверки проекта. Полный gate и push автоматически не запускаются.</p><label>Фактические действия и результаты проверок<textarea rows="4" maxlength="8000" .value=${this.value(op,'report')} @input=${e=>this.draft(op,'report',e.target.value)}></textarea></label><button @click=${()=>this.saveReport(op)} ?disabled=${!this.ready||!this.value(op,'report').trim()}>Сохранить мой отчёт и завершить</button></section>`:nothing}
      ${op.state==='Queued'?html`<button @click=${()=>this.cancelPlan(op)} ?disabled=${!this.ready}>Отменить автоматизацию до Git</button>`:nothing}
      <p class="meta">RequestId: <code>${op.id}</code><br>Модель: ${op.input.model} · ${op.input.variant||'штатный режим'} · Версия: ${op.revision}</p>
    </article>`;
  }
  render() {
    const active=this.items.filter(x=>!terminal(x.state));const history=this.items.filter(x=>terminal(x.state));
    const shown=active.length?active:history.filter(x=>x.id===(this.historyId||history[0]?.id));
    return html`<section class="root"><header><div><h2>Безопасный rebase</h2><p>Сначала план агента и ваше подтверждение, затем проверяемый сценарий Git. Без fetch, push, auto-stash и изменения tracking.</p></div><button @click=${()=>this.load()}>${icon('refresh')} Обновить</button></header>
      ${this.messages()}
      <section aria-busy=${this.capabilities===null&&!this.capabilityError}>
        ${this.capabilityError?html`<p class="error" role="alert">${this.capabilityError}</p><button @click=${this.loadCapabilities}>Повторить проверку подключения</button>`:this.capabilities===null?this.spinner('Проверка host-контрактов'):this.capabilities.missing.length?html`<p class="error" role="alert">Нужны host-контракты: ${this.capabilities.missing.join(', ')}. Подключите совместимый host штатным способом; Git и ИИ не запущены.</p>`:nothing}
      </section>
      <section aria-busy=${this.loading}>
        ${this.loading?this.spinner('Чтение операций rebase'):nothing}
        ${this.updatedAt?html`<p class="meta">Операции прочитаны: ${new Date(this.updatedAt).toLocaleString()}</p>`:nothing}
        ${this.listError?html`<p class="error" role="alert">${this.listError}${this.loaded?' Показан последний успешный результат.':''}</p><button @click=${()=>this.loadItems()}>Повторить чтение операций</button>`:nothing}
        ${this.loaded&&!this.items.length?html`<p>Операций в этом worktree пока нет. Опишите, что и на какую базу нужно перенести.</p>`:nothing}
        ${!active.length&&history.length?html`<label>История операций<select .value=${this.historyId||history[0].id} @change=${e=>{this.historyId=e.target.value;this.fullDiff=false;}}>${history.map(op=>html`<option value=${op.id}>${new Date(op.createdAt).toLocaleString()} — ${states[op.state]??op.state}</option>`)}</select></label>`:nothing}
        ${shown.map(op=>this.renderOperation(op))}
      </section>
      ${!active.length?html`<section class="composer"><h3>Подготовить новый план</h3><label>Что нужно перенести и какая родительская ветка уже подтверждена<textarea rows="4" maxlength="8000" .value=${this.text} @input=${e=>{this.text=e.target.value;this.persist();}} placeholder="Например: обновить текущую ветку на подтверждённого родителя; определить старую базу по истории"></textarea></label><tg-ai-profile .address=${{projectId:this.projectId,pluginId:this.pluginId,purpose:'rebase',directory:this.directory}} .disabled=${this.busy||!!this.pending} @profilechange=${e=>{this.profile=e.detail;}}></tg-ai-profile><button class="primary" @click=${this.plan} ?disabled=${!this.ready||!this.profile.ready||!this.text.trim()}>Подготовить план с ИИ</button><p class="hint">Выбор профиля и подготовка плана не разрешают Git-действия. Вопросы и блокировки остаются адресными обращениями AInbox.</p></section>`:nothing}
    </section>`;
  }
}
customElements.define('tg-safe-rebase',SafeRebase);
