import { validateComponentIntents } from './component-commands.mjs';
import { validateActionIntents } from './action-commands.mjs';
import { scopeKey } from './state.mjs';
import { launchStorageChannel } from './browser-storage.mjs';
import { validateRecoveryIntents } from './recovery.mjs';

export const launchIntentKey = (projectId, directory) => `todograph:application-launch:v1:${scopeKey(projectId, directory)}`;

// Shares the existing browser intent, never process state or execution authority.
export class LaunchIntentSync {
  constructor(widget) {
    this.widget = widget;
    this.channel = launchStorageChannel(() => this.key, value => { this.apply(value); this.widget.requestUpdate(); });
  }
  get key() { return launchIntentKey(this.widget.projectId, this.widget.directory); }
  connect() { this.channel.connect(); }
  disconnect() { this.channel.disconnect(); }
  decode(raw) {
    const value = JSON.parse(raw ?? '{}');
    if (!value || typeof value !== 'object' || Array.isArray(value)) throw new Error('Некорректный контекст запуска');
    validateComponentIntents(value.componentCommands, this.widget.directory);
    validateActionIntents(value.componentActions, this.widget.directory);
    validateRecoveryIntents(value);
    if (!Array.isArray(value.selected ?? []) || (value.selected ?? []).some(item => typeof item !== 'string') ||
        value.pendingStart && value.pendingStart.directory !== this.widget.directory || value.pendingStop && value.pendingStop.directory !== this.widget.directory)
      throw new Error('Некорректный адрес сохранённой команды');
    return value;
  }
  restore() {
    try { return this.decode(localStorage.getItem(this.key)); }
    catch { this.widget.commandError = 'Сохранённый контекст запуска повреждён. Новая команда не отправлена; требуется восстановить исходное намерение.'; return { invalid: true }; }
  }
  apply(raw) {
    try {
      const value = this.decode(raw), target = this.widget.intent ??= {};
      // Preserve the scope object's identity; command UUIDs, not render instances, fence peers.
      for (const key of Object.keys(target)) delete target[key];
      Object.assign(target, value);
      this.widget.intentChanged?.();
    } catch { this.widget.intent = { invalid: true }; this.widget.commandError = 'Сохранённый контекст запуска повреждён. Команды заблокированы; восстановите исходное намерение.'; }
  }
  save() {
    try {
      const value = JSON.stringify(this.widget.intent);
      this.channel.write(value);
      return true;
    } catch { this.widget.commandError = 'Невозможно сохранить исходное намерение. Команда не отправлена; восстановите хранилище браузера.'; return false; }
  }
}
