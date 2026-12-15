import { DestroyRef, Injectable, computed, inject, signal } from '@angular/core';
import { TODO_GRAPH_API } from './todo-graph-api.service.interface';
import { OpenCodeInboxItemModel, OpenCodePermissionReply, OpenCodeQuestionDraftModel } from '../models/todo-graph.models';
import { OpenCodeInboxServiceInterface } from './open-code-inbox.service.interface';
import { apiErrorMessage } from '../utils/api-error-message';
import { requiresInboxAttention } from '../utils/inbox-attention';
import { INBOX_SOUND } from './inbox-sound.service.interface';

@Injectable({ providedIn: 'root' })
export class OpenCodeInboxService implements OpenCodeInboxServiceInterface {
  private readonly api = inject(TODO_GRAPH_API);
  private readonly destroyRef = inject(DestroyRef);
  private readonly sound = inject(INBOX_SOUND);
  private readonly itemsState = signal<OpenCodeInboxItemModel[]>([]);
  private readonly loadingState = signal(true);
  private readonly availableState = signal(false);
  private readonly errorState = signal<string | null>(null);
  private readonly lastUpdatedState = signal<number | null>(null);
  private readonly questionDrafts = new Map<string, OpenCodeQuestionDraftModel>();
  private refreshRequest: Promise<void> | null = null;

  readonly items = this.itemsState.asReadonly();
  readonly loading = this.loadingState.asReadonly();
  readonly available = this.availableState.asReadonly();
  readonly error = this.errorState.asReadonly();
  readonly pendingCount = computed(() => this.itemsState().filter(requiresInboxAttention).length);
  readonly lastUpdatedAt = this.lastUpdatedState.asReadonly();

  constructor() {
    void this.refresh();
    const interval = setInterval(() => void this.refresh(), 3000);
    this.destroyRef.onDestroy(() => clearInterval(interval));
  }

  async refresh(): Promise<void> {
    if (this.refreshRequest) return this.refreshRequest;
    this.refreshRequest = this.loadItems();
    try {
      await this.refreshRequest;
    } finally {
      this.refreshRequest = null;
    }
  }

  async replyToPermission(requestId: string, reply: OpenCodePermissionReply): Promise<void> {
    await this.runAction(requestId, () => this.api.replyToInboxPermission(requestId, reply));
  }

  async markNotificationRead(id: string): Promise<void> {
    await this.api.markInboxNotificationRead(id);
    await this.refresh();
  }

  async replyToQuestion(requestId: string, answers: string[][], images: readonly File[] = []): Promise<void> {
    await this.runAction(requestId, () => this.api.replyToInboxQuestion(requestId, answers, images));
  }

  async rejectQuestion(requestId: string): Promise<void> {
    await this.runAction(requestId, () => this.api.rejectInboxQuestion(requestId));
  }

  getQuestionDraft(requestId: string, questionCount: number): OpenCodeQuestionDraftModel {
    const stored = this.questionDrafts.get(requestId) ?? this.readQuestionDraft(requestId);
    const draft: OpenCodeQuestionDraftModel = {
      currentQuestionIndex: Math.min(Math.max(stored?.currentQuestionIndex ?? 0, 0), Math.max(questionCount - 1, 0)),
      selectedAnswers: Array.from({ length: questionCount }, (_, index) => [...(stored?.selectedAnswers[index] ?? [])]),
      customAnswers: Array.from({ length: questionCount }, (_, index) => stored?.customAnswers[index] ?? ''),
    };
    this.questionDrafts.set(requestId, draft);
    return this.copyDraft(draft);
  }

  saveQuestionDraft(requestId: string, draft: OpenCodeQuestionDraftModel): void {
    const copy = this.copyDraft(draft);
    this.questionDrafts.set(requestId, copy);
    try {
      globalThis.localStorage?.setItem(this.draftStorageKey(requestId), JSON.stringify(copy));
    } catch {
      // Keep the in-memory draft if browser storage is unavailable.
    }
  }

  clearQuestionDraft(requestId: string): void {
    this.questionDrafts.delete(requestId);
    try {
      globalThis.localStorage?.removeItem(this.draftStorageKey(requestId));
    } catch {
      // The request can still be resolved if browser storage is unavailable.
    }
  }

  private async loadItems(): Promise<void> {
    this.loadingState.set(true);
    try {
      const feed = await this.api.listInboxItems();
      const items = feed.items;
      const pendingIds = new Set(items.map(item => item.id));
      for (const oldItem of this.itemsState()) {
        if (!pendingIds.has(oldItem.id)) this.clearQuestionDraft(oldItem.id);
      }
      this.itemsState.set(items);
      this.sound.observe(items);
      this.lastUpdatedState.set(Date.now());
      this.availableState.set(true);
      this.errorState.set(feed.sourceErrors.length ? feed.sourceErrors.join(' ') : null);
    } catch (error) {
      this.availableState.set(false);
      this.errorState.set(apiErrorMessage(error, 'Не удалось обновить входящие запросы OpenCode.'));
    } finally {
      this.loadingState.set(false);
    }
  }

  private async runAction(requestId: string, action: () => Promise<void>): Promise<void> {
    try {
      await action();
      this.itemsState.update(items => items.filter(item => item.id !== requestId));
      this.clearQuestionDraft(requestId);
      await this.refresh();
    } catch (error) {
      await this.refresh();
      throw error;
    }
  }

  private readQuestionDraft(requestId: string): OpenCodeQuestionDraftModel | null {
    try {
      const value = globalThis.localStorage?.getItem(this.draftStorageKey(requestId));
      if (!value) return null;
      const draft = JSON.parse(value) as Partial<OpenCodeQuestionDraftModel>;
      if (!Array.isArray(draft.selectedAnswers) || !Array.isArray(draft.customAnswers)) return null;
      return {
        currentQuestionIndex: Number.isInteger(draft.currentQuestionIndex) ? draft.currentQuestionIndex! : 0,
        selectedAnswers: draft.selectedAnswers.map(answers => Array.isArray(answers) ? answers.filter(answer => typeof answer === 'string') : []),
        customAnswers: draft.customAnswers.map(answer => typeof answer === 'string' ? answer : ''),
      };
    } catch {
      return null;
    }
  }

  private copyDraft(draft: OpenCodeQuestionDraftModel): OpenCodeQuestionDraftModel {
    return {
      currentQuestionIndex: draft.currentQuestionIndex,
      selectedAnswers: draft.selectedAnswers.map(answers => [...answers]),
      customAnswers: [...draft.customAnswers],
    };
  }

  private draftStorageKey(requestId: string): string {
    return `todograph:opencode-question:${requestId}`;
  }
}
