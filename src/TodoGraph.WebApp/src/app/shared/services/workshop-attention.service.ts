import { DestroyRef, Injectable, inject, signal } from '@angular/core';
import { WorkshopAttentionItem, WorkshopAttentionServiceInterface, WorkshopAttentionView } from './workshop-attention.service.interface';

@Injectable({ providedIn: 'root' })
export class WorkshopAttentionService implements WorkshopAttentionServiceInterface {
  readonly items = signal<WorkshopAttentionItem[]>([]);
  readonly loading = signal(true);
  readonly confirmed = signal(false);
  readonly error = signal('');
  readonly lastUpdatedAt = signal<number | null>(null);
  private pending: Promise<void> | null = null;
  constructor() {
    void this.refresh();
    const interval = setInterval(() => void this.refresh(), 3000);
    inject(DestroyRef).onDestroy(() => clearInterval(interval));
  }
  async refresh(): Promise<void> {
    if (this.pending) return this.pending;
    this.pending = this.load();
    try { await this.pending; } finally { this.pending = null; }
  }
  private async load(): Promise<void> {
    this.loading.set(true);
    try {
      const response = await fetch('/api/workshop/attention', { signal: AbortSignal.timeout(12000) });
      if (response.status === 404 || response.ok && response.headers.get('content-type')?.includes('text/html'))
        throw new Error('API проверки запросов недоступен: интерфейс и сервер могут быть разных версий. Требуется полное обновление TodoGraph, затем повторная проверка.');
      if (!response.ok) throw new Error('Не удалось проверить, какие чаты требуют внимания.');
      const view: unknown = await response.json().catch(() => null);
      if (!isAttentionView(view)) throw new Error('Сервер вернул некорректный статус запросов. Повторите проверку; если ошибка сохраняется, обновите TodoGraph целиком.');
      this.items.set(view.items); this.confirmed.set(true); this.error.set(view.errors.join(' ')); this.lastUpdatedAt.set(Date.now());
    } catch (error) {
      this.error.set(error instanceof Error ? error.message : 'Статус запросов мастерской неизвестен.');
    } finally { this.loading.set(false); }
  }
}

function isAttentionView(value: unknown): value is WorkshopAttentionView {
  if (!value || typeof value !== 'object') return false;
  const view = value as WorkshopAttentionView;
  return Array.isArray(view.items) && Array.isArray(view.errors) && view.errors.every(error => typeof error === 'string') &&
    view.items.every(item => item && typeof item.projectId === 'string' && typeof item.chatId === 'string' &&
      typeof item.reason === 'string' && Number.isInteger(item.requests) && item.requests >= 0);
}
