import { computed, signal } from '@angular/core';
import { GitDiffViewModel } from '../../../shared/git-diff/entities/git-diff.view-model';
import { TaskFileCommentsViewModel } from './task-file-comments.view-model';
import { TaskGitApiServiceInterface } from '../shared/services/task-git-api.service.interface';
import { TaskFileCommentsApiServiceInterface } from '../shared/services/task-file-comments-api.service.interface';

// Compatibility adapter: only legacy task discussions depend on Task/ProcessRun.
export class TaskDiffViewModel extends GitDiffViewModel {
  readonly activeView = signal<'changes' | 'comments'>('changes');
  readonly comments: TaskFileCommentsViewModel;
  private readonly reviewContext = signal({ runId: null as string | null, archived: false, loaded: false });
  private commentsActive = false;
  readonly commentEditorInFeed = computed(() => this.activeView() === 'changes' && this.comments.editorPath() !== null &&
    this.cards().some(card => card.file.path === this.comments.editorPath()));

  constructor(api: TaskGitApiServiceInterface, projectId: string, taskId: string, originUpdated: () => void, commentsApi: TaskFileCommentsApiServiceInterface) {
    super(fetch => fetch ? api.refreshDiff(projectId, taskId) : api.readDiff(projectId, taskId), originUpdated);
    this.comments = new TaskFileCommentsViewModel(commentsApi, projectId, taskId, () => ({
      runId: this.reviewContext().runId, archived: this.reviewContext().archived,
      ready: this.reviewContext().loaded && this.loaded() && !this.stale() && !this.busy(), files: this.snapshot()?.files ?? [],
    }), () => this.invalidate());
  }
  override setContext(directory: string | null, parentBranch: string | null, runId: string | null = null, archived = false): void {
    this.reviewContext.set({ runId, archived, loaded: true }); super.setContext(directory, parentBranch);
  }
  override setActive(active: boolean): void {
    if (active && !this.commentsActive) this.comments.activate();
    this.commentsActive = active; super.setActive(active);
  }
  showChanges(): void { this.activeView.set('changes'); }
  showComments(): void { this.activeView.set('comments'); this.comments.showHistory(); }
  revealCommentEditor(): void {
    this.showChanges();
    const path = this.comments.editorPath(), file = this.files().find(file => file.path === path);
    if (!file || this.cards().some(card => card.file.path === path)) return;
    if (!this.filteredFiles().some(item => item.id === file.id)) this.setFilter('');
    this.select(file.id);
  }
  revealSavedComment(): void {
    const path = this.comments.editorPath();
    if (path !== null && !this.files().some(file => file.path === path)) {
      this.activeView.set('comments'); this.comments.showHistory(path); return;
    }
    this.revealCommentEditor();
  }
  override dispose(): void { this.comments.dispose(); super.dispose(); }
}
