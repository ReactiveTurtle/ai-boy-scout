import { PluginWidget, html, nothing } from './sdk.mjs';
class BackgroundWatches extends PluginWidget {
  static properties = { ...PluginWidget.properties, pluginId: { attribute: 'plugin-id' }, items: { state: true }, loaded: { state: true }, loading: { state: true } };
  constructor() { super(); this.items = []; }
  updated(changed) { if(changed.has('context')&&changed.get('context')?.projectId!==this.projectId){this.items=[];this.loaded=false;this.error='';}super.updated(changed); }
  async load() {
    const project=this.projectId,sequence=this.sequence=(this.sequence??0)+1;this.loading=!this.loaded;
    try { const data=await this.request('background');if(project===this.projectId&&sequence===this.sequence&&this.isConnected){if(!Array.isArray(data.items))throw new Error('Список наблюдений не подтверждён.');this.items=data.items;this.loaded=true;this.error='';} }
    catch(e){if(project===this.projectId&&sequence===this.sequence)this.error=e.message;}
    finally{if(project===this.projectId&&sequence===this.sequence)this.loading=false;}
  }
  async forget(item) {
    if (this.busy) return; this.busy = true;const project=this.projectId;
    try { await this.request('background?' + new URLSearchParams({ directory: item.directory, part: item.part }), { method: 'DELETE' });
      if(project===this.projectId&&this.isConnected){this.dispatchEvent(new CustomEvent('backgroundforgot', { detail: item, bubbles: true, composed: true })); await this.load();}
    } catch (e) { if(project===this.projectId)this.error = e.message; } finally { this.busy = false; }
  }
  render() { return html`<section class="card" aria-label="Освобождение фоновых контекстов" aria-busy=${!!this.loading}><h3>Лимит фоновых контекстов заполнен</h3><p class="hint">Можно освободить ненужные контексты этого проекта. Данные Git и история замечаний не удаляются. Открытое представление автоматически зарегистрируется снова; сначала закройте его. Для контекста другого проекта откройте его список или Diff. После освобождения нажмите «Обновить».</p>${this.loading?html`<div class="preloader" role="status" aria-label="Загрузка фоновых наблюдений">Читаем контексты…</div>`:nothing}${this.loaded&&!this.items.length?html`<p>У этого проекта нет контекстов. Откройте проект с ранее полученными снимками, чтобы освободить ненужные.</p>`:nothing}${this.items.map(item => html`<div class="card"><p class="path">${item.directory || 'Список worktree'} · ${item.part}</p><p class="hint">${item.updatedAt ? 'Данные на ' + new Date(item.updatedAt).toLocaleString('ru-RU') : 'Успешного снимка ещё нет'}</p>${item.error ? html`<p class="error">${item.error}</p>` : nothing}<button ?disabled=${this.busy} @click=${() => this.forget(item)}>Освободить контекст</button></div>`)}${this.messages()}${this.error?html`<button @click=${()=>this.load()}>Повторить чтение контекстов</button>`:nothing}</section>`; }
}
if (!customElements.get('tg-background-watches')) customElements.define('tg-background-watches', BackgroundWatches);
