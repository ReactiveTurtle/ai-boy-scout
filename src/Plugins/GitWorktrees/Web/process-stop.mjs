import { PluginWidget, html, nothing, icon } from '../../UI/sdk.mjs';
import { css, unsafeCSS } from 'lit';
import styles from './styles.scss';

class ProcessStop extends PluginWidget {
  static styles = [PluginWidget.styles, css`${unsafeCSS(styles)}`];
  static properties = { ...PluginWidget.properties, jobId: { attribute: false }, user: { attribute: false }, intent: { attribute: false }, awaitingQueue: { state: true } };
  constructor() { super(); this.pluginId = 'git-worktrees'; this.awaitingQueue = false; }
  get key() { return `${super.key}:${this.jobId}:${this.intent?.id ?? this.user?.pid}:${this.user?.startedAt ?? ''}`; }
  changed() { this.dispatchEvent(new CustomEvent('processstopchanged', { bubbles: true, composed: true })); }
  updated(changed) {
    super.updated(changed);
    if (changed.has('intent') && this.intent) {
      this.awaitingQueue = false;
      if (['Stopped', 'Canceled', 'Declined', 'Unknown'].includes(this.intent.state)) this.notice = '';
    }
  }
  get path() { return `removal-queue/${this.jobId}/process-stops`; }
  async begin() {
    if (this.awaitingQueue || this.busy || this.pending || !this.user?.startedAt) return;
    this.awaitingQueue = true;
    if (!await this.mutate(this.path, { pid: this.user.pid, startedAt: this.user.startedAt })) this.awaitingQueue = false;
    else this.notice = 'Запрос разрешения сохранён. Процесс ещё не остановлен.';
  }
  async decide(optionId) { if (await this.mutate(`${this.path}/${this.intent.id}/decision`, { decisionId: this.intent.decisionId, optionId })) this.notice = 'Ответ принят AInbox. Это не подтверждение остановки; результат будет показан здесь.'; }
  async cancel() { await this.mutate(`${this.path}/${this.intent.id}/cancel`, {}); }
  async resume() { await this.mutate(`${this.path}/${this.intent.id}/resume`, {}); }
  async again() { if (await this.mutate(this.path, { pid: this.user.pid, startedAt: this.user.startedAt })) this.notice = 'Создан новый адресный запрос. Процесс пока не остановлен.'; }
  render() {
    const stop = this.intent, blocked = this.busy || !!this.pending;
    if (!stop) return html`<div class="process-stop" aria-busy=${this.busy}>
      <button class="process-stop-trigger" @click=${this.begin} ?disabled=${blocked || this.awaitingQueue || !this.user?.startedAt}>${icon('stop_circle')}${this.awaitingQueue && !this.busy ? 'Запрос сохранён' : 'Остановить'}</button>
      ${!this.user?.startedAt ? html`<p class="hint">Время запуска не подтверждено. Обновите диагностику перед остановкой.</p>` : nothing}
      ${this.busy ? html`<span class="preloader" role="status" aria-label="Сохранение запроса остановки"></span>` : nothing}${this.messages()}</div>`;
    const waiting = ['AwaitingDelivery', 'AwaitingDecision'].includes(stop.state), ready = stop.state === 'AwaitingDecision' && !!stop.inboxId;
    const force = stop.stage === 'force', repair = stop.stage.startsWith('repair-');
    const labels = { Executing: 'Отправляем запрос процессу', CloseRequested: 'Ожидаем штатного закрытия', StopRequested: 'Проверяем завершение', Stopped: 'Процесс завершён', Unknown: 'Исход остановки не подтверждён', Deferred: 'Остановка отложена', Declined: 'Оставлен работать', Canceled: 'Дальнейшая остановка отменена' };
    return html`<section class="process-stop ${force && waiting ? 'process-stop-force' : ''}" aria-label=${`Остановка процесса PID ${stop.pid}`} aria-busy=${this.busy || ['Executing', 'CloseRequested', 'StopRequested'].includes(stop.state)}>
      <strong>${waiting ? repair ? 'Нужно восстановить доступ' : force ? 'Разрешить принудительную остановку?' : 'Разрешить штатное закрытие?' : labels[stop.state] ?? stop.state}</strong>
      <p class="hint">${stop.name} · PID ${stop.pid} · запущен ${new Date(stop.startedAt).toLocaleString()}</p>
      <p class="path">${stop.executable}</p><p>${stop.reason}</p>
      ${waiting ? html`<p class="process-stop-warning">Закроется весь процесс, включая его работу в других worktree, проектах и AI-сессиях. Несохранённые данные могут быть потеряны. Дочерние процессы не завершаются автоматически. Удаление копии само не продолжится.</p>
        <div class="actions"><button class=${force ? 'danger' : ''} @click=${() => this.decide(repair ? 'retry' : 'allow')} ?disabled=${blocked || !ready}>${repair ? 'Повторить проверку' : force ? 'Принудительно остановить' : 'Разрешить штатное закрытие'}</button><button @click=${() => this.decide('deny')} ?disabled=${blocked || !ready}>Оставить работать</button><button @click=${() => this.decide('defer')} ?disabled=${blocked || !ready}>Отложить</button><button @click=${this.cancel} ?disabled=${blocked}>Отменить остановку</button></div>
        <p class="hint">${ready ? `Обращение AInbox № ${stop.inboxId} · Ответить можно здесь или в AInbox.` : 'Решение ещё не доставлено в AInbox. Остановка не разрешена; восстановите подключение или отмените запрос.'}</p>` : nothing}
      ${['Executing', 'CloseRequested', 'StopRequested'].includes(stop.state) || stop.state === 'AwaitingDelivery' && !stop.deliveryError ? html`<span class="preloader" role="status" aria-label="Проверка запроса остановки"></span>` : nothing}
      ${['CloseRequested', 'StopRequested'].includes(stop.state) ? html`<button @click=${this.cancel} ?disabled=${blocked}>Не продолжать остановку</button>` : nothing}
      ${stop.state === 'Deferred' ? html`<button @click=${this.resume} ?disabled=${blocked}>Возобновить запрос остановки</button><button @click=${this.cancel} ?disabled=${blocked}>Отменить остановку</button>` : nothing}
      ${stop.state === 'Unknown' ? html`<p class="hint">Прежняя команда не повторяется. Обновите диагностику; для отдельной новой попытки нужно новое адресное согласие. Прежний запрос сохранён.</p>` : nothing}
      ${['Declined', 'Canceled', 'Unknown'].includes(stop.state) && !stop.cancellationPending && this.user?.startedAt ? html`<button @click=${this.again} ?disabled=${blocked}>Запросить остановку снова</button>` : nothing}
      ${stop.cancellationPending ? html`<p class="hint">Сверяем отмену того же обращения AInbox; новых действий не выполняем. Отправленный ранее запрос закрытия не отзывается.</p>` : nothing}
      ${stop.deliveryError ? html`<p class="error" role="alert">${stop.deliveryError}</p><button @click=${this.changed} ?disabled=${blocked}>Проверить состояние запроса</button><button @click=${this.cancel} ?disabled=${blocked || stop.state === 'Executing'}>Не продолжать остановку</button>` : nothing}
      ${this.messages()}
    </section>`;
  }
}
customElements.define('tg-worktree-process-stop', ProcessStop);
