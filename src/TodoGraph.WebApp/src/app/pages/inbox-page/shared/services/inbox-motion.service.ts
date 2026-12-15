import { DestroyRef, Injectable, inject, signal } from '@angular/core';
import { OpenCodeInboxItemModel } from '../../../../shared/models/todo-graph.models';
import { inboxExitDurationMs, InboxExitKind, InboxMotionEntry, InboxMotionServiceInterface } from './inbox-motion.service.interface';

@Injectable()
export class InboxMotionService implements InboxMotionServiceInterface {
  private readonly state = signal<ReadonlyMap<string, InboxMotionEntry>>(new Map());
  private destroyed = false;
  readonly held = this.state.asReadonly();

  constructor() { inject(DestroyRef).onDestroy(() => { this.destroyed = true; }); }

  async run(item: OpenCodeInboxItemModel, exit: InboxExitKind, action: () => Promise<unknown>): Promise<void> {
    if (this.held().has(item.id)) return;
    this.update(item.id, { item, exit: null });
    try {
      // Pin only the presentation. Polling and the server remain authoritative.
      await action();
      if (!this.destroyed && !globalThis.matchMedia?.('(prefers-reduced-motion: reduce)').matches) {
        this.update(item.id, { item, exit });
        await new Promise<void>(resolve => setTimeout(resolve, inboxExitDurationMs + 50));
      }
    } finally { this.update(item.id, null); }
  }

  private update(id: string, entry: InboxMotionEntry | null): void {
    this.state.update(current => {
      const next = new Map(current);
      if (entry) next.set(id, entry); else next.delete(id);
      return next;
    });
  }
}
