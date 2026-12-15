// Executed only as explicitly selected test UI-only packages, never installed.
const fixture = SOURCE_FIXTURE;
const eventName = 'pluginremarkschange';
class FixturePanel extends HTMLElement {
  connectedCallback() {
    this.source?.panels.add(this);
    if (this.initialized) return;
    this.initialized = true;
    const title = document.createElement('h4'); title.textContent = this.kind === 'answer' ? 'Сохранённый ответ ИИ' : 'Действия и ответы источника'; this.append(title);
    if (this.kind === 'answer') { this.answer = document.createElement('p'); this.answer.textContent = 'Сохранённый разбор: исходное замечание остаётся полным.'; this.append(this.answer); }
    else {
      const label = document.createElement('label'); label.textContent = 'Ответ источника';
      const input = document.createElement('textarea'); input.setAttribute('aria-label', 'Ответ источника'); input.value = this.source.drafts.get(this.remarkKey) ?? '';
      input.addEventListener('input', () => this.source?.drafts.set(this.remarkKey, input.value)); label.append(input);
      const reply = document.createElement('button'); reply.textContent = 'Отправить ответ источника';
      reply.addEventListener('click', async () => {
        if (reply.disabled || !this.source?.isConnected) return;
        reply.disabled = true;
        try { await this.source.reply(this.remarkKey, input.value); } finally { reply.disabled = false; }
      });
      const history = document.createElement('p'); history.textContent = 'История источника и разрешения принадлежат владельцу.';
      this.append(label, reply, history);
    }
    this.style.cssText = 'display:block;min-width:0';
    for (const input of this.querySelectorAll('textarea')) input.style.cssText = 'box-sizing:border-box;width:100%;font:inherit;resize:vertical;min-height:6rem';
    for (const button of this.querySelectorAll('button')) button.style.cssText = 'font:inherit;margin-top:8px;max-width:100%;white-space:normal';
  }
  disconnectedCallback() {
    queueMicrotask(() => { if (!this.isConnected) { this.source?.panels.delete(this); this.source = null; } });
  }
}
const panelTag = fixture.element + '-panel'; customElements.define(panelTag, FixturePanel);
class FixtureSource extends HTMLElement {
  constructor() {
    super(); this._context = {}; this.panels = new Set(); this.drafts = new Map(); this.ticket = 0; this.disconnected = 0;
    this.attachShadow({ mode: 'open' }); this.snapshot = null;
  }
  set context(value) {
    const old = this._context; this._context = value;
    if (old.projectId !== value.projectId || old.directory !== value.directory || old.epoch !== value.epoch) { this.ticket++; this.snapshot = null; if (this.isConnected) void this.refreshRemarks(); }
  }
  get context() { return this._context; }
  get scope() { return { projectId: this.context.projectId, directory: this.context.directory, epoch: this.context.epoch ?? 0 }; }
  connectedCallback() {
    if (!this.shadowRoot.childNodes.length) {
      const style = document.createElement('style'); style.textContent = ':host{display:block;font:inherit} .controls{display:flex;gap:12px;flex-wrap:wrap} label{display:grid;gap:4px} select{font:inherit;max-width:100%} button{font:inherit}';
      const controls = document.createElement('div'); controls.className = 'controls';
      for (const title of ['Модель источника', 'Редакция источника']) {
        const label = document.createElement('label'); label.textContent = title;
        const select = document.createElement('select'); select.setAttribute('aria-label', `${title}: ${fixture.id}`);
        const option = document.createElement('option'); option.textContent = 'Выбрано владельцем'; select.append(option); label.append(select); controls.append(label);
      }
      const refresh = document.createElement('button'); refresh.textContent = 'Перечитать данные владельца'; refresh.addEventListener('click', () => this.refreshRemarks()); controls.append(refresh);
      this.shadowRoot.append(style, controls);
    }
    void this.refreshRemarks();
  }
  connectedMoveCallback() {} // Explicitly retain owner controls on state-preserving moves.
  disconnectedCallback() { this.disconnected++; this.ticket++; this.abort?.abort(); for (const panel of this.panels) panel.remove(); this.panels.clear(); }
  readRemarks() { return this.snapshot ?? { scope: this.scope, loaded: false, loading: true, error: null, updatedAt: null, items: [], hasMore: false }; }
  async refreshRemarks() {
    if (this.loading) return;
    const ticket = ++this.ticket, scope = this.scope; this.loading = true; this.abort = new AbortController();
    const current = () => this.isConnected && this.ticket === ticket;
    if (this.snapshot) this.snapshot = { ...this.snapshot, loading: true }; this.dispatchEvent(new Event(eventName));
    try {
      const response = await fetch(`/api/plugins/${fixture.id}/projects/${scope.projectId}/state?${new URLSearchParams({ directory: scope.directory })}`, { signal: this.abort.signal });
      if (!response.ok) throw new Error('Источник не смог обновить данные');
      const value = await response.json(); if (!current()) return;
      this.snapshot = { ...value, scope };
    } catch (error) {
      if (!current()) return;
      this.snapshot = { ...this.readRemarks(), loading: false, error: error.message };
    } finally { if (current()) { this.loading = false; this.dispatchEvent(new Event(eventName)); } }
  }
  loadMoreRemarks() { this.snapshot = { ...this.snapshot, hasMore: false }; this.dispatchEvent(new Event(eventName)); }
  createRemarkPanel(key, kind) { return this.panel(key, kind); }
  panel(key, kind) {
    if (!this.snapshot?.items.some(item => item.key === key)) throw new Error('Unknown key');
    const panel = document.createElement(panelTag); panel.source = this; panel.remarkKey = key; panel.kind = kind; return panel;
  }
  async reply(key, text) {
    await fetch(`/api/plugins/${fixture.id}/projects/${this.scope.projectId}/reply`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ key, text }) });
  }
}
if (!fixture.legacy) FixtureSource.prototype.createRemarkCardPanel = function(key, kind) { return this.panel(key, kind); };
customElements.define(fixture.element, FixtureSource);
