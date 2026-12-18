import { PluginWidget, html, nothing, uiButton } from '../../UI/sdk.mjs';
import { css, unsafeCSS } from 'lit';
import styles from './styles.scss';

class GitLockRepair extends PluginWidget {
  static styles = [PluginWidget.styles, css`${unsafeCSS(styles)}`];
  static properties = { ...PluginWidget.properties, view: { state: true }, reading: { state: true }, gitStopped: { state: true } };
  constructor() { super(); this.pluginId = 'git-worktrees'; this.view = null; this.reading = false; this.gitStopped = false; }
  get key() { return `${super.key}:git-lock:${this.context?.removalId ?? ''}`; }
  get path() { return `removal-queue/${this.context.removalId}/git-lock`; }
  updated(changed) {
    if (changed.has('context')) {
      const old = changed.get('context');
      if (old?.projectId !== this.projectId || old?.removalId !== this.context.removalId || old?.directory !== this.context.directory) {
        this.view = null; this.gitStopped = false; this.error = ''; this.notice = '';
      }
    }
    super.updated(changed);
  }
  changed() {} // A local repair must not close the worktree actions popover or queue removal.
  async inspect() {
    if (this.busy || this.reading || this.pending) return;
    const key = this.key; this.reading = true; this.error = ''; this.gitStopped = false;
    try { const view = await this.request(this.path); if (this.key === key && this.isConnected) this.view = view; }
    catch (error) { if (this.key === key && this.isConnected) this.error = error.message; }
    finally { this.reading = false; }
  }
  async clearLock() {
    if (this.busy || this.reading || this.pending || this.error || !this.gitStopped || !this.view?.snapshot) return;
    if (!confirm(`Удалить только этот index.lock?\n\n${this.view.path}\n\nВы подтверждаете, что Git-операция завершена и lock остался после сбоя. Если Git ещё работает, удаление lock может повредить индекс. Проверка доступности файла этого не исключает. Файл будет удалён безвозвратно; рабочая копия и её ветка не удаляются. Продолжение удаления worktree потребуется запустить отдельно.`)) return;
    const result = await this.mutate(`${this.path}/clear`, { snapshot: this.view.snapshot, confirmGitStopped: true });
    if (result?.removed) { this.view = null; this.gitStopped = false; this.notice = result.message; }
  }
  async checkReceipt() {
    if (this.busy || this.reading || !this.pending?.body?.requestId) return;
    const key = this.key, id = this.pending.body.requestId; this.reading = true; this.error = '';
    try {
      const receipt = await this.request(`${this.path}/receipts/${id}`);
      if (this.key !== key || !this.isConnected) return;
      if (receipt.requestId !== id || receipt.state !== 'Completed' || receipt.result?.removed !== true)
        throw new Error('Исход очистки не подтверждён. Сохраните исходный UUID, проверьте Git и квитанцию; новый запрос очистки не отправляется.');
      sessionStorage.removeItem(this.key); this.pending = null; this.view = null; this.gitStopped = false; this.notice = receipt.result.message;
    } catch (error) { if (this.key === key && this.isConnected) this.error = `${error.message} Проверяем только исходный запрос, без повтора удаления lock.`; }
    finally { this.reading = false; }
  }
  render() {
    const blocked = this.busy || this.reading || !!this.pending;
    return html`<section aria-label="Git-lock" aria-busy=${this.busy || this.reading}>
      ${uiButton({ label: 'Проверить Git-lock', icon: 'search', variant: 'outlined', color: 'blue', busy: this.reading, busyLabel: 'Проверяем Git-lock…', disabled: blocked, onClick: () => this.inspect() })}
      ${this.view ? html`<p>${this.view.message}</p><p class="path"><code>${this.view.path}</code></p>
        ${this.view.checkedAt ? html`<p class="hint">Проверено: ${new Date(this.view.checkedAt).toLocaleString()}</p>` : nothing}
        ${this.view.snapshot ? html`<label class="branch-delete-choice"><input type="checkbox" .checked=${this.gitStopped} ?disabled=${blocked} @change=${event => { this.gitStopped = event.target.checked; }}> Я проверил: Git завершён, lock остался после сбоя</label>
          <div class="actions">${uiButton({ label: 'Удалить подтверждённый lock…', icon: 'delete', variant: 'fill-outlined', color: 'red', busy: this.busy, busyLabel: 'Удаляем только lock…', disabled: blocked || !!this.error || !this.gitStopped, onClick: () => this.clearLock() })}</div>` : nothing}` : nothing}
      ${this.error ? html`<p class="error" role="alert">${this.error}</p>` : nothing}
      ${this.notice ? html`<p class="notice" role="status">${this.notice}</p>` : nothing}
      ${this.pending ? html`<p class="hint">Исходный UUID: <code>${this.pending.body?.requestId ?? 'запись повреждена'}</code>. Не создавайте новую очистку до проверки исхода.</p>
        ${uiButton({ label: 'Узнать статус очистки lock', variant: 'outlined', color: 'gray', disabled: this.busy || this.reading || !this.pending.body?.requestId, onClick: () => this.checkReceipt() })}` : nothing}
    </section>`;
  }
}
customElements.define('tg-worktree-git-lock', GitLockRepair);
