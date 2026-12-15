import { Component, Injector, afterNextRender, computed, effect, inject, input, output, signal, viewChild } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { NgTemplateOutlet } from '@angular/common';
import { ButtonComponent } from '../../../../../core/components/button/button.component';
import { IconComponent } from '../../../../../core/components/icon/icon.component';
import { ArtifactDocumentTypeModel, MarkdownCommentAnchorModel, ProjectTaskImageViewModel } from '../../../../../shared/models/todo-graph.models';
import { AgentContextFormComponent } from '../../../../../shared/components/agent-context-form/agent-context-form.components';
import type { MarkdownLineRange, MarkdownLineViewModel } from '../../../entities/markdown-line.model';
import { CommentResponseViewModel } from '../comment-response/comment-response.components';
import { RenderedMarkdownBlockComponent } from '../rendered-markdown-block/rendered-markdown-block.components';
import { DocumentCommentComponent } from '../document-comment/document-comment.components';
import { MarkdownReviewBlock, markdownReviewBlocks } from './markdown-review-blocks';
import { ArtifactRoleComponent } from '../../../../../shared/components/artifact-role/artifact-role.components';
import { ArtifactRoleModel } from '../../../../../shared/models/todo-graph.models';

export interface ArtifactReviewCommentViewModel {
  id: string; artifactId: string; text: string; createdAt: string; selected: boolean;
  anchor: MarkdownCommentAnchorModel | null; currentEdition: boolean;
  submittedForReview: boolean; response: CommentResponseViewModel | null;
  images: ProjectTaskImageViewModel[];
}
export interface ArtifactReviewItemViewModel {
  role?: ArtifactRoleModel | null;
  id: string; rootId: string; documentType: ArtifactDocumentTypeModel | null; name: string; markdown: string;
  createdAt: string; lines: MarkdownLineViewModel[]; comments: ArtifactReviewCommentViewModel[];
}
interface CommentTarget { rootId: string; artifactId: string; anchor: MarkdownCommentAnchorModel | null; }

@Component({ selector: 'app-artifact-review', imports: [FormsModule, NgTemplateOutlet, ButtonComponent, IconComponent, RenderedMarkdownBlockComponent, DocumentCommentComponent, AgentContextFormComponent, ArtifactRoleComponent],
  templateUrl: './artifact-review.components.html', styleUrl: './artifact-review.components.scss', host: { '[class.embedded]': '!showNavigation()' } })
