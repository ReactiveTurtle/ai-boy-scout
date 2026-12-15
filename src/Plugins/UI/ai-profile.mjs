import { LitElement, html, css, unsafeCSS, nothing } from 'lit';
import { AiProfileController } from '../../ui/ai-profile-controller.ts';
import stylesheet from './styles.scss';
import styles from './ai-profile.scss';

/** Shared presentation, not a model-switch command. Each consumer supplies its own stable case address. */
class AiProfilePicker extends LitElement {
  static properties = { address: { attribute: false }, disabled: { type: Boolean }, compact: { type: Boolean, reflect: true }, modelLabel: {}, variantLabel: {}, pinned: { attribute: false }, state: { state: true } };
  static styles = [css`${unsafeCSS(stylesheet)}`, css`${unsafeCSS(styles)}`];
  constructor() { super(); this.address = null; this.disabled = false; this.compact = false; this.modelLabel = 'Модель ИИ'; this.variantLabel = 'Вариант размышлений'; this.pinned = null; this.state = null; }
  updated(changed) {
    const key = JSON.stringify(this.address);
    if (this.address?.projectId && key !== this.addressKey) {
      this.controller?.dispose(); this.addressKey = key;
      this.controller = new AiProfileController(this.address, state => { this.state = state; this.emit(); });
      void this.controller.load();
    }
    if (changed.has('pinned')) this.emit();
    // Native select.value can be assigned before asynchronous options exist. Reconcile AFTER rendering.
    // This is presentation only: do not dispatch change or persist a restored profile.
    const profile = this.pinned ?? this.state;
    if (profile) for (const [index, key] of ['model', 'variant'].entries()) {
      const select = this.renderRoot.querySelectorAll('select')[index];
      if (select && select.value !== profile[key]) select.value = profile[key];
    }
  }
  disconnectedCallback() { this.controller?.dispose(); this.controller = null; this.addressKey = ''; super.disconnectedCallback(); }
  connectedCallback() { super.connectedCallback(); this.requestUpdate(); }
  async focusModel() { this.focusRequested = true; await this.updateComplete; this.focusWhenReady(); }
  focusWhenReady() { if (this.focusRequested && this.state?.loaded && !this.state.loading && this.isConnected) { this.renderRoot.querySelector('select')?.focus(); this.focusRequested = false; } }
  emit() {
    if (!this.controller || !this.state) return;
    const selected = this.pinned ?? { model: this.state.model, variant: this.state.variant };
    const model = this.state.models.find(item => item.id === selected.model);
    const pinnedReady = !!model && (!selected.variant || model.variants.includes(selected.variant));
    this.dispatchEvent(new CustomEvent('profilechange', { detail: { ...selected, models: this.state.models, loading: this.state.loading,
      error: this.state.error || (!this.pinned ? this.controller.invalid : !pinnedReady ? 'Модель или вариант исходного запроса недоступны. Подмена не выполняется.' : ''),
      ready: this.pinned ? !this.state.loading && !this.state.error && pinnedReady : this.controller.ready }, bubbles: true, composed: true }));
    if (this.focusRequested) void this.updateComplete.then(() => this.focusWhenReady());
  }
  render() {
    const state = this.state, controller = this.controller;
    if (!state || !controller) return nothing;
    const profile = this.pinned ?? state, blocked = this.disabled || state.loading || state.saving || !!this.pinned;
    const available = state.models.find(item => item.id === profile.model), variants = available?.variants ?? [];
    const pinnedError = this.pinned && state.loaded && (!available || profile.variant && !variants.includes(profile.variant))
      ? 'Модель или вариант исходного запроса недоступны. Подмена не выполняется; обновите каталог или начните новый сценарий.' : '';
    if (this.compact) return html`<section class="compact-profile" aria-label="AI-профиль сценария" aria-busy=${state.loading || state.saving}
      @keydown=${event => { if (event.key === 'Escape') { const menu = this.renderRoot.querySelector('.profile-menu'); if (menu?.open) { event.preventDefault(); menu.open = false; menu.querySelector('summary').focus(); } } }}>
      <div class="compact-controls">
        <label class="compact-model"><span class="sr-only">${this.modelLabel}</span><select aria-label=${this.modelLabel} title=${profile.model || 'Выберите модель для новых сообщений'} .value=${profile.model} ?disabled=${blocked || !state.loaded} @change=${event => controller.chooseModel(event.target.value)}>
          <option value="">Модель</option>${profile.model && !available ? html`<option value=${profile.model} selected>${profile.model} — недоступна</option>` : nothing}${state.models.map(model => html`<option value=${model.id} title=${model.id} ?selected=${model.id === profile.model}>${model.name || model.id.split('/').slice(1).join('/') || model.id}</option>`)}</select></label>
        <label class="compact-variant"><span class="sr-only">${this.variantLabel}</span><select aria-label=${this.variantLabel} title="Режим для новых сообщений" .value=${profile.variant} ?disabled=${blocked || !profile.model || !variants.length && !profile.variant} @change=${event => controller.chooseVariant(event.target.value)}>
          <option value="" title="По умолчанию модели">По умолч.</option>${profile.variant && !variants.includes(profile.variant) ? html`<option value=${profile.variant} selected>${profile.variant} — недоступен</option>` : nothing}${variants.map(variant => html`<option value=${variant} ?selected=${variant === profile.variant}>${variant}</option>`)}</select></label>
        ${state.dirty && !this.pinned ? html`<button type="button" class="primary compact-save" aria-label="Сохранить для сценария" title="Сохранить выбор для новых сообщений; уже запущенные запросы не меняются" ?disabled=${blocked || !!controller.invalid} @click=${() => controller.save()}>Сохранить</button>` : nothing}
        ${state.loading || state.saving ? html`<span class="preloader" role="status" aria-label=${state.saving ? 'Сохранение профиля сценария' : 'Загрузка профиля сценария'}></span>` : nothing}
        <details class="profile-menu"><summary aria-label="Параметры профиля" title="Параметры профиля">⋯</summary><div class="profile-menu-content">
          <span class="hint">${this.pinned ? 'Профиль исходного запроса закреплён' : controller.sourceLabel}</span>
          ${state.dirty ? html`<p class="hint">Не сохранено. Сейчас: ${state.saved?.model || 'профиль не задан'} · ${state.saved?.variant || 'по умолчанию'}</p>` : nothing}
          ${!this.pinned && (state.hasOverride || state.dirty) ? html`<button type="button" ?disabled=${blocked} @click=${() => controller.save(true)}>Использовать наследуемый профиль</button>` : nothing}
          <a href=${`/projects/${this.address.projectId}/settings`}>Настройки проекта</a><slot name="help"></slot>
        </div></details>
      </div>
      ${state.dirty && !state.saving ? html`<span class="sr-only" role="status">Выбор не сохранён. Перед отправкой сохраните профиль.</span>` : nothing}
      ${state.error || pinnedError || controller.invalid && !this.pinned ? html`<div class="compact-error" role="alert"><span>${state.error || pinnedError || controller.invalid}</span><button type="button" ?disabled=${this.disabled || state.loading || state.saving} @click=${() => controller.load()}>Перечитать профиль и модели</button></div>` : nothing}
      ${state.loaded && !state.loading && !state.models.length ? html`<p class="hint" role="status">Нет доступных моделей. Подключите провайдера в OpenCode и обновите каталог.</p>` : nothing}
    </section>`;
    return html`<section aria-label="AI-профиль сценария" aria-busy=${state.loading || state.saving}>
      ${state.loading || state.saving ? html`<span class="preloader" role="status" aria-label=${state.saving ? 'Сохранение профиля сценария' : 'Загрузка профиля сценария'}>${state.saving ? 'Сохраняем профиль' : 'Читаем профиль и модели'}</span>` : nothing}
      <div class="pickers" ?hidden=${!state.loaded}><label>${this.modelLabel}<select aria-label=${this.modelLabel} .value=${profile.model} ?disabled=${blocked} @change=${event => controller.chooseModel(event.target.value)}><option value="">Наследовать профиль</option>${profile.model && !available ? html`<option value=${profile.model} selected>${profile.model} — недоступна</option>` : nothing}${state.models.map(model => html`<option value=${model.id} ?selected=${model.id === profile.model}>${model.id}</option>`)}</select></label>
        <label>${this.variantLabel}<select aria-label=${this.variantLabel} .value=${profile.variant} ?disabled=${blocked || !profile.model || !variants.length && !profile.variant} @change=${event => controller.chooseVariant(event.target.value)}><option value="">По умолчанию модели</option>${profile.variant && !variants.includes(profile.variant) ? html`<option value=${profile.variant} selected>${profile.variant} — недоступен</option>` : nothing}${variants.map(variant => html`<option value=${variant} ?selected=${variant === profile.variant}>${variant}</option>`)}</select></label></div>
      ${state.loaded ? html`<div class="profile-status"><span>${this.pinned ? 'Профиль исходного запроса — закреплён' : controller.sourceLabel}</span>${!this.pinned && (state.hasOverride || state.dirty) ? html`<button type="button" ?disabled=${blocked} @click=${() => controller.save(true)}>Использовать наследуемый профиль</button>` : nothing}<a href=${`/projects/${this.address.projectId}/settings`}>Настройки проекта</a></div>` : nothing}
      ${state.dirty && !this.pinned ? html`<div class="actions"><button type="button" class="primary" ?disabled=${blocked || !!controller.invalid} @click=${() => controller.save()}>Сохранить для сценария</button><span class="hint">До сохранения новый AI-запрос не отправляется.</span></div><p class="hint">Сейчас сохранено: ${state.saved?.model || 'не задано'} · ${state.saved?.variant || 'по умолчанию модели'}</p>` : nothing}
      ${state.error || pinnedError || controller.invalid && !this.pinned ? html`<p class="error" role="alert">${state.error || pinnedError || controller.invalid}</p>` : nothing}
      ${state.error || pinnedError || controller.invalid ? html`<div class="actions"><button type="button" ?disabled=${this.disabled || state.loading || state.saving} @click=${() => controller.load()}>Перечитать профиль и модели</button>${!state.loaded ? html`<a href=${`/projects/${this.address.projectId}/settings`}>Настройки проекта</a>` : nothing}</div>` : nothing}
      ${state.loaded && !profile.model ? html`<p class="hint">Выберите модель здесь или задайте общий профиль в настройках проекта.</p>` : nothing}
      ${state.loaded && !state.loading && !state.models.length ? html`<p class="hint" role="status">В OpenCode нет доступных моделей. Подключите провайдера в OpenCode и перечитайте каталог.</p>` : nothing}
      ${state.notice ? html`<p class="notice" role="status">${state.notice}</p>` : nothing}
    </section>`;
  }
}
if (!customElements.get('tg-ai-profile')) customElements.define('tg-ai-profile', AiProfilePicker);