export class ArtifactReviewComponent {
  readonly artifacts = input.required<ArtifactReviewItemViewModel[]>();
  readonly readOnly = input(false);
  readonly busy = input(false);
  readonly canSubmit = input(false);
  readonly canAdopt = input(false);
  readonly preferredDocumentId = input<string | null>(null);
  readonly documentRoot = input<string | null>(null);
  readonly showNavigation = input(true);
  readonly documentChange = output<string>();
  readonly drafts = input<Readonly<Record<string, string>>>({});
  readonly draftChange = output<{ artifactId: string; text: string }>();
  readonly addComment = output<{ artifactId: string; anchor: MarkdownCommentAnchorModel | null; images: readonly File[] }>();
  readonly adopt = output<{ artifactId: string; documentType: ArtifactDocumentTypeModel }>();
  readonly roleChange = output<{ artifactId: string; role: ArtifactRoleModel | null }>();
  readonly selectComment = output<{ id: string; selected: boolean }>();
  readonly submitReview = output<void>();
  readonly selectedRoot = signal<string | null>(null);
  readonly message = signal<string | null>(null);
  private readonly copyState = signal<{ artifactId: string; status: 'copying' | 'copied' | 'failed' } | null>(null);
  readonly copyStatus = computed(() => this.copyState()?.artifactId === this.current()?.id ? this.copyState()?.status : null);
  private readonly blockCache = new Map<string, MarkdownReviewBlock[]>();
  private readonly commentInput = viewChild(AgentContextFormComponent);
  private readonly imageDrafts = signal<Record<string, readonly File[]>>({});
  readonly files = computed(() => this.imageDrafts()[this.target()?.artifactId ?? ''] ?? []);
  private readonly hasDraft = computed(() => !!(this.drafts()[this.target()?.artifactId ?? ''] ?? '').trim() || this.files().length > 0);
  private readonly injector = inject(Injector);
  private origin: { edition: string; startLine: number; endLine: number } | null = null;
  private readonly targets = signal<Record<string, CommentTarget>>({});
  private readonly pendingSubmission = signal<CommentTarget | null>(null);
  readonly current = computed(() => {
    const documents = this.artifacts();
    return documents.find(item => item.rootId === (this.documentRoot() ?? this.selectedRoot()))
      ?? documents.find(item => item.id === this.preferredDocumentId())
      ?? documents.filter(item => item.documentType === 'Requirements' || item.documentType === 'EngineeringDecisions').at(-1)
      ?? documents.at(-1) ?? null;
  });
  readonly requirements = computed(() => this.artifacts().find(item => item.documentType === 'Requirements'));
  readonly engineering = computed(() => this.artifacts().find(item => item.documentType === 'EngineeringDecisions'));
  readonly resolution = computed(() => this.artifacts().find(item => item.documentType === 'ReviewResolution'));
  readonly otherDocuments = computed(() => this.artifacts().filter(item => !['Requirements', 'EngineeringDecisions', 'ReviewResolution'].includes(item.documentType ?? '')));
  readonly currentOtherRoot = computed(() => this.otherDocuments().find(item => item.rootId === this.current()?.rootId)?.rootId ?? '');
  readonly target = computed<CommentTarget | null>(() => {
    const document = this.current();
    return document ? this.targets()[document.rootId] ?? null : null;
  });
  readonly selection = computed(() => this.target()?.artifactId === this.current()?.id ? this.target()?.anchor ?? null : null);
  readonly blocks = computed(() => {
    const document = this.current(); if (!document) return [];
    if (!this.blockCache.has(document.id)) this.blockCache.set(document.id, markdownReviewBlocks(document.markdown));
    return this.blockCache.get(document.id)!;
  });
  readonly rows = computed(() => this.blocks().map(block => ({ ...block,
    key: this.current()!.id + ':' + block.startLine,
    comments: this.current()?.comments.filter(comment => comment.currentEdition && comment.anchor && this.blockForLine(comment.anchor.endLine) === block) ?? [],
    selected: !!this.selection() && block.startLine <= this.selection()!.endLine && block.endLine >= this.selection()!.startLine,
    composer: this.target()?.artifactId === this.current()?.id && !!this.target()?.anchor && this.blockForLine(this.target()!.anchor!.endLine) === block,
  })));
  readonly documentComments = computed(() => this.current()?.comments.filter(item => item.currentEdition && !item.anchor) ?? []);
  readonly previousComments = computed(() => this.current()?.comments.filter(item => !item.currentEdition) ?? []);
  readonly previousOpen = computed(() => this.previousComments().some(item => item.submittedForReview || item.selected));
  readonly detachedComposer = computed(() => !!this.target() && (this.target()!.artifactId !== this.current()?.id || !this.target()!.anchor));
  readonly selectedCount = computed(() => this.artifacts().flatMap(item => item.comments).filter(item => item.selected).length);
  constructor() {
    effect(() => {
      const pending = this.pendingSubmission();
      if (pending && !this.busy()) {
        if (!(this.drafts()[pending.artifactId] ?? '').trim() && this.targets()[pending.rootId] === pending) {
          this.clearFiles(pending.artifactId);
          this.targets.update(targets => Object.fromEntries(Object.entries(targets).filter(([rootId]) => rootId !== pending.rootId)));
          this.message.set(null);
        }
        this.pendingSubmission.set(null);
      }
    });
  }
  choose(rootId: string): void { this.selectedRoot.set(rootId); this.documentChange.emit(rootId); this.message.set(null); }
  async copyDocument(): Promise<void> {
    const document = this.current(); if (!document || this.copyStatus() === 'copying') return;
    const request = { artifactId: document.id, status: 'copying' as const };
    this.copyState.set(request);
    try {
      await navigator.clipboard.writeText(document.markdown);
      if (this.copyState() === request) this.copyState.set({ artifactId: document.id, status: 'copied' });
    } catch {
      if (this.copyState() === request) this.copyState.set({ artifactId: document.id, status: 'failed' });
    }
  }
  private blockForLine(line: number): MarkdownReviewBlock | undefined {
    return this.blocks().filter(block => block.startLine <= line).at(-1) ?? this.blocks()[0];
  }
  selectBlock(block: MarkdownReviewBlock, extend: boolean): void {
    const document = this.current(); if (!document) return;
    if (this.hasDraft()) { this.message.set('Сначала сохраните или отмените текущий комментарий.'); return; }
    if (!extend || this.origin?.edition !== document.id) this.origin = { edition: document.id, startLine: block.startLine, endLine: block.endLine };
    this.selectLines({ startLine: Math.min(this.origin!.startLine, block.startLine), endLine: Math.max(this.origin!.endLine, block.endLine) });
  }
  commentDocument(): void {
    const document = this.current(); if (!document) return;
    if (this.hasDraft()) { this.message.set('Сначала сохраните или отмените текущий комментарий.'); return; }
    this.targets.update(targets => ({ ...targets, [document.rootId]: { rootId: document.rootId, artifactId: document.id, anchor: null } }));
    this.focusComposer();
  }
  private focusComposer(): void { afterNextRender(() => this.commentInput()?.focusText(), { injector: this.injector }); }
  selectLines(range: MarkdownLineRange): void {
    const document = this.current();
    const target = this.target();
    if (!document || this.busy() || this.readOnly()) return;
    if (target && this.hasDraft()) { this.message.set('Сначала сохраните или отмените текущий комментарий.'); return; }
    const anchor = { ...range, quotedText: document.lines.slice(range.startLine - 1, range.endLine).map(line => line.text).join('\n') };
    this.targets.update(targets => ({ ...targets, [document.rootId]: { rootId: document.rootId, artifactId: document.id, anchor } }));
    this.message.set(null);
    this.focusComposer();
  }
  editDraft(text: string): void {
    const target = this.target(); if (!target) return;
    this.targets.update(targets => ({ ...targets, [target.rootId]: target }));
    this.draftChange.emit({ artifactId: target.artifactId, text });
  }
  cancelDraft(): void {
    const target = this.target(); if (!target) return;
    this.clearFiles(target.artifactId);
    this.draftChange.emit({ artifactId: target.artifactId, text: '' });
    this.targets.update(targets => Object.fromEntries(Object.entries(targets).filter(([key]) => key !== target.rootId)));
    this.message.set(null);
  }
  saveComment(): void {
    const target = this.target(); if (!target || this.busy() || !(this.drafts()[target.artifactId] ?? '').trim()) return;
    this.pendingSubmission.set(target);
    this.addComment.emit({ artifactId: target.artifactId, anchor: target.anchor, images: this.files() });
  }
  setFiles(files: readonly File[]): void {
    const target = this.target();
    if (target && !this.busy()) this.imageDrafts.update(drafts => ({ ...drafts, [target.artifactId]: files }));
  }
  private clearFiles(artifactId: string): void {
    this.imageDrafts.update(drafts => Object.fromEntries(Object.entries(drafts).filter(([key]) => key !== artifactId)));
  }
}
